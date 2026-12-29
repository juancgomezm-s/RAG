"use strict";
// Memoria del equipo. Cada cambio parte de la revisión que se leyó: si otra persona o un agente la cambió antes, el servidor
// no guarda nada y la pantalla conserva lo escrito junto a la versión actual para decidir qué se queda.
const memoryLabels = {
  hallazgo: "Hallazgo", tarea: "Tarea", decision: "Decisión", vigente: "Vigente", descartado: "Descartado", descartada: "Descartada", pendiente: "Pendiente",
  "en-curso": "En curso", hecha: "Hecha", reemplazada: "Reemplazada", proyecto: "Todo el proyecto", tema: "Tema", componente: "Componente", archivo: "Archivo",
  documento: "Documento", codigo: "Código", enlace: "Enlace", prueba: "Prueba", titulo: "título", cuerpo: "texto", estado: "estado", alcance: "alcance", evidencias: "evidencias",
  correccion: "Corrección", aplicada: "Aplicada", comprobada: "Comprobada", hipotesis: "Hipótesis", certeza: "certeza", dice: "dice", debeDecir: "debe decir"
};
const memoryLabel = (value) => memoryLabels[value] ?? value;
const memoryDate = (value) => new Date(value).toLocaleString("es", { dateStyle: "medium", timeStyle: "short" });
const memoryAuthor = (author) => author.nombre + (author.comprobado || author.nombre === "sin identificar" ? "" : " (nombre declarado)") + (author.agente ? " con " + author.agente : "");
const memoryPlace = (entry) => entry.alcance === "proyecto" ? memoryLabel("proyecto") : memoryLabel(entry.alcance) + ": " + entry.clave;

/** Una evidencia por línea: «tipo referencia @revisión «texto citado» — nota». El texto citado solo va en código. */
function formatEvidence(list) {
  return (list || []).map((e) => e.tipo + " " + e.referencia + (e.revision ? " @" + e.revision : "") + (e.texto ? " «" + e.texto + "»" : "") + (e.nota ? " — " + e.nota : "")).join("\n");
}
function parseEvidence(text) {
  return text.split("\n").map((line) => line.trim()).filter(Boolean).map((line) => {
    const match = /^(documento|codigo|código|enlace|prueba)\s+(.+)$/iu.exec(line);
    if (!match) throw new Error("Empieza cada evidencia por documento, codigo, enlace o prueba: «" + line.slice(0, 60) + "».");
    const type = match[1].toLowerCase().replace("ó", "o");
    let rest = match[2], quoted = null;
    const quote = type === "codigo" ? /^([^«]*\S)\s+«(.*)»(?=\s+— |$)(.*)$/u.exec(rest) : null;
    if (quote) { quoted = quote[2]; rest = quote[1] + quote[3]; }
    let [reference, ...note] = rest.split(" — ");
    let revision = null;
    // Una dirección o un comando pueden llevar una arroba: la revisión va al final y separada por un espacio.
    const version = /^(.*\S)\s+@(\S+)$/u.exec(reference);
    if (version) [, reference, revision] = version;
    return { tipo: type, referencia: reference.trim(), revision, nota: note.join(" — ").trim() || null, ...(quoted ? { texto: quoted } : {}) };
  });
}

