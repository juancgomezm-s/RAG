"use strict";
// F5 UX-H2: recursos de la biblioteca con filtros, orden, páginas, selección, lotes y vista original/extracción.
// La UI no decide permisos ni el contenido de «todo lo filtrado»: el servidor lo recalcula y exige la huella revisada.
function resEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }

/** UX-010: parámetros de consulta; omite filtros vacíos para que la huella sea la del conjunto que se ve. */
function resourceQuery(filters, sort, page, pageSize) {
  const q = new URLSearchParams();
  if (filters.text?.trim()) q.set("text", filters.text.trim());
  if (filters.extension) q.set("extension", filters.extension);
  if (filters.tagSet?.trim()) q.set("tagSet", filters.tagSet.trim());
  if (filters.tagSet?.trim() && filters.tag?.trim()) q.set("tag", filters.tag.trim());
  if (filters.untagged) q.set("untagged", "true");
  q.set("sort", sort); q.set("page", String(page)); q.set("pageSize", String(pageSize));
  return q.toString();
}
function filterBody(filters) {
  const f = {};
  if (filters.text?.trim()) f.text = filters.text.trim();
  if (filters.extension) f.extension = filters.extension;
  if (filters.tagSet?.trim()) f.tagSet = filters.tagSet.trim();
  if (filters.tagSet?.trim() && filters.tag?.trim()) f.tag = filters.tag.trim();
  if (filters.untagged) f.untagged = true;
  return f;
}

/** UX-011: selección individual, de página o de todo lo filtrado (con exclusiones). */
function emptySelection() { return { mode: "ids", ids: new Set() }; }
function toggleResource(sel, id, checked) {
  if (sel.mode === "filter") { if (checked) sel.exclude.delete(id); else sel.exclude.add(id); }
  else if (checked) sel.ids.add(id); else sel.ids.delete(id);
  return sel;
}
function selectPage(sel, ids) { if (sel.mode !== "ids") sel = emptySelection(); for (const id of ids) sel.ids.add(id); return sel; }
function selectAllFiltered(page, filters) { return { mode: "filter", filter: filterBody(filters), filterSha256: page.filterSha256, total: page.total, exclude: new Set() }; }
function isSelected(sel, id) { return sel.mode === "filter" ? !sel.exclude.has(id) : sel.ids.has(id); }
function selectedCount(sel) { return sel.mode === "filter" ? sel.total - sel.exclude.size : sel.ids.size; }
function describeSelection(sel) {
  const n = selectedCount(sel);
  return sel.mode === "filter" ? `Todo lo filtrado: ${n} de ${sel.total}` + (sel.exclude.size ? ` (${sel.exclude.size} excluidos)` : "") : `${n} seleccionados`;
}
function batchBody(sel, action, tagSet, tag) {
  const body = { action, tagSet: tagSet.trim(), tag: tag.trim() };
  if (sel.mode === "filter") { body.filter = sel.filter; body.filterSha256 = sel.filterSha256; if (sel.exclude.size) body.exclude = [...sel.exclude]; }
  else body.resourceIds = [...sel.ids];
  return body;
}
/** FUN-004: resumen de resultados parciales y selección para reintentar solo los fallidos. */
function summarizeBatch(result) {
  return `${result.applied} aplicados · ${result.unchanged} sin cambio · ${result.failed} fallidos de ${result.requested}`;
}
/** Ocultar o restaurar solo con selección explícita (individual o de página), nunca «todo lo filtrado». */
function accessBatchBody(sel, action) { return sel.mode === "ids" ? { action, resourceIds: [...sel.ids] } : null; }
/** UX-012: comprobación previa de la miniatura; el servidor vuelve a validar firma y tamaño. */
function thumbnailFileProblem(file) {
  if (!file) return "Elige una imagen PNG o JPEG.";
  if (file.type !== "image/png" && file.type !== "image/jpeg") return "La miniatura debe ser PNG o JPEG.";
  if (file.size > 256 * 1024) return "La miniatura debe ocupar como máximo 256 KiB.";
  return null;
}
function retryFailedSelection(result) { return { mode: "ids", ids: new Set(result.items.filter(i => i.outcome === "Failed").map(i => i.resourceId)) }; }
function fidelityLabel(f) {
  return ({ ByteIdentical: "idéntico al original", DecodedNonUtf8: "mismos bytes, otra codificación", DerivedFromStructure: "derivado de la estructura",
    ExtractedFromBinary: "extraído de binario", ChangedSinceExtraction: "cambió desde la extracción", Unknown: "sin evaluar" })[f] ?? f;
}

