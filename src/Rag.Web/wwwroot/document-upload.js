"use strict";
// Cargas de archivos y carpetas que continúan después de recargar la página, perder la red o reiniciar el programa.
// El servidor guarda qué bytes llegaron de cada archivo; aquí solo se eligen los archivos y se envía lo que falta.

/** Tamaño legible con una cifra decimal. */
function uploadSize(bytes) {
  const units = ["bytes", "KiB", "MiB", "GiB"];
  let unit = 0;
  while (bytes >= 1024 && unit < units.length - 1) { bytes /= 1024; unit++; }
  return bytes.toLocaleString("es-MX", { maximumFractionDigits: unit ? 1 : 0 }) + " " + units[unit];
}
const uploadCount = (n, one, many) => `${n.toLocaleString("es-MX")} ${n === 1 ? one : many}`;
const uploadExtension = (path) => { const name = path.slice(path.lastIndexOf("/") + 1), dot = name.lastIndexOf("."); return dot < 0 ? "" : name.slice(dot).toLowerCase(); };

/** ¿Está dentro de una carpeta que nunca se publica (repositorios, resultados de compilación)? */
function uploadExcluded(path, folders) {
  const names = new Set(folders.map((f) => f.toLowerCase()));
  return path.split("/").slice(0, -1).some((part) => names.has(part.toLowerCase()));
}

/** Separa lo que se puede cargar de lo que no, con su motivo. El servidor vuelve a comprobarlo todo. */
function uploadSelection(items, limits) {
  const accepted = [], refused = [];
  let otherFormats = 0, excluded = 0;
  for (const item of items) {
    const extension = uploadExtension(item.path), limit = limits.fileBytes[extension];
    if (uploadExcluded(item.path, limits.excludedFolders)) excluded++;
    else if (limit === undefined || item.path.slice(item.path.lastIndexOf("/") + 1).startsWith("~$")) otherFormats++;
    else if (item.file.size === 0) refused.push({ path: item.path, reason: "El archivo está vacío." });
    else if (item.file.size > limit) refused.push({ path: item.path, reason: `Pesa ${uploadSize(item.file.size)} y el máximo de ${extension} es ${uploadSize(limit)}.` });
    else accepted.push(item);
  }
  return { accepted, refused, otherFormats, excluded, bytes: accepted.reduce((sum, item) => sum + item.file.size, 0) };
}

/** Agrupa las extensiones que comparten el mismo máximo: «.txt y .md 192 MiB; .csv y .pdf 256 MiB». */
function uploadLimitsText(limits) {
  const groups = new Map();
  for (const extension of limits.extensions) {
    const bytes = limits.fileBytes[extension];
    groups.set(bytes, [...(groups.get(bytes) ?? []), extension]);
  }
  return [...groups].sort((a, b) => a[0] - b[0])
    .map(([bytes, names]) => `${names.length > 1 ? names.slice(0, -1).join(", ") + " y " + names.at(-1) : names[0]} ${uploadSize(bytes)}`).join("; ");
}

/**
 * Envía lo que falta de un archivo. El servidor responde siempre con el siguiente byte que espera, así que una respuesta
 * perdida o un fragmento repetido no dañan nada. Los fallos pasajeros se reintentan con esperas crecientes.
 */
async function sendUploadFile({ file, item, pieceBytes, put, wait, stopped, progress }) {
  let failures = 0;
  while (item.state === "Waiting") {
    if (stopped()) return { item, stopped: true };
    const offset = item.received, end = Math.min(offset + pieceBytes, item.bytes);
    let body = null;
    try { body = await file.slice(offset, end).arrayBuffer(); } catch { /* cambió, se movió o se borró */ }
    if (body?.byteLength !== end - offset) return { item, unreadable: true };
    const r = await put(item.number, offset, body);
    if (r.outcome.kind === "ok") {
      const advanced = r.value.state !== "Waiting" || r.value.received > offset;
      item = r.value;
      progress(item);
      if (advanced) { failures = 0; continue; }
    } else if (r.outcome.kind === "aborted") return { item, stopped: true };
    else if ([400, 401, 403, 404].includes(r.status)) return { item, error: r.outcome.message, fatal: true };
    if (++failures > 6) return { item, error: r.outcome.message || "El servidor no avanza con este archivo.", fatal: true };
    await wait(Math.min(30000, 500 * 2 ** failures));
  }
  return { item };
}

