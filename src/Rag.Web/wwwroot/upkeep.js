"use strict";
// Bloque 6: uso y mantenimiento. El servidor hace un trabajo a la vez, de fondo; la pantalla solo lo pide, muestra su avance y
// su último resultado. Medir y comprobar no cambian nada; reconstruir rehace una copia que se deduce del índice.
const upkeepParts = {
  indice: "Índice de búsqueda", vectores: "Copia de vectores para buscar más rápido", originales: "Copia de los documentos publicados",
  comprobantes: "Comprobantes de publicaciones anteriores", memoria: "Memoria del equipo", calidad: "Banco de preguntas y revisiones", estado: "Estado y catálogo", otros: "Otros",
  documentos: "Documentos", cargas: "Cargas sin terminar", reemplazados: "Archivos reemplazados al cargar", espacio: "Archivos"
};
const upkeepTasks = { medir: "Medir el espacio", comprobar: "Comprobar la biblioteca", "reconstruir-vectores": "Reconstruir la copia de vectores" };
function upkeepBytes(bytes) {
  const units = ["bytes", "KiB", "MiB", "GiB", "TiB"];
  let unit = 0, value = bytes;
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++; }
  return value.toLocaleString("es", { maximumFractionDigits: unit === 0 || value >= 100 ? 0 : 1 }) + " " + units[unit];
}
function upkeepProgress(job) {
  const name = upkeepTasks[job.task] ?? job.task;
  if (job.state === "Stopping") return name + ": deteniendo…";
  const p = job.progress;
  if (!p) return name + "…";
  const part = upkeepParts[p.part] ?? p.part;
  if (p.total > 0) return name + ": " + part.toLowerCase() + ", " + p.done.toLocaleString("es") + " de " + p.total.toLocaleString("es") + ".";
  return name + ": " + part.toLowerCase() + (p.done > 0 ? ", " + p.done.toLocaleString("es") : "") + "…";
}
if (typeof module !== "undefined") module.exports = { upkeepBytes, upkeepProgress, upkeepParts };