if (typeof document !== "undefined") (async function () {
  const root = document.getElementById("memory-root");
  if (!root) return;
  const el = window.ragEl;
  await window.ragProduct;
  const post = (path, body) => uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const first = await uxFetch("/api/team-memory");
  if (first.outcome.kind !== "ok") { root.append(el("p", { class: "product-notice warning", role: "alert", text: first.outcome.message })); return; }
  let info = first.value;
  const filters = { proyecto: "", consulta: "", tipo: "", cerradas: false, porRevisar: false };
  let painting = 0;

  const option = (value, text, selected) => el("option", { value, selected, text });
  const field = (id, label, control, hint) => el("div", { class: "settings-field" }, el("label", { for: id, text: label }), control, hint ? el("p", { class: "compact muted", text: hint }) : null);

  const project = el("select", { id: "memory-project" });
  const kind = el("select", { id: "memory-kind" }, option("", "Todos los tipos"), ...info.tipos.map((t) => option(t.tipo, memoryLabel(t.tipo))));
  const words = el("input", { id: "memory-words", type: "search", maxlength: "2048", placeholder: "Qué quieres saber" });
  const closed = el("input", { id: "memory-closed", type: "checkbox" });
  const review = el("input", { id: "memory-review", type: "checkbox" });
  const create = info.puedeEscribir ? el("button", { type: "button", id: "memory-new", text: "Nueva entrada" }) : null;
  const download = el("a", { class: "button secondary", id: "memory-export", href: "/api/team-memory/export", text: "Descargar" });
  const search = el("form", { class: "panel memory-filters", role: "search" },
    field("memory-project", "Proyecto", project), field("memory-words", "Buscar", words), field("memory-kind", "Tipo", kind),
    el("label", { class: "settings-check" }, closed, "Mostrar también lo cerrado"), el("label", { class: "settings-check" }, review, "Solo lo que hay que revisar porque su evidencia cambió"),
    el("div", { class: "settings-actions" }, el("button", { type: "submit", class: "secondary", text: "Buscar" }), create, download));
  const status = el("p", { role: "status", "aria-live": "polite", class: "compact", id: "memory-status" });
  const editor = el("div", { id: "memory-editor" });
  const list = el("div", { id: "memory-list" });
  root.append(search, status, editor, list);

  function projects() {
    project.replaceChildren(option("", "Todos los proyectos"), ...info.proyectos.map((p) => option(p.nombre, p.nombre + " (" + p.abiertas + ")", p.nombre === filters.proyecto)));
    download.href = "/api/team-memory/export" + (filters.proyecto ? "?proyecto=" + encodeURIComponent(filters.proyecto) : "");
  }

  function evidenceView(entry) {
    if (!entry.evidencias.length) return null;
    return el("ul", { class: "memory-evidence" }, ...entry.evidencias.map((e) => {
      const item = el("li", {}, el("strong", { text: memoryLabel(e.tipo) + ": " }));
      if (e.tipo === "enlace" && /^https?:\/\//i.test(e.referencia)) item.append(el("a", { href: e.referencia, rel: "noopener noreferrer", target: "_blank", text: e.referencia }));
      else if (e.documento) item.append(e.enlace ? el("a", { href: e.enlace, target: "_blank", rel: "noopener", text: e.documento + (e.pagina ? ", página " + e.pagina : "") }) : e.documento + (e.pagina ? ", página " + e.pagina : ""));
      else if (e.estado === "no-disponible") item.append(el("span", { class: "muted", text: "ya no está disponible o no tienes acceso" }));
      else item.append(e.tipo === "documento" ? "cita guardada" : e.referencia);
      if (e.revision) item.append(" @" + e.revision);
      if (e.texto) item.append(" ", el("code", { text: e.texto }));
      if (e.nota) item.append(" — " + e.nota);
      const state = { cambio: e.tipo === "codigo" ? "el archivo ya no dice esto" : "el documento cambió y ya no tiene este pasaje", "no-encontrado": "el archivo ya no está", "sin-comprobar": "sin comprobar aquí",
        vigente: e.tipo === "codigo" ? (e.lineas ? "vigente, ahora en la línea " + e.lineas : "vigente") : null }[e.estado];
      if (state) item.append(" ", el("span", { class: e.estado === "cambio" || e.estado === "no-encontrado" ? "doc-badge hidden-doc" : "compact muted", text: state }));
      return item;
    }));
  }

  function heading(entry) {
    return el("p", { class: "memory-meta" }, el("span", { class: "doc-badge", text: memoryLabel(entry.tipo) }), " ",
      el("span", { class: "doc-badge" + (entry.cerrada ? " hidden-doc" : ""), text: memoryLabel(entry.estado) }), " ",
      ...(entry.certeza ? [el("span", { class: "doc-badge" + (entry.certeza === "hipotesis" ? " hidden-doc" : ""), text: memoryLabel(entry.certeza) }), " "] : []),
      ...(entry.porRevisar ? [el("span", { class: "doc-badge hidden-doc", text: "Por revisar" }), " "] : []), entry.proyecto + " · " + memoryPlace(entry));
  }

  /** Lo que corrige una entrada. Sin acceso al documento, el servidor no envía sus palabras. */
  function datum(entry) {
    if (entry.tipo !== "correccion") return null;
    if (!entry.documento) return el("p", { class: "muted", text: "Corrige un documento que ya no está o que no puedes abrir." });
    return el("div", { class: "memory-datum" }, el("p", {}, el("strong", { text: entry.documento })), el("p", {}, "Dice: ", el("del", { text: entry.dice })), el("p", {}, "Debe decir: ", el("ins", { text: entry.debeDecir })),
      entry.porRevisar ? el("p", { class: "compact", text: "El documento se publicó con cambios: ese sitio ya no dice eso, pero tampoco se encuentra lo correcto. Revisa si la corrección sigue haciendo falta." })
        : entry.cerrada ? null : el("p", { class: "compact muted", text: "Se muestra junto a las respuestas que citan ese pasaje y se cierra sola cuando se publique el documento corregido." }));
  }

  async function refresh(message) {
    const token = ++painting;
    status.textContent = "Buscando…";
    const query = new URLSearchParams();
    for (const key of filters.porRevisar ? ["proyecto"] : ["proyecto", "consulta", "tipo"]) if (filters[key]) query.set(key, filters[key]);
    if (filters.porRevisar) query.set("porRevisar", "true");
    else if (filters.cerradas) query.set("cerradas", "true");
    const [found, overview] = [await uxFetch("/api/team-memory/entries?" + query), await uxFetch("/api/team-memory")];
    if (token !== painting) return;
    if (overview.outcome.kind === "ok") { info = overview.value; projects(); }
    if (found.outcome.kind !== "ok") { status.textContent = ""; list.replaceChildren(el("p", { class: "product-notice warning", role: "alert", text: found.outcome.message })); return; }
    const { entradas, total, cerradasNoMostradas, sinComprobar } = found.value;
    status.textContent = (message ? message + " " : "") + (total === 0 ? (filters.porRevisar ? "No hay nada por revisar." : "No hay entradas.") : entradas.length < total ? `Se muestran ${entradas.length} de ${total} entradas: usa la búsqueda para acotar.` : total === 1 ? "1 entrada." : total + " entradas.")
      + (cerradasNoMostradas ? ` ${cerradasNoMostradas} cerradas sin mostrar.` : "") + (sinComprobar ? ` Quedaron ${sinComprobar} sin comprobar: elige un proyecto para acotar.` : "");
    list.replaceChildren(...entradas.map((entry) => {
      const open = el("button", { type: "button", class: "link-button", text: entry.titulo });
      open.addEventListener("click", () => show(entry.id));
      const body = entry.cuerpo ?? "";
      return el("article", { class: "panel memory-entry", "data-id": entry.id }, el("h2", {}, open), heading(entry), datum(entry),
        body ? el("p", { class: "memory-body", text: body.length > 400 ? body.slice(0, 400) + "…" : body }) : null,
        signature(entry));
    }));
    if (!info.proyectos.length) list.replaceChildren(el("p", { class: "empty-state", text: info.puedeEscribir
      ? "Todavía no hay nada anotado. Crea la primera entrada o conecta un agente por MCP: usará consultar-contexto y actualizar-contexto."
      : "Todavía no hay nada anotado." }));
  }

  const signature = (entry) => el("p", { class: "compact muted", text: `Revisión ${entry.revision} · ${memoryDate(entry.actualizado)} · ${memoryAuthor(entry.actualizadoPor)}` });

  function focus(panel) {
    editor.replaceChildren(panel);
    panel.querySelector("h2")?.setAttribute("tabindex", "-1");
    panel.querySelector("h2")?.focus();
    panel.scrollIntoView({ block: "start" });
  }

  async function show(id, message) {
    const found = await uxFetch("/api/team-memory/entries/" + encodeURIComponent(id));
    if (found.outcome.kind !== "ok") { status.textContent = found.outcome.message; return; }
    const { entrada: entry, historial } = found.value;
    const close = el("button", { type: "button", class: "secondary", text: "Cerrar" });
    close.addEventListener("click", () => editor.replaceChildren());
    const actions = el("div", { class: "settings-actions" });
    if (info.puedeEscribir) {
      const edit = el("button", { type: "button", id: "memory-edit", text: "Cambiar" });
      edit.addEventListener("click", () => form(entry));
      actions.append(edit);
    }
    actions.append(close);
    if (info.puedeBorrar) actions.append(eraser(entry));
    focus(el("section", { class: "panel memory-detail" }, el("h2", { text: entry.titulo }), heading(entry), message ? el("p", { class: "product-notice", role: "status", text: message }) : null, datum(entry),
      entry.cuerpo ? el("p", { class: "memory-body", text: entry.cuerpo }) : null, evidenceView(entry), signature(entry), actions,
      el("details", {}, el("summary", { text: historial.length === 1 ? "Historial: 1 revisión" : `Historial: ${historial.length} revisiones` }),
        ...historial.map((r) => el("div", { class: "memory-revision" }, el("h3", { text: `Revisión ${r.revision} · ${memoryDate(r.fecha)}` }),
          el("p", { class: "compact muted", text: memoryAuthor(r.autor) + (r.motivo ? " · " + r.motivo : "") }), el("p", { text: `${r.titulo} (${memoryLabel(r.estado)}${r.certeza ? ", " + memoryLabel(r.certeza).toLowerCase() : ""})` }), r.dice ? el("p", { class: "compact", text: `Dice «${r.dice}», debe decir «${r.debeDecir}».` }) : null, r.cuerpo ? el("p", { class: "memory-body", text: r.cuerpo }) : null)))));
  }

  function eraser(entry) {
    const box = el("span");
    const ask = el("button", { type: "button", class: "secondary", text: "Borrar del todo" });
    ask.addEventListener("click", () => {
      const yes = el("button", { type: "button", id: "memory-erase", text: "Sí, borrar con su historial" });
      yes.addEventListener("click", async () => {
        yes.disabled = true;
        const result = await post("/api/team-memory/entries/" + entry.id + "/erase", { revision: entry.revision, confirmar: true });
        if (result.outcome.kind !== "ok") { yes.disabled = false; box.append(el("span", { role: "alert", class: "compact", text: " " + (result.value.error ?? result.outcome.message) })); return; }
        editor.replaceChildren(); refresh("Entrada borrada.");
      });
      box.replaceChildren(el("span", { class: "compact", text: "No se puede recuperar. Para dejarla fuera de uso basta con cerrarla. " }), yes);
    });
    box.append(ask);
    return box;
  }

  function form(entry, draft, conflict) {
    const value = { ...(entry ?? { proyecto: filters.proyecto, tipo: "hallazgo", titulo: "", cuerpo: "", estado: "", alcance: "proyecto", clave: "", evidencias: [] }), ...draft };
    const projectInput = el("input", { id: "entry-project", maxlength: "80", list: "entry-projects", value: value.proyecto, disabled: Boolean(entry) });
    const kindInput = el("select", { id: "entry-kind", disabled: Boolean(entry) }, ...info.tipos.map((t) => option(t.tipo, memoryLabel(t.tipo), t.tipo === value.tipo)));
    const statusInput = el("select", { id: "entry-status" });
    const states = () => statusInput.replaceChildren(...info.tipos.find((t) => t.tipo === kindInput.value).estados.map((s) => option(s.estado, memoryLabel(s.estado), s.estado === value.estado)));
    states(); kindInput.addEventListener("change", states);
    const certainty = el("select", { id: "entry-certainty" }, ...["hipotesis", "comprobada"].map((c) => option(c, memoryLabel(c), c === value.certeza)));
    const certaintyField = field("entry-certainty", "Certeza", certainty, "Comprobada necesita una evidencia: un documento, una prueba, un enlace o código con su texto entre « ».");
    const says = el("input", { id: "entry-says", maxlength: "500", value: value.dice ?? "" }), should = el("input", { id: "entry-should", maxlength: "500", value: value.debeDecir ?? "" });
    const datumFields = el("div", {}, field("entry-says", "El documento dice", says, "Las palabras exactas del pasaje, solo las que están mal."), field("entry-should", "Debe decir", should));
    const kinds = () => { certaintyField.hidden = kindInput.value !== "hallazgo"; datumFields.hidden = kindInput.value !== "correccion"; };
    kinds(); kindInput.addEventListener("change", kinds);
    const title = el("input", { id: "entry-title", maxlength: "200", value: value.titulo });
    const body = el("textarea", { id: "entry-body", rows: "8", maxlength: "16000" }); body.value = value.cuerpo ?? "";
    const level = el("select", { id: "entry-level" }, ...info.alcances.map((a) => option(a, memoryLabel(a), a === value.alcance)));
    const key = el("input", { id: "entry-key", maxlength: "260", value: value.clave ?? "" });
    const keyField = field("entry-key", "Cuál", key, "El tema, el componente (por ejemplo src/Pagos) o la ruta del archivo.");
    const levels = () => { keyField.hidden = level.value === "proyecto"; }; levels(); level.addEventListener("change", levels);
    const evidence = el("textarea", { id: "entry-evidence", rows: "3" }); evidence.value = draft?.evidenciasTexto ?? formatEvidence(value.evidencias);
    const reason = el("input", { id: "entry-reason", maxlength: "500", value: draft?.motivo ?? "" });
    const author = info.autorComprobado ? null : el("input", { id: "entry-author", maxlength: "200", value: draft?.autor ?? sessionStorage.getItem("rag-memory-author") ?? "" });
    const save = el("button", { type: "submit", text: "Guardar" });
    const cancel = el("button", { type: "button", class: "secondary", text: "Cancelar" });
    cancel.addEventListener("click", () => entry ? show(entry.id) : editor.replaceChildren());
    const error = el("p", { role: "alert", class: "product-notice warning", hidden: true });
    const request = crypto.randomUUID ? crypto.randomUUID() : null;
    const panel = el("form", { class: "panel memory-form" }, el("h2", { text: entry ? "Cambiar entrada" : "Nueva entrada" }), conflict ?? null,
      field("entry-project", "Proyecto", projectInput), el("datalist", { id: "entry-projects" }, ...info.proyectos.map((p) => option(p.nombre, p.nombre))),
      field("entry-kind", "Tipo", kindInput), datumFields, field("entry-title", "Título", title, "Una frase que se entienda sola."), field("entry-body", "Texto", body, "Qué se sabe, qué se decidió y por qué, o qué falta. En una corrección, cómo se sabe el dato correcto."),
      field("entry-status", "Estado", statusInput), certaintyField, field("entry-level", "Se aplica a", level), keyField,
      field("entry-evidence", "Evidencias, una por línea", evidence, "Por ejemplo: codigo src/Pagos/Cierre.cs:40 @a1b2c3 «Math.Round(total)» — aquí se redondea; enlace https://…; prueba dotnet test — 36 correctas."),
      entry ? field("entry-reason", "Motivo del cambio", reason) : null, author ? field("entry-author", "Tu nombre", author, "Esta instalación no tiene cuentas: se guarda como nombre declarado.") : null,
      error, el("div", { class: "settings-actions" }, save, cancel));
    panel.addEventListener("submit", async (event) => {
      event.preventDefault(); error.hidden = true;
      const fail = (text) => { error.textContent = text; error.hidden = false; save.disabled = false; };
      let list;
      try { list = parseEvidence(evidence.value); } catch (e) { fail(e.message); return; }
      save.disabled = true;
      if (author) sessionStorage.setItem("rag-memory-author", author.value.trim());
      const common = { certeza: kindInput.value === "hallazgo" ? certainty.value : null, dice: kindInput.value === "correccion" ? says.value : null, debeDecir: kindInput.value === "correccion" ? should.value : null, titulo: title.value, cuerpo: body.value, estado: statusInput.value, alcance: level.value, clave: level.value === "proyecto" ? null : key.value, evidencias: list, autor: author?.value.trim() || null, solicitud: request };
      const result = await post("/api/team-memory/entries" + (entry ? "/" + entry.id : ""), entry ? { ...common, revision: entry.revision, motivo: reason.value.trim() || null } : { ...common, proyecto: projectInput.value, tipo: kindInput.value });
      if (result.status === 409 && result.value.code === "revision") {
        const current = result.value.entrada;
        form(current, { titulo: title.value, cuerpo: body.value, estado: statusInput.value, alcance: level.value, clave: key.value, certeza: certainty.value, dice: says.value, debeDecir: should.value, evidenciasTexto: evidence.value, motivo: reason.value, autor: author?.value },
          el("div", { class: "product-notice warning", role: "alert" }, el("p", { text: `Esta entrada cambió mientras la editabas (${result.value.cambiados.map(memoryLabel).join(", ")}) y no se guardó nada. Último cambio: ${memoryAuthor(current.actualizadoPor)}. Abajo está lo que escribiste; esta es la versión actual:` }),
            el("p", {}, el("strong", { text: current.titulo }), " (" + memoryLabel(current.estado) + ")"), datum(current), current.cuerpo ? el("p", { class: "memory-body", text: current.cuerpo }) : null,
            current.evidencias.length ? el("p", { class: "memory-body", text: formatEvidence(current.evidencias) }) : null, el("p", { text: "Al guardar, tu texto sustituirá a esa versión, que quedará en el historial." })));
        return;
      }
      if (result.outcome.kind !== "ok") { fail(result.value.error ?? result.outcome.message); return; }
      if (!entry) filters.proyecto = filters.proyecto && result.value.proyecto;
      await show(result.value.id, "Guardado."); refresh();
    });
    focus(panel);
  }

  search.addEventListener("submit", (event) => { event.preventDefault(); filters.consulta = words.value.trim(); refresh(); });
  project.addEventListener("change", () => { filters.proyecto = project.value; refresh(); });
  kind.addEventListener("change", () => { filters.tipo = kind.value; refresh(); });
  closed.addEventListener("change", () => { filters.cerradas = closed.checked; refresh(); });
  review.addEventListener("change", () => { filters.porRevisar = review.checked; words.disabled = kind.disabled = closed.disabled = review.checked; refresh(); });
  create?.addEventListener("click", () => form(null));
  projects(); await refresh();

  // Desde Preguntar: «#corregir=<cita>» abre la corrección de ese pasaje y «#entrada=<id>», una entrada.
  async function follow() {
    const [name, value] = decodeURIComponent(location.hash.slice(1)).split("=", 2);
    if (name === "entrada" && /^[0-9a-f]{32}$/.test(value ?? "")) await show(value);
    else if (name === "corregir" && info.puedeEscribir && /^[\w-]{8,128}\/[\w-]{8,128}$/.test(value ?? "")) {
      const passage = await uxFetch("/api/evidence/" + value);
      form(null, { tipo: "correccion", proyecto: filters.proyecto || info.proyectos[0]?.nombre || "Documentos", titulo: "Corrección de un dato", evidenciasTexto: "documento " + value },
        passage.outcome.kind === "ok" ? el("details", { class: "memory-passage", open: true }, el("summary", { text: "Pasaje que corriges" }), el("p", { class: "memory-body", text: passage.value.text })) : null);
      editor.querySelector("#entry-says").focus();
    }
  }
  window.addEventListener("hashchange", follow);
  await follow();
})();
if (typeof module !== "undefined") module.exports = { formatEvidence, parseEvidence, memoryAuthor, memoryPlace };
