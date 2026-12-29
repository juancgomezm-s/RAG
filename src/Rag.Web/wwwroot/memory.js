"use strict";
// Memoria del equipo. Cada cambio parte de la revisión que se leyó: si otra persona o un agente la cambió antes, el servidor
// no guarda nada y la pantalla conserva lo escrito junto a la versión actual para decidir qué se queda.
const memoryLabels = {
  hallazgo: "Hallazgo", tarea: "Tarea", decision: "Decisión", vigente: "Vigente", descartado: "Descartado", descartada: "Descartada", pendiente: "Pendiente",
  "en-curso": "En curso", hecha: "Hecha", reemplazada: "Reemplazada", proyecto: "Todo el proyecto", tema: "Tema", componente: "Componente", archivo: "Archivo",
  documento: "Documento", codigo: "Código", enlace: "Enlace", prueba: "Prueba", titulo: "título", cuerpo: "texto", estado: "estado", alcance: "alcance", evidencias: "evidencias",
  correccion: "Corrección", aplicada: "Aplicada", comprobada: "Comprobada", hipotesis: "Hipótesis", certeza: "certeza", dice: "dice", debeDecir: "debe decir", quedo: "en qué quedó",
  nueva: "Nueva", cerrada: "Cerrada", reabierta: "Reabierta", cambiada: "Cambiada"
};
const changeTitles = { proyecto: "Proyecto", tipo: "Tipo", titulo: "Título", dice: "El documento dice", debeDecir: "Debe decir", cuerpo: "Texto", quedo: "En qué quedó", estado: "Estado", certeza: "Certeza", alcance: "Se aplica a", evidencias: "Evidencias" };
/** Los estados y tipos viajan con su clave: aquí se leen como en el resto de la pantalla. */
const changeText = (field, text) => ["tipo", "estado", "certeza"].includes(field) ? memoryLabel(text) : field === "alcance" ? text[0].toUpperCase() + text.slice(1) : text;
const memoryLabel = (value) => memoryLabels[value] ?? value;
const memoryDate = (value) => new Date(value).toLocaleString("es", { dateStyle: "medium", timeStyle: "short" });
const memoryAuthor = (author) => author.nombre + (author.comprobado || author.nombre === "sin identificar" ? "" : " (nombre declarado)") + (author.agente ? " con " + author.agente : "");
const memoryApproval = (approval) => !approval ? "" : approval.declarada ? " · aprobación declarada por el agente" : !approval.comprobado && approval.nombre === "sin identificar" ? " · aprobada en la pantalla"
  : " · aprobada por " + approval.nombre + (approval.comprobado ? "" : " (nombre declarado)");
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
  const waiting = el("div", { id: "memory-waiting" });
  const resume = el("div", { id: "memory-resume" });
  const editor = el("div", { id: "memory-editor" });
  const list = el("div", { id: "memory-list" });
  root.append(waiting, editor, resume, search, status, list);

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
        body ? el("p", { class: "memory-body", text: body.length > 400 ? body.slice(0, 400) + "…" : body }) : null, progress(entry),
        signature(entry));
    }));
    if (!info.proyectos.length) list.replaceChildren(el("p", { class: "empty-state", text: info.puedeEscribir
      ? "Todavía no hay nada anotado. Crea la primera entrada o conecta un agente por MCP: usará consultar-contexto y actualizar-contexto."
      : "Todavía no hay nada anotado." }));
  }

  const signature = (entry) => el("p", { class: "compact muted", text: `Revisión ${entry.revision} · ${memoryDate(entry.actualizado)} · ${memoryAuthor(entry.actualizadoPor)}${memoryApproval(entry.aprobada)}` });
  const progress = (entry) => entry.quedo ? el("div", { class: "memory-progress" }, el("strong", { text: "En qué quedó" }), el("p", { class: "memory-body", text: entry.quedo })) : null;
  const opener = (id, title) => { const button = el("button", { type: "button", class: "link-button", text: title }); button.addEventListener("click", () => show(id)); return button; };
  const declaredName = () => info.autorComprobado ? null : sessionStorage.getItem("rag-memory-author") || null;

  /** El antes y el después, campo por campo: lo que se quita, lo que se pone y, si ayuda a situarse, la línea de al lado. */
  function changesView(changes) {
    return el("dl", { class: "memory-changes" }, ...changes.flatMap((change) => [el("dt", { text: changeTitles[change.campo] ?? change.campo }),
      el("dd", {}, ...change.lineas.map((line) => line.signo === "-" ? el("del", {}, el("span", { class: "visually-hidden", text: "Se quita: " }), changeText(change.campo, line.texto))
        : line.signo === "+" ? el("ins", {}, el("span", { class: "visually-hidden", text: "Se pone: " }), changeText(change.campo, line.texto)) : el("span", { class: "muted", text: line.texto })))]));
  }

  /** Desde un formulario se abren aparte, para no perder lo escrito. */
  const alike = (entries, apart) => el("ul", {}, ...entries.map((e) => el("li", {}, apart ? el("a", { href: "/memory.html#entrada=" + e.id, target: "_blank", rel: "noopener", text: e.titulo }) : opener(e.id, e.titulo), ` (${memoryLabel(e.tipo)}, ${memoryLabel(e.estado).toLowerCase()}, ${memoryAuthor(e.por)})`)));

  /** Lo que propusieron los agentes. No cuenta como sabido hasta que una persona lo aprueba. */
  async function proposals(message) {
    if (!info.puedeEscribir) return;
    const found = await uxFetch("/api/team-memory/proposals");
    if (found.outcome.kind !== "ok") { waiting.replaceChildren(el("p", { class: "product-notice warning", role: "alert", text: found.outcome.message })); return; }
    const items = found.value.propuestas;
    document.dispatchEvent(new CustomEvent("rag:waiting", { detail: items.length }));
    if (!items.length) { waiting.replaceChildren(...(message ? [el("p", { class: "product-notice", role: "status", text: message })] : [])); return; }
    waiting.replaceChildren(el("section", { class: "panel memory-proposals" }, el("h2", { text: items.length === 1 ? "1 propuesta por decidir" : items.length + " propuestas por decidir" }),
      message ? el("p", { class: "product-notice", role: "status", text: message }) : el("p", { class: "compact muted", text: items.length === 1 ? "La hizo un agente. No aparece en las respuestas hasta que alguien la aprueba." : "Las hizo un agente. No aparecen en las respuestas hasta que alguien las aprueba." }), ...items.map((item) => {
        const problem = el("p", { role: "alert", class: "product-notice warning", hidden: true });
        const decide = async (button, aprobar) => {
          button.disabled = true; problem.hidden = true;
          const result = await post("/api/team-memory/proposals/" + item.id + "/decide", { aprobar, autor: declaredName() });
          if (result.outcome.kind !== "ok" && result.status !== 404) { problem.textContent = result.value.error ?? result.outcome.message; problem.hidden = false; button.disabled = false; return; }
          await proposals(result.status === 404 ? "Esa propuesta ya se había decidido." : aprobar ? "Propuesta guardada en la memoria del equipo." : "Propuesta descartada."); refresh(); going();
        };
        const accept = el("button", { type: "button", class: "memory-accept", text: "Aprobar", disabled: item.desactualizada });
        const edit = el("button", { type: "button", class: "secondary", text: item.desactualizada ? "Revisar con la versión actual" : "Editar antes de guardar" });
        const discard = el("button", { type: "button", class: "secondary", text: "Descartar" });
        accept.addEventListener("click", () => decide(accept, true)); discard.addEventListener("click", () => decide(discard, false));
        edit.addEventListener("click", async () => {
          let entry = null;
          if (item.entrada) { const current = await uxFetch("/api/team-memory/entries/" + item.entrada); if (current.outcome.kind !== "ok") { problem.textContent = current.outcome.message; problem.hidden = false; return; } entry = current.value.entrada; }
          const { proyecto, tipo, titulo, cuerpo, estado, certeza, alcance, clave, dice, debeDecir, quedo, evidencias } = item.contenido;
          form(entry, { ...(entry ? {} : { proyecto, tipo }), titulo, cuerpo, estado, certeza, alcance, clave, dice, debeDecir, quedo, evidenciasTexto: formatEvidence(evidencias), motivo: item.motivo ?? "", propuesta: item.id });
        });
        return el("article", { class: "memory-proposal", "data-id": item.id }, el("h3", { text: item.entrada ? "Cambio de «" + item.tituloActual + "»" : "Nueva: " + item.contenido.titulo }),
          el("p", { class: "compact muted", text: `${item.contenido.proyecto} · ${memoryAuthor(item.por)} · ${memoryDate(item.creada)}${item.motivo ? " · " + item.motivo : ""}` }), changesView(item.cambios),
          item.parecidas.length ? el("div", { class: "product-notice warning" }, el("p", { text: "Ya hay notas parecidas. Si es lo mismo, descarta esta y cambia la que hay:" }), alike(item.parecidas)) : null,
          item.repetidas.length ? el("p", { class: "product-notice warning", text: (item.entrada ? "Hay otra propuesta para esta misma entrada; al aprobar una, la otra dejará de valer: " : "Otra propuesta parece lo mismo: ") + item.repetidas.map((x) => `«${x.titulo}», de ${memoryAuthor(x.por)}`).join("; ") + "." }) : null,
          item.desactualizada ? el("p", { class: "product-notice warning", text: "La entrada cambió después de esta propuesta: aprobarla taparía ese cambio." }) : null,
          problem, el("div", { class: "settings-actions" }, accept, edit, discard));
      })));
  }

  /** Lo propio y lo que cambió desde la última vez que esta persona anotó algo. */
  async function going() {
    const query = new URLSearchParams(), name = declaredName();
    if (filters.proyecto) query.set("proyecto", filters.proyecto);
    if (name) query.set("autor", name);
    const found = await uxFetch("/api/team-memory/resume?" + query);
    if (found.outcome.kind !== "ok") { resume.replaceChildren(); return; }
    const { tuyas, tuyasTotal, cambios, cambiosTotal, otras, otrasTotal, desde, desdeTuUltimaAnotacion, sinEmpezar } = found.value;
    if (!tuyas.length && !cambios.length && !otras.length) { resume.replaceChildren(); return; }
    const more = (total, shown) => total > shown ? el("p", { class: "compact muted", text: `Hay ${total - shown} más.` }) : null;
    const task = (e) => el("li", {}, opener(e.id, e.titulo), ` (${memoryLabel(e.estado).toLowerCase()}, ${memoryAuthor(e.por ?? e.actualizadoPor)}, ${memoryDate(e.actualizado)})`, e.quedo ? el("p", { class: "memory-left", text: "Quedó: " + e.quedo }) : null);
    const block = (title, id, items, total) => items.length ? el("section", { id }, el("h3", { text: title }), el("ul", {}, ...items), more(total, items.length)) : null;
    const open = resume.querySelector("details")?.open ?? true;
    resume.replaceChildren(el("details", { class: "panel memory-going", open }, el("summary", { text: "Para retomar" }),
      block("Tus tareas abiertas", "resume-own", tuyas.map(task), tuyasTotal), block("Tareas en curso" + (tuyas.length || name || info.autorComprobado ? " de otros" : ""), "resume-others", otras.map(task), otrasTotal),
      block(desdeTuUltimaAnotacion ? `Qué cambió desde tu última anotación (${memoryDate(desde)})` : "Qué cambió en los últimos siete días", "resume-changes",
        cambios.map((c) => el("li", {}, memoryLabel(c.que) + (c.que === "cambiada" && c.campos.length ? " (" + c.campos.map(memoryLabel).join(", ") + ")" : "") + ": ", opener(c.entrada.id, c.entrada.titulo), ` (${memoryAuthor(c.entrada.por)}, ${memoryDate(c.entrada.actualizado)})`)), cambiosTotal),
      sinEmpezar ? el("p", { class: "compact muted", text: sinEmpezar === 1 ? "Hay 1 tarea pendiente que nadie ha empezado." : `Hay ${sinEmpezar} tareas pendientes que nadie ha empezado.` }) : null,
      !name && !info.autorComprobado ? el("p", { class: "compact muted", text: "Esta instalación no tiene cuentas: al anotar algo con tu nombre, aquí verás lo tuyo." }) : null));
  }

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
      entry.cuerpo ? el("p", { class: "memory-body", text: entry.cuerpo }) : null, progress(entry), evidenceView(entry), signature(entry), actions,
      el("details", {}, el("summary", { text: historial.length === 1 ? "Historial: 1 revisión" : `Historial: ${historial.length} revisiones` }),
        ...historial.map((r) => el("div", { class: "memory-revision" }, el("h3", { text: `Revisión ${r.revision} · ${memoryDate(r.fecha)}` }),
          el("p", { class: "compact muted", text: memoryAuthor(r.autor) + memoryApproval(r.aprobada) + (r.motivo ? " · " + r.motivo : "") }), el("p", { text: `${r.titulo} (${memoryLabel(r.estado)}${r.certeza ? ", " + memoryLabel(r.certeza).toLowerCase() : ""})` }), r.dice ? el("p", { class: "compact", text: `Dice «${r.dice}», debe decir «${r.debeDecir}».` }) : null, r.cuerpo ? el("p", { class: "memory-body", text: r.cuerpo }) : null,
          r.quedo ? el("p", { class: "memory-body", text: "Quedó: " + r.quedo }) : null, info.puedeEscribir && r.revision !== entry.revision ? returner(entry, r) : null)))));
  }

  /** Volver a una versión crea otra revisión: lo de ahora queda en el historial. */
  function returner(entry, revision) {
    const box = el("div", { class: "memory-return" }), ask = el("button", { type: "button", class: "secondary", text: "Volver a esta versión" });
    ask.addEventListener("click", () => {
      const reason = el("input", { id: "return-reason", maxlength: "500" }), go = el("button", { type: "button", id: "memory-return", text: `Sí, volver a la revisión ${revision.revision}` }), problem = el("p", { role: "alert", class: "product-notice warning", hidden: true });
      go.addEventListener("click", async () => {
        go.disabled = true; problem.hidden = true;
        const result = await post("/api/team-memory/entries/" + entry.id, { revision: entry.revision, volverA: revision.revision, motivo: reason.value.trim() || null, autor: declaredName() });
        if (result.outcome.kind !== "ok") { problem.textContent = result.value.error ?? result.outcome.message; problem.hidden = false; go.disabled = false; return; }
        await show(entry.id, `Se volvió a la revisión ${revision.revision}. La versión anterior sigue en el historial.`); refresh(); going();
      });
      box.replaceChildren(field("return-reason", "Por qué vuelves a esta versión", reason), problem, el("div", { class: "settings-actions" }, go)); reason.focus();
    });
    box.append(ask);
    return box;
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
    const left = el("textarea", { id: "entry-progress", rows: "3", maxlength: "1500" }); left.value = value.quedo ?? "";
    const leftField = field("entry-progress", "En qué quedó", left, "Lo último que se hizo y el siguiente paso, para quien la retome.");
    const kinds = () => { certaintyField.hidden = kindInput.value !== "hallazgo"; datumFields.hidden = kindInput.value !== "correccion"; leftField.hidden = kindInput.value !== "tarea"; };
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
    const similar = el("div", { class: "product-notice warning", role: "alert", hidden: true });
    const panel = el("form", { class: "panel memory-form" }, el("h2", { text: entry ? "Cambiar entrada" : "Nueva entrada" }), conflict ?? null, draft?.propuesta ? el("p", { class: "product-notice", text: "Al guardar, tu texto sustituye a la propuesta del agente." }) : null,
      field("entry-project", "Proyecto", projectInput), el("datalist", { id: "entry-projects" }, ...info.proyectos.map((p) => option(p.nombre, p.nombre))),
      field("entry-kind", "Tipo", kindInput), datumFields, field("entry-title", "Título", title, "Una frase que se entienda sola."), field("entry-body", "Texto", body, "Qué se sabe, qué se decidió y por qué, o qué falta. En una corrección, cómo se sabe el dato correcto."),
      field("entry-status", "Estado", statusInput), leftField, certaintyField, field("entry-level", "Se aplica a", level), keyField,
      field("entry-evidence", "Evidencias, una por línea", evidence, "Por ejemplo: codigo src/Pagos/Cierre.cs:40 @a1b2c3 «Math.Round(total)» — aquí se redondea; enlace https://…; prueba dotnet test — 36 correctas."),
      entry ? field("entry-reason", "Motivo del cambio", reason) : null, author ? field("entry-author", "Tu nombre", author, "Esta instalación no tiene cuentas: se guarda como nombre declarado.") : null,
      error, similar, el("div", { class: "settings-actions" }, save, cancel));
    let another = false;
    panel.addEventListener("submit", async (event) => {
      event.preventDefault(); error.hidden = similar.hidden = true;
      const fail = (text) => { error.textContent = text; error.hidden = false; save.disabled = false; };
      let list;
      try { list = parseEvidence(evidence.value); } catch (e) { fail(e.message); return; }
      save.disabled = true;
      if (author) sessionStorage.setItem("rag-memory-author", author.value.trim());
      const common = { certeza: kindInput.value === "hallazgo" ? certainty.value : null, dice: kindInput.value === "correccion" ? says.value : null, debeDecir: kindInput.value === "correccion" ? should.value : null, quedo: kindInput.value === "tarea" ? left.value : null, propuesta: draft?.propuesta ?? null, titulo: title.value, cuerpo: body.value, estado: statusInput.value, alcance: level.value, clave: level.value === "proyecto" ? null : key.value, evidencias: list, autor: author?.value.trim() || null, solicitud: request };
      const result = await post("/api/team-memory/entries" + (entry ? "/" + entry.id : ""), entry ? { ...common, revision: entry.revision, motivo: reason.value.trim() || null } : { ...common, proyecto: projectInput.value, tipo: kindInput.value, aunqueHayaParecidas: another });
      if (result.status === 409 && result.value.code === "revision") {
        const current = result.value.entrada;
        form(current, { titulo: title.value, cuerpo: body.value, estado: statusInput.value, alcance: level.value, clave: key.value, certeza: certainty.value, dice: says.value, debeDecir: should.value, quedo: left.value, propuesta: draft?.propuesta, evidenciasTexto: evidence.value, motivo: reason.value, autor: author?.value },
          el("div", { class: "product-notice warning", role: "alert" }, el("p", { text: `Esta entrada cambió mientras la editabas (${result.value.cambiados.map(memoryLabel).join(", ")}) y no se guardó nada. Último cambio: ${memoryAuthor(current.actualizadoPor)}. Abajo está lo que escribiste; esta es la versión actual:` }),
            el("p", {}, el("strong", { text: current.titulo }), " (" + memoryLabel(current.estado) + ")"), datum(current), current.cuerpo ? el("p", { class: "memory-body", text: current.cuerpo }) : null,
            current.evidencias.length ? el("p", { class: "memory-body", text: formatEvidence(current.evidencias) }) : null, el("p", { text: "Al guardar, tu texto sustituirá a esa versión, que quedará en el historial." })));
        return;
      }
      if (result.status === 409 && result.value.code === "parecida") {
        const anyway = el("button", { type: "submit", class: "secondary", text: "Guardar de todas formas" });
        anyway.addEventListener("click", () => { another = true; });
        similar.replaceChildren(el("p", { text: "Ya hay notas parecidas y no se guardó nada. Si es lo mismo, ábrela y cámbiala:" }), alike(result.value.parecidas, true), anyway);
        similar.hidden = false; save.disabled = false; similar.scrollIntoView({ block: "center" });
        return;
      }
      if (result.outcome.kind !== "ok") { fail(result.value.error ?? result.outcome.message); return; }
      if (!entry) filters.proyecto = filters.proyecto && result.value.proyecto;
      await show(result.value.id, "Guardado."); refresh(); going();
      if (draft?.propuesta) proposals();
    });
    focus(panel);
  }

  search.addEventListener("submit", (event) => { event.preventDefault(); filters.consulta = words.value.trim(); refresh(); });
  project.addEventListener("change", () => { filters.proyecto = project.value; refresh(); going(); });
  kind.addEventListener("change", () => { filters.tipo = kind.value; refresh(); });
  closed.addEventListener("change", () => { filters.cerradas = closed.checked; refresh(); });
  review.addEventListener("change", () => { filters.porRevisar = review.checked; words.disabled = kind.disabled = closed.disabled = review.checked; refresh(); });
  create?.addEventListener("click", () => form(null));
  projects(); await Promise.all([proposals(), going(), refresh()]);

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
if (typeof module !== "undefined") module.exports = { formatEvidence, parseEvidence, memoryAuthor, memoryApproval, memoryPlace };