async function resRequest(path, body) {
  const response = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const value = await response.json().catch(() => ({}));
  return { status: response.status, value };
}

async function startResources(root) {
  const filters = { text: "", extension: "", tagSet: "", tag: "", untagged: false };
  let sort = "path", page = 1, pageSize = 25, current = null, selection = emptySelection();
  const status = resEl("p", "Cargando…", "compact muted"); status.setAttribute("role", "status");
  const controls = resEl("div", null, "code-actions"), table = resEl("table", null, "resource-table"), pager = resEl("div", null, "code-actions");
  const selectionBar = resEl("div", null, "code-actions"), batchOut = resEl("div"), compareHost = resEl("div");
  const text = resEl("input"), ext = resEl("select"), tagSet = resEl("input"), tag = resEl("input"), untagged = resEl("input"), sortSel = resEl("select"), sizeSel = resEl("select");
  text.placeholder = "ruta contiene"; tagSet.placeholder = "conjunto"; tag.placeholder = "etiqueta"; untagged.type = "checkbox";
  text.setAttribute("aria-label", "Filtrar por ruta"); ext.setAttribute("aria-label", "Filtrar por extensión"); sortSel.setAttribute("aria-label", "Ordenar");
  tagSet.setAttribute("aria-label", "Conjunto de etiquetas para filtrar"); tag.setAttribute("aria-label", "Etiqueta para filtrar"); sizeSel.setAttribute("aria-label", "Recursos por página");
  for (const [v, l] of [["path", "ruta A-Z"], ["-path", "ruta Z-A"], ["bytes", "tamaño ↑"], ["-bytes", "tamaño ↓"], ["revision", "revisión de catálogo ↑"], ["-revision", "revisión de catálogo ↓"]]) { const o = resEl("option", l); o.value = v; sortSel.append(o); }
  for (const n of [10, 25, 50, 100]) { const o = resEl("option", n + " por página"); o.value = String(n); sizeSel.append(o); } sizeSel.value = "25";
  const untaggedLabel = resEl("label", " sin etiquetas"); untaggedLabel.prepend(untagged);
  const apply = resEl("button", "Filtrar", "secondary"), clear = resEl("button", "Limpiar", "secondary"); apply.type = clear.type = "button";
  controls.append(text, ext, tagSet, tag, untaggedLabel, sortSel, sizeSel, apply, clear);

  const selectPageButton = resEl("button", "Seleccionar página", "secondary"), selectAllButton = resEl("button", "Seleccionar todo lo filtrado", "secondary"), clearSel = resEl("button", "Quitar selección", "secondary");
  const selInfo = resEl("span", "", "compact"), action = resEl("select"), batchSet = resEl("input"), batchTag = resEl("input"), runBatch = resEl("button", "Aplicar al lote");
  for (const b of [selectPageButton, selectAllButton, clearSel, runBatch]) b.type = "button";
  for (const [v, l] of [["tag-add", "añadir etiqueta"], ["tag-remove", "retirar etiqueta"], ["hide", "ocultar (revocar lectura)"], ["restore", "restaurar lectura"]]) { const o = resEl("option", l); o.value = v; action.append(o); }
  batchSet.placeholder = "conjunto"; batchTag.placeholder = "etiqueta";
  action.setAttribute("aria-label", "Acción para el lote"); batchSet.setAttribute("aria-label", "Conjunto de etiquetas del lote"); batchTag.setAttribute("aria-label", "Etiqueta del lote");
  selectionBar.append(selectPageButton, selectAllButton, clearSel, selInfo, action, batchSet, batchTag, runBatch);
  root.append(status, controls, selectionBar, table, pager, batchOut, compareHost);

  function readFilters() { filters.text = text.value; filters.extension = ext.value; filters.tagSet = tagSet.value; filters.tag = tag.value; filters.untagged = untagged.checked; sort = sortSel.value; pageSize = Number(sizeSel.value); }
  function renderSelection() { selInfo.textContent = describeSelection(selection); runBatch.disabled = selectedCount(selection) === 0; }

  async function load() {
    const { status: code, value } = await resRequest("/api/library/resources?" + resourceQuery(filters, sort, page, pageSize));
    if (code !== 200) { status.textContent = value.error ?? "No se pudo listar (¿hay una biblioteca publicada?)."; table.replaceChildren(); return; }
    // Si el conjunto filtrado cambió, «todo lo filtrado» ya no describe lo que se ve: se descarta.
    if (selection.mode === "filter" && selection.filterSha256 !== value.filterSha256) { selection = emptySelection(); batchOut.replaceChildren(resEl("p", "El conjunto filtrado cambió; la selección se reinició.", "badge warning")); }
    current = value;
    const known = ext.value; ext.replaceChildren(); const any = resEl("option", "toda extensión"); any.value = ""; ext.append(any);
    for (const e of value.extensions) { const o = resEl("option", e); o.value = e; ext.append(o); } ext.value = known;
    const pages = Math.max(1, Math.ceil(value.total / value.pageSize));
    status.textContent = `${value.total} recursos · página ${value.page} de ${pages}`;
    const head = resEl("tr"); for (const h of ["", "Miniatura", "Ruta", "Tamaño", "Etiquetas", "Campos", "Rev.", ""]) head.append(resEl("th", h));
    table.replaceChildren(head);
    for (const r of value.items) {
      const tr = resEl("tr"), box = resEl("input"), cmp = resEl("button", "Original / extracción", "secondary"); box.type = "checkbox"; cmp.type = "button";
      box.checked = isSelected(selection, r.resourceId); box.setAttribute("aria-label", "Seleccionar " + r.path);
      box.addEventListener("change", () => { selection = toggleResource(selection, r.resourceId, box.checked); renderSelection(); });
      cmp.addEventListener("click", () => void showComparison(r, 0));
      const c0 = resEl("td"); c0.append(box); const c6 = resEl("td"); c6.append(cmp);
      tr.append(c0, thumbCell(r), resEl("td", r.path), resEl("td", new Intl.NumberFormat("es-MX").format(r.bytes) + " B"), resEl("td", r.tags.join(", ") || "—"),
        resEl("td", String(r.fields)), resEl("td", String(r.catalogRevision)), c6);
      table.append(tr);
    }
    if (!value.items.length) { const tr = resEl("tr"), td = resEl("td", "Ningún recurso coincide con el filtro.", "muted"); td.colSpan = 8; tr.append(td); table.append(tr); }
    pager.replaceChildren();
    const prev = resEl("button", "Anterior", "secondary"), next = resEl("button", "Siguiente", "secondary"); prev.type = next.type = "button";
    prev.disabled = value.page <= 1; next.disabled = value.page >= pages;
    prev.addEventListener("click", () => { page--; void load(); }); next.addEventListener("click", () => { page++; void load(); });
    pager.append(prev, resEl("span", ` ${value.page} / ${pages} `, "compact"), next);
    renderSelection();
  }

  function thumbCell(r) {
    const td = resEl("td"), manage = resEl("button", r.thumbnailSha256 ? "Cambiar" : "Elegir", "secondary"); manage.type = "button";
    manage.setAttribute("aria-label", "Miniatura de " + r.path);
    if (r.thumbnailSha256) {
      const img = resEl("img", null, "resource-thumb");
      img.src = `/api/library/resources/${encodeURIComponent(r.resourceId)}/thumbnail?v=${r.thumbnailSha256.slice(0, 12)}`;
      img.alt = "Miniatura de " + r.path + " (no es el documento)"; td.append(img);
    }
    manage.addEventListener("click", () => void showThumbnail(r)); td.append(manage); return td;
  }

  async function showThumbnail(row) {
    compareHost.replaceChildren(resEl("h2", "Miniatura: " + row.path));
    const base = `/api/library/resources/${encodeURIComponent(row.resourceId)}/thumbnail`;
    const { status: code, value } = await resRequest(base + "/info");
    if (code !== 200) { compareHost.append(resEl("p", value.error ?? "No se pudo leer la miniatura.", "badge bad")); return; }
    compareHost.append(resEl("p", value.notice, "compact muted"));
    const file = resEl("input"), upload = resEl("button", value.thumbnail ? "Sustituir" : "Elegir miniatura", "secondary"), remove = resEl("button", "Retirar miniatura", "secondary"), out = resEl("p", "", "compact");
    file.type = "file"; file.accept = "image/png,image/jpeg"; file.setAttribute("aria-label", "Imagen PNG o JPEG de hasta 256 KiB");
    upload.type = remove.type = "button"; remove.disabled = !value.thumbnail; out.setAttribute("role", "status");
    upload.addEventListener("click", async () => {
      const f = file.files?.[0], problem = thumbnailFileProblem(f);
      if (problem) { out.textContent = problem; return; }
      const response = await fetch(base + "?expectedRevision=" + value.revision, { method: "POST", headers: { "Content-Type": f.type }, body: f, cache: "no-store" }).catch(() => null);
      const body = response ? await response.json().catch(() => ({})) : {};
      out.textContent = response?.ok ? "Miniatura guardada. El documento no cambió." : (body.error ?? "No se guardó la miniatura" + (response ? " (" + response.status + ")." : " (sin conexión)."));
      if (response?.ok) { await load(); void showThumbnail(row); }
    });
    remove.addEventListener("click", async () => {
      const r = await resRequest(base + "/remove", { expectedRevision: value.revision });
      out.textContent = r.status === 200 ? "Miniatura retirada. El documento no cambió." : (r.value.error ?? "No se retiró la miniatura.");
      if (r.status === 200) { await load(); void showThumbnail(row); }
    });
    compareHost.append(file, upload, remove, out);
  }

  async function showComparison(row, offset) {
    compareHost.replaceChildren(resEl("h2", "Original frente a extracción: " + row.path));
    const { status: code, value } = await resRequest(`/api/library/resources/${encodeURIComponent(row.resourceId)}/compare?offset=${offset}&limit=10`);
    if (code !== 200) { compareHost.append(resEl("p", value.error ?? "No se pudo comparar.", "badge bad")); return; }
    compareHost.append(resEl("p", `Estrategia ${value.strategyId} · ${value.total} fragmentos · versión ${value.versionId.slice(0, 12)}. ${value.statement}`, "compact muted"));
    for (const s of value.segments) {
      const card = resEl("article", null, "panel resource-compare"), cols = resEl("div", null, "resource-compare-cols");
      const left = resEl("div"), right = resEl("div");
      left.append(resEl("h4", "Original"), s.original !== null && s.original !== undefined ? resEl("pre", s.original + (s.originalTruncated ? "\n…" : "")) : resEl("p", s.originalNote ?? "Sin rango textual.", "compact muted"));
      right.append(resEl("h4", "Extracción publicada"), resEl("pre", s.extracted + (s.extractedTruncated ? "\n…" : "")));
      cols.append(left, right);
      card.append(resEl("h3", `Fragmento ${s.number + 1} · ${s.locator || "sin localizador"} · ${fidelityLabel(s.fidelity)}`), cols);
      if (s.originalNote && s.original) card.append(resEl("p", s.originalNote, "compact muted"));
      compareHost.append(card);
    }
    const nav = resEl("div", null, "code-actions"), prev = resEl("button", "Fragmentos anteriores", "secondary"), next = resEl("button", "Fragmentos siguientes", "secondary");
    prev.type = next.type = "button"; prev.disabled = offset === 0; next.disabled = offset + value.segments.length >= value.total;
    prev.addEventListener("click", () => void showComparison(row, Math.max(0, offset - 10))); next.addEventListener("click", () => void showComparison(row, offset + 10));
    nav.append(prev, next); compareHost.append(nav);
    compareHost.scrollIntoView?.({ block: "start" });
  }

  apply.addEventListener("click", () => { readFilters(); page = 1; void load(); });
  clear.addEventListener("click", () => { text.value = tagSet.value = tag.value = ""; ext.value = ""; untagged.checked = false; readFilters(); page = 1; void load(); });
  sortSel.addEventListener("change", () => { readFilters(); page = 1; void load(); });
  sizeSel.addEventListener("change", () => { readFilters(); page = 1; void load(); });
  selectPageButton.addEventListener("click", () => { selection = selectPage(selection, (current?.items ?? []).map(r => r.resourceId)); void load(); });
  selectAllButton.addEventListener("click", () => { if (current) { selection = selectAllFiltered(current, filters); void load(); } });
  clearSel.addEventListener("click", () => { selection = emptySelection(); void load(); });
  runBatch.addEventListener("click", async () => {
    const access = action.value === "hide" || action.value === "restore";
    if (access && selection.mode !== "ids") { batchOut.replaceChildren(resEl("p", "Ocultar o restaurar requiere elegir recursos uno a uno o por página, no todo lo filtrado.", "badge bad")); return; }
    if (!access && (!batchSet.value.trim() || !batchTag.value.trim())) { batchOut.replaceChildren(resEl("p", "Indica conjunto y etiqueta.", "badge bad")); return; }
    runBatch.disabled = true;
    const { status: code, value } = access ? await resRequest("/api/library/resources/batch-access", accessBatchBody(selection, action.value))
      : await resRequest("/api/library/resources/batch", batchBody(selection, action.value, batchSet.value, batchTag.value));
    batchOut.replaceChildren();
    if (code !== 200) { batchOut.append(resEl("p", value.error ?? "El lote no se aplicó.", "badge bad")); runBatch.disabled = false; return; }
    batchOut.append(resEl("p", summarizeBatch(value), value.failed ? "badge warning" : "badge good"), resEl("p", value.statement, "compact muted"));
    const list = resEl("ul");
    for (const i of value.items.filter(i => i.outcome === "Failed")) list.append(resEl("li", `${i.path ?? i.resourceId}: ${i.error}`, "badge bad"));
    batchOut.append(list);
    if (value.failed) {
      const retry = resEl("button", "Seleccionar solo los fallidos", "secondary"); retry.type = "button";
      retry.addEventListener("click", () => { selection = retryFailedSelection(value); void load(); });
      batchOut.append(retry);
    }
    if (value.action === "hide" && value.applied) {
      const hidden = value.items.filter(i => i.outcome === "Applied").map(i => i.resourceId), undo = resEl("button", "Deshacer: restaurar los ocultados", "secondary"); undo.type = "button";
      undo.addEventListener("click", async () => {
        const r = await resRequest("/api/library/resources/batch-access", { action: "restore", resourceIds: hidden });
        batchOut.replaceChildren(resEl("p", r.status === 200 ? summarizeBatch(r.value) : (r.value.error ?? "No se restauró."), r.status === 200 && !r.value.failed ? "badge good" : "badge warning"));
        await load();
      });
      batchOut.append(undo);
    }
    // El lote cambia revisiones: la huella del filtro deja de valer y la selección aplicada se cierra sin borrar el resultado.
    if (!value.failed || selection.mode === "filter") selection = emptySelection();
    await load();
  });
  await load();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("resources-root")) void startResources(document.getElementById("resources-root"));
if (typeof module !== "undefined") module.exports = { accessBatchBody, thumbnailFileProblem, resourceQuery, filterBody, emptySelection, toggleResource, selectPage, selectAllFiltered, isSelected, selectedCount, describeSelection, batchBody, summarizeBatch, retryFailedSelection, fidelityLabel };
