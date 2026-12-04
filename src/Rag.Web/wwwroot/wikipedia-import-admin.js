"use strict";

// Part of Documentos, never a separate menu or a reader capability.
window.renderWikipediaImport = function ({ el, root, status, blocked, parentBusy, setBusy, refresh }) {
  const box = el("section", { class: "doc-section panel", "aria-labelledby": "wiki-import-title" },
    el("h2", { id: "wiki-import-title", text: "Paquete offline de Wikipedia" }),
    el("p", { text: "Elige una carpeta que contenga package.json y únicamente sus capturas y PNG referenciados. Revisa el plan antes de publicar." }));
  const input = el("input", { type: "file", id: "wiki-package", multiple: true, "aria-label": "Carpeta del paquete offline" });
  input.setAttribute("webkitdirectory", "");
  const preview = el("button", { type: "button", text: "Revisar paquete" });
  const saved = el("select", { id: "wiki-preparations", "aria-label": "Preparaciones guardadas" });
  const details = el("div", { id: "wiki-plan", "aria-live": "polite" });
  box.append(input, el("p", { class: "compact muted", text: "Hasta 64 archivos y 24 MiB; hasta ocho secciones en este flujo. No se aceptan ZIP ni rutas del servidor." }), preview,
    el("label", { for: "wiki-preparations", text: "Preparaciones guardadas" }), saved, details);
  root.append(box);
  let busy = false;
  const post = (path, body) => uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const active = () => box.isConnected;
  const controls = value => { busy = value; input.disabled = value || blocked; preview.disabled = value || blocked; saved.disabled = value || blocked; };
  controls(blocked);
  async function show(plan) {
    if (!active()) return;
    details.replaceChildren();
    for (const article of plan.articles) details.append(el("p", { text: `${article.title} · revisión ${article.revision}` }));
    const list = el("ul");
    for (const section of plan.sections) list.append(el("li", { text: `${section.title} — ${section.section}: ` +
      (section.figure ? `${section.figure.variant === "thumbnail" ? "Miniatura" : "Original"} ${section.figure.width}×${section.figure.height} · ${section.figure.license}` : "sin figura") }));
    details.append(list);
    for (const warning of plan.warnings) details.append(el("p", { class: "compact muted", text: warning }));
    for (const warning of plan.blockers) details.append(el("p", { class: "product-notice warning", text: warning }));
    if (plan.blockers.some(x => x.includes("SQLite"))) details.append(el("p", {}, el("a", { href: "/admin.html#library-index-migration", text: "Revisar almacenamiento y migración opcional" })));
    if (plan.hasJob) details.append(el("p", { text: "Este paquete tiene una publicación guardada. Usa Reanudar o Cancelar publicación en esta misma pantalla." }));
    const visible = el("input", { type: "checkbox", id: "wiki-visible", checked: plan.originalVisible ?? true, disabled: plan.originalVisible !== null });
    const confirm = el("button", { type: "button", text: "Confirmar y publicar paquete", disabled: !plan.canConfirm || blocked });
    const discard = el("button", { type: "button", class: "secondary", text: "Retirar preparación", disabled: blocked });
    details.append(el("label", { class: "settings-check", for: "wiki-visible" }, visible, "Los documentos nuevos quedan visibles al publicar"), el("div", { class: "settings-actions" }, confirm, discard));
    confirm.addEventListener("click", async () => {
      if (busy || parentBusy() || !plan.canConfirm) return;
      controls(true); setBusy(true); confirm.disabled = discard.disabled = true;
      const response = await post("/api/documents/wikipedia/confirm", { id: plan.id, visible: visible.checked });
      setBusy(false); controls(false);
      if (response.outcome.kind === "ok") await refresh(response.value.message);
      else if (active()) { status.textContent = response.outcome.message; const latest = await uxFetch("/api/documents/wikipedia/" + plan.id); if (latest.outcome.kind === "ok") await show(latest.value); }
    });
    discard.addEventListener("click", async () => {
      if (busy || parentBusy()) return;
      controls(true); setBusy(true); discard.disabled = confirm.disabled = true;
      const response = await post("/api/documents/wikipedia/discard", { id: plan.id });
      setBusy(false); controls(false);
      if (response.outcome.kind === "ok") await refresh(response.value.message); else if (active()) { status.textContent = response.outcome.message; discard.disabled = false; }
    });
  }
  async function load(id) { const r = await uxFetch("/api/documents/wikipedia/" + id); if (!active()) return; if (r.outcome.kind === "ok") await show(r.value); else status.textContent = r.outcome.message; }
  saved.addEventListener("change", () => { if (saved.value) void load(saved.value); else details.replaceChildren(); });
  preview.addEventListener("click", async () => {
    if (busy || parentBusy()) return;
    const files = [...input.files];
    if (!files.length || files.length > 64 || files.reduce((n, f) => n + f.size, 0) > 24 * 1024 * 1024) { status.textContent = "Elige un paquete de hasta 64 archivos y 24 MiB."; return; }
    controls(true); setBusy(true); status.textContent = "Validando paquete offline.";
    const form = new FormData();
    for (const file of files) form.append("files", file, file.webkitRelativePath ? file.webkitRelativePath.split("/").slice(1).join("/") : file.name);
    const response = await uxFetch("/api/documents/wikipedia/preview", { method: "POST", body: form });
    setBusy(false); controls(false);
    if (!active()) return;
    if (response.outcome.kind !== "ok") { status.textContent = response.outcome.message; return; }
    status.textContent = "Paquete verificado. Revisa artículos, revisiones y secciones antes de confirmar.";
    const option = el("option", { value: response.value.id, text: response.value.articles.map(a => a.title).join(", ") }); saved.append(option); saved.value = response.value.id;
    await show(response.value);
  });
  void (async () => { const r = await uxFetch("/api/documents/wikipedia"); if (!active() || r.outcome.kind !== "ok") return;
    saved.append(el("option", { value: "", text: "Elegir preparación" }));
    for (const plan of r.value.items) saved.append(el("option", { value: plan.id, text: plan.title }));
  })();
};
