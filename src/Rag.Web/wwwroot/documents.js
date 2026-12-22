"use strict";
// F7-H2: alta de documentos en un paso. Subir (o dejar archivos en la carpeta), revisar una sola vista previa y publicar.
// Los límites se muestran antes de subir; los documentos nuevos quedan visibles si quien publica lo elige.
(async function () {
  const root = document.getElementById("documents-root");
  if (!root) return;
  const el = window.ragEl;
  const product = await window.ragProduct;
  const status = el("p", { class: "compact muted", role: "status", "aria-live": "polite" });
  const mib = (bytes) => (bytes / 1048576).toLocaleString("es-MX", { maximumFractionDigits: 1 }) + " MiB";
  const kib = (bytes) => bytes < 1048576 ? Math.max(1, Math.round(bytes / 1024)) + " KiB" : mib(bytes);
  if (!product) { root.append(el("p", { class: "product-notice warning", text: "No se pudo conectar con RAG. Recarga la página." })); return; }
  if (!product.can.documents) { root.append(el("p", { class: "product-notice warning", text: "Tu cuenta no puede aportar documentos en esta biblioteca." })); return; }
  const isAdmin = product.user.role === "administrator";

  function post(path, body) { return uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body ?? {}) }); }
  // F7-H6: una biblioteca indexada puede tener decenas de miles de documentos: la lista se pagina y se filtra.
  const view = { offset: 0, limit: 200, filter: "" };
  let polling = null;
  const names = (items, max = 20) => items.slice(0, max).map((x) => x.split("/").pop()).join(", ") + (items.length > max ? ` y ${items.length - max} más` : "");

  // Publicación en segundo plano: consulta el avance hasta que termina y entonces vuelve a pintar la pantalla.
  function watch(publishing) {
    if (polling || !publishing || publishing.state !== "Running") return;
    const show = (p) => { status.textContent = `Publicando en segundo plano: ${p.completed} documentos procesados, ${p.remaining} pendientes. Puedes seguir consultando la publicación anterior.`; };
    show(publishing);
    polling = setInterval(async () => {
      const s = await uxFetch("/api/documents/publish/status");
      if (s.outcome.kind !== "ok" || !s.value.publishing) return;
      const p = s.value.publishing;
      if (p.state === "Running") { show(p); return; }
      clearInterval(polling); polling = null;
      await render(p.state === "Done" ? p.result.message : `La publicación no terminó: ${p.error || p.blocked || "error desconocido"}.`);
    }, 2000);
  }

  async function render(message, transfer = null) {
    const query = new URLSearchParams({ offset: view.offset, limit: view.limit });
    if (view.filter) query.set("filter", view.filter);
    const r = await uxFetch("/api/documents?" + query);
    root.replaceChildren(status);
    status.textContent = message ?? "";
    if (r.outcome.kind !== "ok") { root.append(el("p", { class: "product-notice warning", text: r.outcome.message })); return; }
    const data = r.value;
    if (!message && data.publishing?.state === "Done") status.textContent = data.publishing.result?.message || "Publicado.";
    if (!data.manageable) { root.append(el("p", { class: "product-notice warning", text: data.notice })); return; }
    const running = data.publishing && data.publishing.state === "Running";
    const recoverable = data.publishing?.canResume === true;
    const unresolved = running || recoverable;
    if (running) watch(data.publishing);
    if (data.publishing && data.publishing.state !== "Done") {
      const p = data.publishing;
      const jobBox = el("section", { class: "doc-section panel", "aria-labelledby": "doc-job-title" },
        el("h2", { id: "doc-job-title", text: "Publicación guardada" }),
        el("p", { text: p.error || "El trabajo sigue en curso. La publicación anterior permanece consultable." }));
      root.append(jobBox);
      if (recoverable || running) {
        const permitted = !p.requiresAdmin || isAdmin;
        if (!permitted) jobBox.append(el("p", { text: "Un administrador debe retomar o cancelar este trabajo; se conserva su opción original de visibilidad." }));
        const actions = el("div", { class: "settings-actions" });
        let controlBusy = false;
        for (const [action, label] of [["resume", "Reanudar publicación"], ["cancel", "Cancelar publicación"]]) {
          if (action === "resume" && !recoverable) continue;
          const control = el("button", { type: "button", class: "secondary", text: label, disabled: !permitted });
          control.addEventListener("click", async () => {
            if (controlBusy) return;
            controlBusy = true;
            for (const button of actions.querySelectorAll("button")) button.disabled = true;
            const response = await post(`/api/documents/publish/${action}`, { job: p.job });
            await render(response.outcome.kind === "ok" ? response.value.message : response.outcome.message);
          });
          actions.append(control);
        }
        jobBox.append(actions);
      }
    }

    // Subir archivos.
    const limits = data.limits;
    const input = el("input", { type: "file", id: "doc-files", multiple: true, accept: limits.extensions.join(","), disabled: true });
    const upload = el("button", { type: "button", text: "Subir archivos", disabled: true });
    const drop = el("div", { class: "doc-drop" },
      el("p", {}, el("strong", { text: "Arrastra archivos aquí" }), " o elígelos:"), input,
      el("p", { class: "compact muted", text: `Formatos: ${limits.extensions.join(" ")}. Hasta ${limits.maxDocuments} documentos de hasta ${mib(limits.maxFileBytes)} cada uno. ` +
        (data.remaining > 0 ? `Quedan ${data.remaining} lugares.` : "La biblioteca está llena: retira archivos de la carpeta para añadir otros.") +
        " Puedes seleccionar todos tus archivos juntos; se transfieren por lotes automáticamente." }),
      upload);
    let chosen = transfer?.batches.flatMap(batch => batch.files) ?? [];
    let busy = true;
    function setBusy(value) {
      busy = value; input.disabled = value || unresolved;
      const message = status.textContent;
      choose(chosen);
      if (!chosen.length) status.textContent = message;
      for (const control of root.querySelectorAll("[data-document-action]")) control.disabled = value;
    }
    function choose(files) {
      chosen = [...files];
      const problems = [];
      if (!transfer && chosen.length > data.remaining) problems.push(`Elegiste ${chosen.length} archivos y quedan ${data.remaining} lugares.`);
      const big = chosen.filter((f) => f.size > limits.maxFileBytes).map((f) => f.name);
      if (big.length) problems.push(`Superan ${mib(limits.maxFileBytes)}: ${big.join(", ")}.`);
      const bad = chosen.filter((f) => !limits.extensions.some((e) => f.name.toLowerCase().endsWith(e))).map((f) => f.name);
      if (bad.length) problems.push(`Formato no admitido: ${bad.join(", ")}.`);
      upload.disabled = busy || unresolved || chosen.length === 0 || problems.length > 0;
      status.textContent = problems.length ? problems.join(" ") : chosen.length ? `${chosen.length} archivo(s) listos para subir.` : "";
    }
    input.addEventListener("change", () => { transfer = null; choose(input.files); });
    drop.addEventListener("dragover", (e) => { e.preventDefault(); drop.classList.add("dragging"); });
    drop.addEventListener("dragleave", () => drop.classList.remove("dragging"));
    drop.addEventListener("drop", (e) => {
      e.preventDefault(); drop.classList.remove("dragging");
      if (busy || unresolved) { status.textContent = "Espera o resuelve la publicación guardada antes de soltar más archivos."; return; }
      transfer = null; choose(e.dataTransfer.files);
    });
    upload.addEventListener("click", async () => {
      if (busy || unresolved) return;
      setBusy(true);
      transfer ??= { batches: makeDocumentUploadBatches(chosen, limits.maxUploadDocuments),
        total: chosen.length, completed: 0, language: (navigator.language || "es").split("-")[0] };
      while (transfer.batches.length) {
        const batch = transfer.batches[0];
        status.textContent = `Subiendo archivos: ${transfer.completed} de ${transfer.total} confirmados…`;
        const form = new FormData();
        for (const f of batch.files) form.append("files", f, f.name);
        form.append("language", transfer.language);
        form.append("batchId", batch.id);
        const u = await uxFetch("/api/documents/upload", { method: "POST", body: form });
        if (u.outcome.kind !== "ok" || u.value.uploaded?.length !== batch.files.length) {
          const message = u.outcome.kind === "ok" ? "El servidor no confirmó todo el lote." : u.outcome.message;
          await render(`${transfer.completed} de ${transfer.total} confirmados. ${message} Pulsa Subir archivos para reanudar los pendientes.`, transfer);
          return;
        }
        transfer.completed += batch.files.length;
        transfer.batches.shift();
      }
      await render(`Subidos ${transfer.completed} archivos. Revisa la vista previa y publica.`);
    });
    if (limits.extensions.includes(".xlsx")) drop.append(el("p", { class: "compact muted", text: "Excel (.xlsx): cabeceras en fila 1; texto, números y fechas. Sin fórmulas, macros, vínculos externos, hojas ocultas ni celdas combinadas. No calcula totales; las celdas sin valor no son cero." }));
    root.append(el("section", { class: "doc-section", "aria-labelledby": "doc-upload-title" }, el("h2", { id: "doc-upload-title", text: "Añadir documentos" }), drop));
    if (isAdmin && limits.maxDocuments === 8)
      drop.append(el("p", { class: "compact muted" }, el("a", { href: "/admin.html#library-index-migration", text: "Ampliar esta biblioteca mediante la migración a SQLite" })));
    if (isAdmin && window.renderWikipediaImport) window.renderWikipediaImport({ el, root, status, blocked: unresolved,
      parentBusy: () => busy || unresolved, setBusy, refresh: render });

    // Vista previa única y publicación.
    const planBox = el("section", { class: "doc-section panel doc-plan", "aria-labelledby": "doc-plan-title" }, el("h2", { id: "doc-plan-title", text: "Publicar" }));
    root.append(planBox);
    if (data.problem) planBox.append(el("p", { class: "product-notice warning", text: data.problem }));
    else if (unresolved) planBox.append(el("p", { class: "muted", text: "Hay una publicación guardada. Reanúdala o cancélala antes de revisar otra." }));
    else {
      const p = await post("/api/documents/plan");
      if (p.outcome.kind !== "ok") planBox.append(el("p", { class: "product-notice warning", text: p.outcome.message }));
      else if (p.value.nothing) planBox.append(el("p", { class: "muted", text: p.value.summary }));
      else {
        const plan = p.value;
        planBox.append(el("p", { text: plan.summary }));
        const lists = [["Nuevos", plan.add], ["Actualizados", plan.update], ["Se retiran", plan.remove]];
        for (const [label, items] of lists) if (items.length) planBox.append(el("p", { class: "compact" }, el("strong", { text: label + ": " }), names(items)));
        const visible = el("input", { type: "checkbox", id: "doc-visible", checked: isAdmin, disabled: !isAdmin });
        if (plan.add.length) planBox.append(el("label", { class: "settings-check", for: "doc-visible" }, visible, "Los documentos nuevos quedan visibles para los lectores al publicar"),
          ...(isAdmin ? [] : [el("p", { class: "compact muted", text: "Un administrador decidirá cuándo hacerlos visibles." })]));
        const publish = el("button", { type: "button", text: "Publicar", "data-document-action": "publish" });
        planBox.append(el("div", { class: "settings-actions" }, publish));
        publish.addEventListener("click", async () => {
          if (busy) return;
          setBusy(true); status.textContent = "Publicando… puede tardar unos segundos por documento.";
          const res = await post("/api/documents/publish", { planId: plan.planId, visible: plan.add.length ? visible.checked : false });
          if (res.outcome.kind !== "ok") { setBusy(false); status.textContent = res.outcome.message; return; }
          await render(res.value.message);
          if (res.value.background) { const s = await uxFetch("/api/documents/publish/status"); if (s.outcome.kind === "ok") watch(s.value.publishing); }
        });
      }
    }

    // Documentos publicados.
    const listing = el("section", { class: "doc-section", "aria-labelledby": "doc-list-title" });
    root.append(listing);
    // Cambiar de página o filtrar sólo pide la lista: no vuelve a examinar la carpeta ni descarta los archivos elegidos.
    async function turnPage(focus) {
      if (busy) return;
      busy = true;
      for (const control of listing.querySelectorAll("button, input")) control.disabled = true;
      const query = new URLSearchParams({ offset: view.offset, limit: view.limit, list: "true" });
      if (view.filter) query.set("filter", view.filter);
      const r = await uxFetch("/api/documents?" + query);
      busy = false;
      if (r.outcome.kind === "ok" && r.value.manageable) { data.published = r.value.published; data.page = r.value.page; }
      else { status.textContent = r.outcome.kind === "ok" ? r.value.notice : r.outcome.message; view.offset = data.page.offset; view.filter = data.page.filter ?? ""; }
      showList();
      const target = document.getElementById(focus);
      // En la primera o la última página el botón pulsado queda desactivado: el foco pasa al filtro.
      (target && !target.disabled ? target : document.getElementById("doc-filter"))?.focus();
    }
    function showList() {
    const table = el("table", { class: "doc-table" });
    table.append(el("thead", {}, el("tr", {}, el("th", { text: "Documento" }), el("th", { text: "Tamaño" }), el("th", { text: "Para los lectores" }), isAdmin ? el("th", { text: "Acción" }) : null)));
    const body = el("tbody");
    for (const d of data.published) {
      const row = el("tr", {}, el("td", { text: d.path }), el("td", { text: kib(d.bytes) }),
        el("td", {}, el("span", { class: "doc-badge" + (d.visible ? "" : " hidden-doc"), text: d.visible ? "Visible" : d.hiddenReason || "Oculto" })));
      if (isAdmin) {
        const toggle = el("button", { type: "button", class: "secondary", text: d.visible ? "Ocultar" : "Hacer visible", "data-document-action": "visibility" });
        toggle.addEventListener("click", async () => {
          if (busy) return;
          setBusy(true);
          const v = await post(`/api/documents/${encodeURIComponent(d.resourceId)}/visibility`, { visible: !d.visible });
          await render(v.outcome.kind === "ok" ? (v.value.visible ? `${d.path} ya es visible para los lectores.` : `${d.path} quedó oculto a los lectores.`) : v.outcome.message);
        });
        row.append(el("td", {}, toggle));
      }
      body.append(row);
    }
    if (!data.published.length) body.append(el("tr", {}, el("td", { colspan: isAdmin ? "4" : "3", class: "muted", text: "Aún no hay documentos publicados." })));
    table.append(body);
    const page = data.page;
    const filter = el("input", { type: "search", id: "doc-filter", placeholder: "Filtrar por nombre o carpeta", value: view.filter });
    const apply = el("button", { type: "button", class: "secondary", text: "Filtrar" });
    const prev = el("button", { type: "button", class: "secondary", text: "Anterior", id: "doc-prev", disabled: page.offset === 0 });
    const next = el("button", { type: "button", class: "secondary", text: "Siguiente", id: "doc-next", disabled: page.offset + page.limit >= page.total });
    const shown = page.total === 0 ? "Sin coincidencias." : `${page.offset + 1}–${Math.min(page.offset + page.limit, page.total)} de ${page.total}` + (page.total !== page.all ? ` (de ${page.all} publicados)` : "");
    apply.addEventListener("click", () => { view.filter = filter.value.trim(); view.offset = 0; turnPage("doc-filter"); });
    filter.addEventListener("keydown", (e) => { if (e.key === "Enter") apply.click(); });
    prev.addEventListener("click", () => { view.offset = Math.max(0, view.offset - view.limit); turnPage("doc-prev"); });
    next.addEventListener("click", () => { view.offset += view.limit; turnPage("doc-next"); });
    const tools = el("div", { class: "settings-actions" }, el("label", { for: "doc-filter", class: "compact", text: "Buscar: " }), filter, apply);
    const pager = page.all > page.limit || view.filter ? el("div", { class: "settings-actions" }, prev, el("span", { class: "compact muted", text: shown }), next) : null;
    listing.replaceChildren(...[el("h2", { id: "doc-list-title", text: "Documentos publicados" }),
      page.all > page.limit || view.filter ? tools : null, table, pager].filter(Boolean));
    }
    showList();
    setBusy(false);
    if (message) status.textContent = message;
  }
  await render();
})();