if (typeof document !== "undefined") (async function () {
  const root = document.getElementById("upkeep-root");
  if (!root) return;
  const el = window.ragEl;
  const product = await window.ragProduct;
  if (!product?.can?.maintain) { root.append(el("p", { class: "product-notice warning", role: "alert", text: "Solo un administrador ve el uso y el mantenimiento de una biblioteca." })); return; }
  const post = (path, body) => uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const when = (value) => new Date(value).toLocaleString("es", { dateStyle: "medium", timeStyle: "short" });
  const count = (value) => value.toLocaleString("es");

  const status = el("p", { role: "status", "aria-live": "polite", class: "compact", id: "upkeep-status" });
  const stop = el("button", { type: "button", class: "secondary", id: "upkeep-stop", text: "Detener", hidden: true });
  const starts = {};
  const start = (task, text, kind) => {
    const button = starts[task] = el("button", { type: "button", class: kind, id: "upkeep-" + task, text });
    button.addEventListener("click", () => begin(task));
    return button;
  };
  const section = (id, title, ...nodes) => el("section", { class: "panel doc-section", id, "aria-labelledby": id + "-title" }, el("h2", { id: id + "-title", text: title }), ...nodes);
  const space = el("div"), memory = el("div"), work = el("div"), check = el("div"), copy = el("div"), backup = el("div");
  const copySection = section("upkeep-copy", "Copia de vectores", el("p", { class: "compact muted",
    text: "Se deduce del índice y hace más rápida la búsqueda por significado. Reconstrúyela si la comprobación la señala o para recuperar el espacio de publicaciones anteriores. Mientras tanto, las preguntas esperan." }),
    copy, el("div", { class: "settings-actions" }, start("reconstruir-vectores", "Reconstruir", "secondary")));
  root.append(
    el("div", { class: "settings-actions" }, status, stop),
    section("upkeep-space", "Espacio en disco", space, el("div", { class: "settings-actions" }, start("medir", "Medir de nuevo", "secondary"))),
    section("upkeep-memory", "Memoria", memory),
    section("upkeep-work", "Trabajos con documentos", work),
    section("upkeep-check", "Comprobar la biblioteca", el("p", { class: "compact muted",
      text: "Revisa las bases de datos y compara la copia de cada documento publicado con su huella. No cambia nada y se puede usar RAG mientras tanto." }),
      check, el("div", { class: "settings-actions" }, start("comprobar", "Comprobar ahora"))),
    copySection,
    section("upkeep-backup", "Respaldo", backup));

  let timer = 0, running = null;
  stop.addEventListener("click", async () => {
    if (!running) return;
    stop.disabled = true;
    const r = await post("/api/upkeep/cancel", { job: running });
    stop.disabled = false;
    if (r.outcome.kind !== "ok") status.textContent = r.outcome.message;
    await refresh();
  });
  async function begin(task) {
    for (const button of Object.values(starts)) button.disabled = true;
    const r = await post("/api/upkeep/start", { task });
    await refresh();
    if (r.outcome.kind !== "ok") status.textContent = r.outcome.message;
  }

  function table(title, parts, disk, folder) {
    const total = parts.reduce((sum, part) => sum + part.bytes, 0);
    const rows = parts.map((part) => el("tr", {}, el("th", { scope: "row", text: upkeepParts[part.part] ?? part.part }),
      el("td", { text: upkeepBytes(part.bytes) }), el("td", { text: count(part.files) })));
    return [el("h3", { text: title }), folder ? el("p", { class: "compact muted", text: folder }) : null,
      el("table", { class: "doc-table" }, el("thead", {}, el("tr", {}, el("th", { scope: "col", text: "Contenido" }), el("th", { scope: "col", text: "Tamaño" }), el("th", { scope: "col", text: "Archivos" }))),
        el("tbody", {}, ...rows)),
      el("p", { class: "compact", text: "Total: " + upkeepBytes(total) + "." + (disk ? " Quedan " + upkeepBytes(disk.freeBytes) + " libres de " + upkeepBytes(disk.totalBytes) + "." : "") })];
  }
  const fill = (node, ...children) => node.replaceChildren(...children.flat().filter(Boolean));
  const last = (data, task) => data.last.find((job) => job.task === task);
  const outcome = (job) => job ? el("p", { class: job.state === "Failed" ? "product-notice warning" : "compact", text: when(job.finishedUtc) + ": " + job.message }) : null;
  const command = (title, text) => {
    const button = el("button", { type: "button", class: "secondary", text: "Copiar" });
    button.addEventListener("click", async () => { await navigator.clipboard.writeText(text).then(() => { button.textContent = "Copiado"; }, () => { button.textContent = "Selecciona el texto y cópialo"; }); });
    return el("div", { class: "snippet" }, el("p", { class: "compact", text: title }), el("pre", {}, el("code", { text })), button);
  };

  function paint(data) {
    running = data.running?.id ?? null;
    status.textContent = data.running ? upkeepProgress(data.running) : "";
    stop.hidden = !running; if (data.running?.state === "Stopping") stop.disabled = true; else stop.disabled = false;
    for (const button of Object.values(starts)) button.disabled = Boolean(running);
    if (data.space) {
      fill(space, table("Almacenamiento de RAG", data.space.state, data.disks.state, data.folders.state),
        data.space.documents.length ? table("Carpeta de documentos", data.space.documents, data.disks.documents, data.folders.documents) : null,
        el("p", { class: "compact muted", text: "Medido: " + when(data.space.measuredUtc) + "." }));
    } else fill(space, el("p", { class: "muted", text: running ? "Midiendo…" : "Sin medir todavía." }));
    if (last(data, "medir")?.state === "Failed") space.append(outcome(last(data, "medir")));

    const m = data.memory;
    fill(memory, el("p", { text: "RAG usa " + upkeepBytes(m.processBytes) + " de memoria." }),
      m.vectorCopy ? el("p", { text: "Vectores en memoria: " + upkeepBytes(m.vectorBytes) + " de un máximo de " + upkeepBytes(m.vectorLimitMiB * 1048576) + "." }) : null,
      m.vectorCopy ? el("p", { class: "compact muted" }, "El máximo se cambia en ", el("a", { href: "/settings.html", text: "Configuración › Recursos" }), ". Lo que no cabe se lee del disco: tarda algo más y responde lo mismo.") : null);

    const publishing = data.publishing; const uploads = data.uploads || [];
    const jobs = [];
    if (publishing && publishing.state !== "Done") jobs.push(el("p", { text: publishing.state === "Running" ? "Publicación en curso: " + count(publishing.completed) + " documentos preparados, faltan " + count(publishing.remaining) + "."
      : "La última publicación no terminó. " + (publishing.error ?? "") }));
    if (uploads.length) jobs.push(el("p", { text: uploads.length === 1 ? "Hay 1 carga sin terminar." : "Hay " + count(uploads.length) + " cargas sin terminar." }),
      el("ul", {}, ...uploads.map((u) => el("li", { text: count(u.files) + (u.files === 1 ? " archivo, " : " archivos, ") + upkeepBytes(u.received) + " de " + upkeepBytes(u.bytes) + (u.owner ? ", de " + u.owner : "") + ", " + when(u.updatedUtc) }))));
    fill(work, jobs.length ? jobs : el("p", { class: "muted", text: "No hay publicaciones ni cargas pendientes." }),
      jobs.length ? el("p", { class: "compact" }, el("a", { href: "/documents.html", text: "Abrir Documentos" })) : null);

    const checked = last(data, "comprobar");
    fill(check, outcome(checked), checked?.findings ? el("ul", { class: "doc-checks" }, ...checked.findings.map((f) => el("li", { class: f.ok ? null : "doc-unreadable",
      text: (f.ok ? "Bien: " : "Problema: ") + (upkeepParts[f.part] ?? f.part).toLowerCase() + (f.ok ? (f.items > 1 ? " (" + count(f.items) + " documentos)" : "") : ". " + f.detail) }))) : null,
      checked?.findings?.some((f) => !f.ok) ? el("p", { class: "product-notice warning", text: advice(checked.findings.filter((f) => !f.ok)) }) : null);
    copySection.hidden = !m.vectorCopy;
    fill(copy, outcome(last(data, "reconstruir-vectores")));

    const b = data.backup;
    const tight = b.bytes !== null && data.disks.state && data.disks.state.freeBytes < b.bytes;
    fill(backup,
      el("p", { text: b.bytes === null ? "Mide el espacio para saber cuánto ocuparía." : "Contenido por respaldar: " + upkeepBytes(b.bytes) + " en " + count(b.files) + " archivos. El paquete se comprime." }),
      tight ? el("p", { class: "product-notice warning", text: "Este disco no tiene sitio para otro tanto. Guarda el paquete en otro disco." }) : null,
      b.files > b.maximumFiles ? el("p", { class: "product-notice warning", text: "Son más archivos de los que admite un paquete (" + count(b.maximumFiles) + "). Copia la carpeta con RAG detenido." }) : null,
      el("p", { class: "compact", text: "Incluye la copia de los documentos publicados, permisos, historial, memoria del equipo y banco de preguntas. No incluye la carpeta de documentos ni la copia de vectores, que se rehace sola." }),
      el("ol", {}, el("li", { text: "Detén RAG: el respaldo necesita que nadie escriba mientras tanto." }), el("li", {}, command("Crea el paquete en otra carpeta o en otro disco:", b.commands.create)),
        el("li", {}, command("Compruébalo:", b.commands.verify)), el("li", { text: "Vuelve a iniciar RAG." })),
      el("p", { class: "compact muted", text: "Los paquetes de hasta " + upkeepBytes(b.screenLimitBytes) + " también se comprueban en Herramientas avanzadas. Para llevar la biblioteca a otro equipo con sus documentos, usa «pilot portable-create»." }));
  }
  function advice(wrong) {
    const parts = wrong.map((f) => f.part);
    if (parts.every((part) => part === "vectores")) return "Las respuestas siguen siendo correctas. Pulsa «Reconstruir» en «Copia de vectores».";
    return "No publiques ni borres nada hasta revisarlo. Conserva el último respaldo comprobado y copia aparte el almacenamiento con RAG detenido.";
  }

  async function refresh() {
    clearTimeout(timer);
    const r = await uxFetch("/api/upkeep");
    if (r.outcome.kind !== "ok") { status.textContent = r.outcome.message; if (running) timer = setTimeout(refresh, 5000); return null; }
    paint(r.value);
    if (running) timer = setTimeout(refresh, 1500);
    else if (r.value.publishing?.state === "Running") timer = setTimeout(refresh, 10000);
    return r.value;
  }
  const first = await refresh();
  if (first && !first.space && !running) await begin("medir");
})();