/** Resumen de una carga terminada, a partir de lo que cambió en ella. */
function uploadResultText(before, after, refused) {
  const n = (state) => Math.max(0, (after[state] ?? 0) - (before[state] ?? 0));
  const parts = [];
  if (n("Stored")) parts.push(`${n("Stored") === 1 ? "Subido" : "Subidos"} ${uploadCount(n("Stored"), "archivo", "archivos")}.`);
  if (n("Duplicate")) parts.push(`${uploadCount(n("Duplicate"), "archivo ya estaba", "archivos ya estaban")} en la carpeta y no se ${n("Duplicate") === 1 ? "duplicó" : "duplicaron"}.`);
  if (n("Kept")) parts.push(`${uploadCount(n("Kept"), "archivo conserva", "archivos conservan")} la versión de la carpeta.`);
  if (refused) parts.push(`${uploadCount(refused, "archivo no se cargó", "archivos no se cargaron")}; abajo está el motivo.`);
  if (after.Conflict) parts.push(`${uploadCount(after.Conflict, "archivo ya tiene", "archivos ya tienen")} otra versión en la carpeta: decide qué hacer.`);
  return parts.join(" ") || "No había archivos nuevos que guardar.";
}

if (typeof module !== "undefined") module.exports = { uploadSelection, uploadLimitsText, sendUploadFile, uploadResultText, uploadSize };
else (function () {
  const Workers = 4;
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

  // ---- carpetas: selector del navegador, arrastrar y soltar, y el permiso guardado para continuar sin volver a elegir.
  async function* walkHandle(handle, prefix, excluded) {
    if (handle.kind === "file") {
      try { yield { file: await handle.getFile(), path: prefix + handle.name }; } catch { /* se borró mientras se leía */ }
      return;
    }
    if (excluded.has(handle.name.toLowerCase())) return;
    for await (const child of handle.values()) yield* walkHandle(child, prefix + handle.name + "/", excluded);
  }
  async function* walkEntry(entry, prefix, excluded) {
    if (entry.isFile) {
      const file = await new Promise((resolve) => entry.file(resolve, () => resolve(null)));
      if (file) yield { file, path: prefix + entry.name };
      return;
    }
    if (excluded.has(entry.name.toLowerCase())) return;
    const reader = entry.createReader();
    for (;;) {
      const children = await new Promise((resolve) => reader.readEntries(resolve, () => resolve([])));
      if (!children.length) return;
      for (const child of children) yield* walkEntry(child, prefix + entry.name + "/", excluded);
    }
  }
  function handleStore(mode, action) {
    return new Promise((resolve) => {
      const open = indexedDB.open("rag-uploads", 1);
      open.onupgradeneeded = () => open.result.createObjectStore("handles");
      open.onerror = () => resolve(null);
      open.onsuccess = () => {
        try {
          const transaction = open.result.transaction("handles", mode), request = action(transaction.objectStore("handles"));
          transaction.oncomplete = () => { open.result.close(); resolve(request.result ?? null); };
          transaction.onerror = transaction.onabort = () => { open.result.close(); resolve(null); };
        } catch { open.result.close(); resolve(null); }
      };
    });
  }
  const savedHandles = (id) => handleStore("readonly", (store) => store.get(id));
  const forgetHandles = (id) => handleStore("readwrite", (store) => store.delete(id));
  async function saveHandles(id, handles) {
    const known = await savedHandles(id) ?? [];
    for (const handle of handles) {
      let same = false;
      for (const other of known) same ||= await other.isSameEntry(handle).catch(() => false);
      if (!same) known.push(handle);
    }
    await handleStore("readwrite", (store) => store.put(known, id));
  }

  /** Sección «Añadir documentos». Vive fuera del repintado de la pantalla para no perder una carga en curso. */
  window.documentUploads = function ({ el, stored }) {
    const status = el("p", { class: "compact", role: "status", "aria-live": "polite", id: "doc-upload-status" });
    const files = el("input", { type: "file", id: "doc-files", multiple: true });
    const folder = el("input", { type: "file", id: "doc-folder", multiple: true, webkitdirectory: true, hidden: true });
    const pickFolder = el("button", { type: "button", class: "secondary", text: "Elegir una carpeta" });
    const upload = el("button", { type: "button", text: "Subir archivos", disabled: true });
    const room = el("p", { class: "compact muted" });
    const excel = el("p", { class: "compact muted", hidden: true, text: "Excel (.xlsx): cabeceras en fila 1; texto, números y fechas. Sin fórmulas, macros, vínculos externos, hojas ocultas ni celdas combinadas. No calcula totales; las celdas sin valor no son cero." });
    let remaining = 0;
    const chosenBox = el("div"), sendBox = el("div"), pendingBox = el("div"), resultBox = el("div");
    const drop = el("div", { class: "doc-drop" },
      el("p", {}, el("strong", { text: "Arrastra aquí archivos o carpetas completas" }), " o elígelos:"),
      el("div", { class: "doc-pick" }, el("label", { for: "doc-files", class: "compact", text: "Archivos: " }), files, pickFolder, folder), room, chosenBox, upload, excel);
    const section = el("section", { class: "doc-section", "aria-labelledby": "doc-upload-title" },
      el("h2", { id: "doc-upload-title", text: "Añadir documentos" }), drop, status, sendBox, resultBox, pendingBox);
    let limits = null, chosen = null, handles = [], resumeId = null, busy = false, stop = null;
    let inMemory = null; // Carga cuyos archivos siguen elegidos en esta página: se reanuda sin volver a pedirlos.

    const json = (path, body, options) => uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), ...options });
    const say = (text) => { status.textContent = text; };
    const button = (text, action, kind = "secondary") => {
      const control = el("button", { type: "button", class: kind, text });
      control.addEventListener("click", action);
      return control;
    };
    function setBusy(value) {
      busy = value;
      files.disabled = pickFolder.disabled = value;
      upload.disabled = value || !chosen?.accepted.length;
      for (const control of pendingBox.querySelectorAll("button, input")) control.disabled = value;
    }
    const leaving = (event) => { event.preventDefault(); event.returnValue = ""; };

    // ---- elegir
    function reasons(title, rows, total = rows.length) {
      return el("details", { class: "doc-reasons" }, el("summary", { text: title }),
        el("ul", {}, ...rows.slice(0, 200).map((row) => el("li", { text: `${row.path}: ${row.reason}` })),
          ...(total > Math.min(200, rows.length) ? [el("li", { class: "muted", text: `y ${total - Math.min(200, rows.length)} más.` })] : [])));
    }
    function show(selection) {
      chosen = selection;
      chosenBox.replaceChildren();
      upload.disabled = busy || !selection?.accepted.length;
      if (!selection) return;
      const skipped = [];
      if (selection.otherFormats) skipped.push(`${uploadCount(selection.otherFormats, "archivo de otro formato", "archivos de otros formatos")}`);
      if (selection.excluded) skipped.push(`${uploadCount(selection.excluded, "archivo", "archivos")} de carpetas de programas`);
      say(selection.accepted.length
        ? `${uploadCount(selection.accepted.length, "archivo listo", "archivos listos")} para subir (${uploadSize(selection.bytes)}).` + (skipped.length ? ` Se omiten ${skipped.join(" y ")}.` : "")
          + (selection.accepted.length > remaining ? ` Quedan ${remaining} lugares: los documentos nuevos que no quepan esperarán sin guardarse.` : "")
        : `No hay archivos que se puedan cargar.${skipped.length ? ` Se omiten ${skipped.join(" y ")}.` : ""}`);
      if (selection.refused.length) chosenBox.append(reasons(uploadCount(selection.refused.length, "archivo no se puede cargar", "archivos no se pueden cargar"), selection.refused));
    }
    async function choose(source, newHandles = []) {
      if (!limits) return;
      resultBox.replaceChildren();
      setBusy(true);
      say("Leyendo los archivos elegidos…");
      const items = [];
      let shown = performance.now();
      try {
        for await (const item of source) {
          items.push(item);
          if (performance.now() - shown > 500) { shown = performance.now(); say(`Leyendo los archivos elegidos: ${items.length.toLocaleString("es-MX")}…`); }
        }
      } catch (error) { setBusy(false); say(`No se pudo leer la selección: ${error.message}`); return; }
      handles = newHandles;
      const resume = resumeId;
      setBusy(false);
      show(uploadSelection(items, limits));
      if (resume && chosen.accepted.length) await start();
    }
    const listed = (list) => [...list].map((file) => ({ file, path: file.webkitRelativePath || file.name }));
    for (const input of [files, folder]) input.addEventListener("cancel", () => { resumeId = null; });
    files.addEventListener("change", () => { if (files.files.length) choose(listed(files.files)); });
    folder.addEventListener("change", () => { if (folder.files.length) choose(listed(folder.files)); });
    const excludedNames = () => new Set(limits.excludedFolders.map((name) => name.toLowerCase()));
    async function* walkAll(list, walk) { for (const item of list) yield* walk(item, "", excludedNames()); }
    async function openFolder() {
      // Con el selector moderno el navegador recuerda la carpeta y la carga continúa tras recargar sin volver a elegirla.
      if (!window.showDirectoryPicker) { folder.click(); return; }
      let handle;
      try { handle = await window.showDirectoryPicker({ id: "rag-documentos", mode: "read" }); }
      catch (error) { if (error.name === "AbortError") resumeId = null; else folder.click(); return; }
      await choose(walkAll([handle], walkHandle), [handle]);
    }
    pickFolder.addEventListener("click", () => { if (limits) openFolder(); });
    drop.addEventListener("dragover", (event) => { event.preventDefault(); if (!busy) drop.classList.add("dragging"); });
    drop.addEventListener("dragleave", () => drop.classList.remove("dragging"));
    drop.addEventListener("drop", async (event) => {
      event.preventDefault();
      drop.classList.remove("dragging");
      if (busy) { say("Espera a que termine la carga en curso o páusala antes de soltar más archivos."); return; }
      // La lista de elementos solo existe durante el evento: se toma completa antes de esperar nada.
      const items = [...event.dataTransfer.items].filter((item) => item.kind === "file");
      const entries = items.map((item) => item.webkitGetAsEntry?.()).filter(Boolean), dropped = listed(event.dataTransfer.files);
      // El permiso para recordar la carpeta se guarda si el navegador lo concede; la lectura no lo espera.
      const kept = window.isSecureContext && items.every((item) => item.getAsFileSystemHandle)
        ? Promise.all(items.map((item) => item.getAsFileSystemHandle())).then((list) => list.filter(Boolean), () => []) : [];
      await choose(entries.length ? walkAll(entries, walkEntry) : dropped, kept);
    });

    // ---- enviar
    async function sessions() {
      const r = await uxFetch("/api/documents/uploads");
      return r.outcome.kind === "ok" ? r.value.uploads : [];
    }
    async function start() {
      if (busy || !chosen?.accepted.length) return;
      setBusy(true);
      resultBox.replaceChildren();
      const selection = chosen, picked = handles, control = new AbortController();
      let paused = false;
      stop = () => { paused = true; control.abort(); };
      window.addEventListener("beforeunload", leaving);
      const label = el("p", { class: "compact" }), bar = el("progress", { id: "doc-upload-progress", max: "1", value: "0", "aria-label": "Avance de la carga" });
      const pause = button("Pausar", () => stop());
      sendBox.replaceChildren(el("div", { class: "doc-sending" }, bar, label, el("div", { class: "settings-actions" }, pause)));
      let ticker = null;
      const finish = (message) => {
        clearInterval(ticker);
        window.removeEventListener("beforeunload", leaving);
        stop = null;
        sendBox.replaceChildren();
        setBusy(false);
        if (message) say(message);
      };
      say("Preparando la carga…");
      // Una carga sin terminar de la misma persona se continúa: los archivos que ya llegaron no se envían otra vez.
      const open = (await sessions()).filter((session) => session.mine);
      let session = open.find((item) => item.id === resumeId) ?? open[0];
      resumeId = null;
      if (!session) {
        const created = await json("/api/documents/uploads", {});
        if (created.outcome.kind !== "ok") { finish(created.outcome.message); return; }
        session = created.value;
      }
      inMemory = session.id;
      if (picked instanceof Promise) picked.then((list) => { if (list.length) saveHandles(session.id, list); });
      else if (picked.length) await saveHandles(session.id, picked);
      const before = session.states, queue = new Map(), refused = [...selection.refused], unreadable = [];
      const root = `/api/documents/uploads/${session.id}`;
      for (let from = 0; from < selection.accepted.length && !paused; from += limits.declareFiles) {
        const part = selection.accepted.slice(from, from + limits.declareFiles);
        label.textContent = `Preparando ${Math.min(from + part.length, selection.accepted.length).toLocaleString("es-MX")} de ${selection.accepted.length.toLocaleString("es-MX")} archivos…`;
        const declared = await json(root + "/files", { files: part.map((item) => ({ path: item.path, bytes: item.file.size, lastModified: new Date(item.file.lastModified).toISOString() })) });
        if (declared.outcome.kind !== "ok") { finish(declared.outcome.message); await showPending(); return; }
        declared.value.files.forEach((item, i) => {
          if (item.state === "Waiting") queue.set(item.number, { item, file: part[i].file });
          else if (item.state === "Rejected") refused.push(item);
        });
      }
      const work = [...queue.values()], total = work.reduce((sum, x) => sum + x.item.bytes, 0), already = work.reduce((sum, x) => sum + x.item.received, 0);
      const began = performance.now(), current = new Set();
      let next = 0, done = 0, problem = null;
      const paint = () => {
        const received = work.reduce((sum, x) => sum + x.item.received, 0), seconds = (performance.now() - began) / 1000, speed = (received - already) / seconds;
        bar.max = Math.max(1, total); bar.value = received;
        const left = speed > 0 ? (total - received) / speed : 0;
        label.textContent = `${done.toLocaleString("es-MX")} de ${uploadCount(work.length, "archivo", "archivos")} · ${uploadSize(received)} de ${uploadSize(total)}`
          + (seconds > 3 && speed > 0 ? ` · ${uploadSize(speed)}/s · ${left < 90 ? "queda alrededor de un minuto" : `quedan unos ${Math.round(left / 60)} min`}` : "")
          + (current.size ? ` · ${[...current].slice(0, 2).map((path) => path.split("/").pop()).join(", ")}` : "");
      };
      if (already > 0) say(`Continúa una carga anterior: ${uploadSize(already)} ya estaban en el servidor.`);
      else if (work.length) say(`Subiendo ${uploadCount(work.length, "archivo", "archivos")}. Puedes seguir usando esta pantalla.`);
      paint();
      ticker = setInterval(paint, 500);
      const digest = window.isSecureContext && crypto.subtle
        ? async (body) => Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256", body)), (b) => b.toString(16).padStart(2, "0")).join("") : null;
      const put = async (number, offset, body) => uxFetch(`${root}/files/${number}?offset=${offset}`, { method: "PUT", body, signal: control.signal,
        headers: { "Content-Type": "application/octet-stream", ...(digest ? { "X-Chunk-Sha256": await digest(body) } : {}) } });
      const wait = (ms) => { label.textContent = "El servidor no responde. Reintentando…"; return Promise.race([sleep(ms), new Promise((resolve) => control.signal.addEventListener("abort", resolve, { once: true }))]); };
      await Promise.all(Array.from({ length: Workers }, async () => {
        while (!paused && !problem && next < work.length) {
          const x = work[next++];
          current.add(x.item.path);
          const result = await sendUploadFile({ file: x.file, item: x.item, pieceBytes: limits.pieceBytes, put, wait, stopped: () => paused || problem !== null, progress: (item) => { x.item = item; } });
          x.item = result.item;
          current.delete(x.item.path);
          if (result.fatal) problem ??= result.error;
          else if (result.unreadable) unreadable.push({ path: x.item.path, reason: "Cambió o dejó de estar disponible mientras se enviaba. Vuelve a elegirlo." });
          else if (!result.stopped) { done++; if (x.item.state === "Rejected") refused.push(x.item); }
        }
      }));
      if (paused || problem) {
        finish(paused ? "Carga en pausa. Lo recibido se conserva." : `La carga se detuvo: ${problem} Lo recibido se conserva; pulsa Reanudar.`);
        await showPending();
        return;
      }
      pause.disabled = true;
      paint();
      clearInterval(ticker);
      const saved = await store(session.id, null, null, (text) => { label.textContent = text; });
      files.value = folder.value = "";
      show(null);
      handles = [];
      inMemory = null;
      finish();
      refused.push(...unreadable);
      if (saved.error) { say(saved.error); await showPending(); return; }
      const message = uploadResultText(before, saved.session.states, refused.length) + (saved.note ? " " + saved.note : "");
      say(message);
      if (refused.length) resultBox.append(reasons(uploadCount(refused.length, "archivo no se cargó", "archivos no se cargaron"), refused));
      await showPending();
      await stored();
    }
    upload.addEventListener("click", start);

    // ---- guardar en la carpeta
    async function store(id, conflicts, numbers, report) {
      let last = null;
      for (;;) {
        const r = await json(`/api/documents/uploads/${id}/commit`, { conflicts, files: numbers });
        if (r.status === 409 && r.value.code === "busy") {
          report("Los archivos llegaron y se guardarán en cuanto se pueda. " + r.value.error);
          await sleep(3000);
          continue;
        }
        if (r.outcome.kind !== "ok") return { error: `${r.outcome.message} Los archivos recibidos se conservan: pulsa «Guardar lo recibido» para repetirlo.` };
        const states = r.value.states, left = (states.Ready ?? 0) + (conflicts ? states.Conflict ?? 0 : 0);
        if (r.value.state !== "Open") await forgetHandles(id);
        if (left === 0 || left === last) {
          let note = "";
          if (states.Ready) {
            const page = await uxFetch(`/api/documents/uploads/${id}?states=Ready&limit=1`);
            note = `${uploadCount(states.Ready, "archivo no se guardó", "archivos no se guardaron")}: ${page.value.files?.[0]?.reason ?? "vuelve a intentarlo."}`;
          }
          return { session: r.value, note };
        }
        last = left;
        report(`Guardando en la carpeta: ${uploadCount(left, "archivo pendiente", "archivos pendientes")}…`);
      }
    }

    // ---- cargas sin terminar
    async function resume(session) {
      if (busy) return;
      resumeId = session.id;
      if (inMemory === session.id && chosen?.accepted.length) { await start(); return; }
      const known = await savedHandles(session.id);
      if (known?.length) {
        let allowed = true;
        for (const handle of known) allowed &&= await (handle.requestPermission?.({ mode: "read" }) ?? "granted") === "granted";
        if (allowed) { await choose(walkAll(known, walkHandle)); return; }
      }
      const missing = await uxFetch(`/api/documents/uploads/${session.id}?states=Waiting&limit=1`);
      const inFolder = missing.value.files?.[0]?.path.includes("/");
      say(inFolder ? "Elige otra vez la misma carpeta: continuará donde se quedó." : "Elige otra vez los mismos archivos: continuarán donde se quedaron.");
      if (inFolder) await openFolder(); else files.click();
    }
    async function settle(session, conflicts, numbers) {
      if (busy) return;
      setBusy(true);
      say("Guardando en la carpeta…");
      const saved = await store(session.id, conflicts, numbers, say);
      setBusy(false);
      const message = saved.error ?? uploadResultText(session.states, saved.session.states, 0) + (saved.note ? " " + saved.note : "");
      say(message);
      await showPending();
      if (!saved.error) await stored();
    }
    function discard(session, label) {
      let sure = false;
      const control = button(label, async () => {
        if (busy) return;
        if (!sure) { sure = true; control.textContent = `Confirmar: borrar ${uploadSize(session.received)} recibidos`; return; }
        setBusy(true);
        const r = await json(`/api/documents/uploads/${session.id}/discard`, {});
        await forgetHandles(session.id);
        if (inMemory === session.id) { inMemory = null; files.value = folder.value = ""; show(null); }
        setBusy(false);
        say(r.outcome.kind === "ok" ? "Carga descartada. Lo que ya estaba en la carpeta no cambió." : r.outcome.message);
        await showPending();
      });
      return control;
    }
    async function conflictList(session) {
      const total = session.states.Conflict, page = await uxFetch(`/api/documents/uploads/${session.id}?states=Conflict&limit=500`);
      if (page.outcome.kind !== "ok") return el("p", { class: "product-notice warning", text: page.outcome.message });
      const rows = page.value.files, marks = rows.map((row) => el("input", { type: "checkbox", checked: true, "aria-label": `Aplicar a ${row.path}`, value: String(row.number) }));
      const decide = (label, choice) => button(label, () => {
        const selected = marks.filter((mark) => mark.checked).map((mark) => Number(mark.value));
        if (!selected.length) { say("Marca al menos un archivo."); return; }
        settle(session, choice, selected);
      });
      return el("div", { class: "doc-conflicts" },
        el("p", {}, el("strong", { text: uploadCount(total, "archivo ya tiene otra versión en la carpeta", "archivos ya tienen otra versión en la carpeta") }),
          ". Marca a cuáles aplicar la decisión. Si reemplazas, la versión anterior se guarda aparte." + (total > rows.length ? ` Se muestran ${rows.length}; al resolverlos aparecen los demás.` : "")),
        el("ul", { class: "doc-checks" }, ...rows.map((row, i) => el("li", {}, el("label", {}, marks[i], ` ${row.path} (${uploadSize(row.bytes)})`, row.target && row.target !== row.path ? el("span", { class: "muted", text: ` · en la carpeta: ${row.target}` }) : null)))),
        el("div", { class: "settings-actions" }, decide("Reemplazar", "replace"), decide("Conservar la de la carpeta", "keep"), decide("Guardar ambas", "both")));
    }
    async function showPending() {
      const boxes = [];
      for (const session of await sessions()) {
        const waiting = session.states.Waiting ?? 0, ready = session.states.Ready ?? 0, conflict = session.states.Conflict ?? 0;
        if (!waiting && !ready && !conflict) continue;
        const date = new Date(session.updatedUtc).toLocaleString("es-MX", { dateStyle: "medium", timeStyle: "short" });
        const box = el("div", { class: "doc-pending panel" });
        if (!session.mine) {
          box.append(el("p", { text: `Carga sin terminar de ${session.owner} (${date}): ${uploadCount(waiting + ready + conflict, "archivo", "archivos")}, ${uploadSize(session.received)} recibidos.` }),
            el("div", { class: "settings-actions" }, discard(session, "Descartar")));
          boxes.push(box);
          continue;
        }
        if (conflict) box.append(await conflictList(session));
        if (waiting) {
          const sample = await uxFetch(`/api/documents/uploads/${session.id}?states=Waiting&limit=3`), names = (sample.value.files ?? []).map((file) => file.path);
          box.append(el("p", {}, el("strong", { text: "Carga sin terminar" }), ` (${date}): ${waiting === 1 ? "falta 1 archivo" : `faltan ${waiting.toLocaleString("es-MX")} archivos`}, entre ellos ${names.join(", ")}. Se recibieron ${uploadSize(session.received)} de ${uploadSize(session.bytes)}.`),
            el("div", { class: "settings-actions" }, button("Reanudar", () => resume(session), ""), ready ? button("Guardar lo recibido", () => settle(session, null, null)) : null, discard(session, "Descartar lo que falta")));
        } else if (ready) box.append(el("p", { text: `${uploadCount(ready, "archivo recibido falta", "archivos recibidos faltan")} por guardar en la carpeta (${date}).` }),
          el("div", { class: "settings-actions" }, button("Guardar lo recibido", () => settle(session, null, null), ""), discard(session, "Descartar")));
        boxes.push(box);
      }
      pendingBox.replaceChildren(...boxes);
      setBusy(busy);
    }

    return {
      section, drop, pending: showPending,
      update(value, left) {
        limits = value;
        remaining = left;
        excel.hidden = !limits.extensions.includes(".xlsx");
        files.accept = limits.extensions.join(",");
        room.textContent = `Máximo por archivo: ${uploadLimitsText(limits)}. Hasta ${limits.maxDocuments} documentos; ` +
          (remaining > 0 ? `quedan ${remaining} lugares.` : "la biblioteca está llena: solo se pueden reemplazar documentos.") +
          " Puedes elegir todo junto: se envía por partes y, si se interrumpe, continúa donde iba.";
      }
    };
  };
})();
