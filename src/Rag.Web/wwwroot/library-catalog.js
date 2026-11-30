"use strict";
// F3-H3: catálogo de un recurso documental (campos con procedencia, etiquetas, anotaciones e historial).
// La UI no decide permisos ni autoridad: el servidor valida rol, revisión esperada y autoridad de cada campo.
function libraryCatalogEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }

function libraryCatalogSummary(view) {
  const e = view.entry;
  return `Revisión ${e.revision} · ${e.fields.length} campos · ${e.tags.length} etiquetas · ${e.annotations.length} anotaciones` +
    (view.issues.length ? ` · ${view.issues.length} avisos` : "");
}

async function libraryCatalogRequest(path, body) {
  const response = await fetch(path, body === undefined ? { cache: "no-store" } : {
    method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body)
  });
  const value = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(value.error || "La operación del catálogo falló (" + response.status + ").");
  return value;
}

async function showLibraryCatalog(host, resourceId) {
  const panel = libraryCatalogEl("section", null, "library-catalog panel"), status = libraryCatalogEl("p", "Leyendo catálogo…", "compact muted");
  status.setAttribute("role", "status");
  host.querySelector(".library-catalog")?.remove();
  panel.append(libraryCatalogEl("h3", "Catálogo del recurso"), status);
  host.append(panel);
  const base = "/api/library/resources/" + encodeURIComponent(resourceId);
  let view = null;
  function render() {
    for (const n of [...panel.children].slice(2)) n.remove();
    status.textContent = libraryCatalogSummary(view);
    const fields = libraryCatalogEl("ul");
    for (const f of view.entry.fields) fields.append(libraryCatalogEl("li", `${f.name} (${f.kind === "Link" ? "enlace" : "texto"}): ${f.value} — ${f.authority}, ${f.author}, rev. ${f.revision}`));
    const tags = libraryCatalogEl("ul");
    for (const t of view.entry.tags) tags.append(libraryCatalogEl("li", `${t.tagSet}/${t.tag} — ${t.origin === "Manual" ? "manual" : "automática"}, ${t.author}`));
    const notes = libraryCatalogEl("ul");
    for (const a of view.entry.annotations) notes.append(libraryCatalogEl("li", `${a.text} — ${a.author}, posición ${a.startUtf16}+${a.lengthUtf16}`));
    const issues = libraryCatalogEl("ul");
    for (const i of view.issues) issues.append(libraryCatalogEl("li", `${i.code}: ${i.subject}`, "badge warning"));
    panel.append(libraryCatalogEl("h4", "Campos"), fields, libraryCatalogEl("h4", "Etiquetas"), tags, libraryCatalogEl("h4", "Anotaciones"), notes);
    if (view.issues.length) panel.append(libraryCatalogEl("h4", "Avisos"), issues);
    const form = libraryCatalogEl("div", null, "code-actions");
    const name = libraryCatalogEl("input"), value = libraryCatalogEl("input"), kind = libraryCatalogEl("select");
    name.placeholder = "campo"; value.placeholder = "valor (vacío retira)";
    for (const [v, l] of [["text", "texto"], ["link", "enlace"]]) { const o = libraryCatalogEl("option", l); o.value = v; kind.append(o); }
    const save = libraryCatalogEl("button", "Guardar campo", "secondary"); save.type = "button";
    save.addEventListener("click", () => change(base + "/fields", { expectedRevision: view.entry.revision, name: name.value.trim(), kind: kind.value, value: value.value.trim() || null }));
    const tagSet = libraryCatalogEl("input"), tag = libraryCatalogEl("input"); tagSet.placeholder = "conjunto"; tag.placeholder = "etiqueta";
    const addTag = libraryCatalogEl("button", "Añadir etiqueta", "secondary"); addTag.type = "button";
    addTag.addEventListener("click", () => change(base + "/tags", { expectedRevision: view.entry.revision, tagSet: tagSet.value.trim(), tag: tag.value.trim(), present: true }));
    form.append(name, kind, value, save, tagSet, tag, addTag);
    const history = libraryCatalogEl("details"); history.append(libraryCatalogEl("summary", `Historial (${view.entry.history.length})`));
    for (const h of view.entry.history.slice(-20).reverse()) history.append(libraryCatalogEl("p", `rev. ${h.revision} · ${h.kind} ${h.subject} · ${h.outcome} · ${h.author}`, "compact"));
    panel.append(form, history);
  }
  async function change(path, body) {
    try { view = await libraryCatalogRequest(path, body); render(); }
    catch (error) { status.textContent = error.message; try { view = await libraryCatalogRequest(base + "/catalog"); render(); status.textContent = error.message; } catch { } }
  }
  try { view = await libraryCatalogRequest(base + "/catalog"); render(); } catch (error) { status.textContent = error.message; }
}
if (typeof module !== "undefined") module.exports = { libraryCatalogSummary };
