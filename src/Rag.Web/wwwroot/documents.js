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
  const view = { offset: 0, limit: 200, filter: "", unreadable: false };
  let polling = null;
  const uploads = window.documentUploads({ el, stored: () => render() });
  const stages = { Reading: "leyendo", Indexing: "indexando" };
  const names = (items, max = 20) => items.slice(0, max).map((x) => x.split("/").pop()).join(", ") + (items.length > max ? ` y ${items.length - max} más` : "");

  // Publicación en segundo plano: consulta el avance hasta que termina y entonces vuelve a pintar la pantalla.
  function watch(publishing) {
    if (polling || !publishing || publishing.state !== "Running") return;
    const show = (p) => { status.textContent = `Publicando en segundo plano: ${p.completed} documentos procesados, ${p.remaining} pendientes. ` +
      (p.progress?.total > 1 ? `Ahora: ${p.progress.path}, ${stages[p.progress.stage]} parte ${p.progress.done} de ${p.progress.total}. ` : "") + "Puedes seguir consultando la publicación anterior."; };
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

  // Una carga que termina, una publicación y un botón pueden repintar a la vez: solo acaba el último repintado, sus avisos
  // no se pierden y los controles de la pantalla anterior dejan de valer desde el principio.
  let painting = 0, notice = null;
  async function render(message) {
    const mine = ++painting, stale = () => mine !== painting;
    notice = message ?? notice;
    for (const control of root.querySelectorAll("[data-document-action]")) control.disabled = true;
    const query = new URLSearchParams({ offset: view.offset, limit: view.limit });
    if (view.filter) query.set("filter", view.filter);
    if (view.unreadable) query.set("unreadable", "true");
    const r = await uxFetch("/api/documents?" + query);
    if (stale()) return;
    root.replaceChildren(status);
    status.textContent = notice ?? "";
    if (r.outcome.kind !== "ok") { root.append(el("p", { class: "product-notice warning", text: r.outcome.message })); return; }
    const data = r.value;
    if (!notice && data.publishing?.state === "Done") status.textContent = data.publishing.result?.message || "Publicado.";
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

    // Añadir documentos: la sección se conserva entre repintados porque puede tener una carga en curso.
    let busy = true;
    function setBusy(value) {
      busy = value;
      for (const control of root.querySelectorAll("[data-document-action]")) control.disabled = value;
    }
    uploads.update(data.limits, data.remaining);
    root.append(uploads.section);
    if (isAdmin && data.limits.maxDocuments === 8 && !document.getElementById("doc-migrate"))
      uploads.drop.append(el("p", { class: "compact muted", id: "doc-migrate" }, el("a", { href: "/admin.html#library-index-migration", text: "Ampliar esta biblioteca mediante la migración a SQLite" })));
    if (isAdmin && window.renderWikipediaImport) window.renderWikipediaImport({ el, root, status, blocked: unresolved,
      parentBusy: () => busy || unresolved, setBusy, refresh: render });

    // Vista previa única y publicación.
    const planBox = el("section", { class: "doc-section panel doc-plan", "aria-labelledby": "doc-plan-title" }, el("h2", { id: "doc-plan-title", text: "Publicar" }));
    root.append(planBox);
    if (data.problem) planBox.append(el("p", { class: "product-notice warning", text: data.problem }));
    else if (unresolved) planBox.append(el("p", { class: "muted", text: "Hay una publicación guardada. Reanúdala o cancélala antes de revisar otra." }));
    else {
      const checking = el("p", { class: "muted", text: "Revisando los cambios de la carpeta…" });
      planBox.append(checking);
      let p = await post("/api/documents/plan");
      // Otra operación ocupa el turno unos segundos: se repite sin dejar la pantalla en un aviso sin salida.
      for (let wait = 1; p.status === 429 && wait <= 5 && !stale(); wait++) {
        await new Promise((done) => setTimeout(done, wait * 1000));
        if (!stale()) p = await post("/api/documents/plan");
      }
      if (stale()) return;
      checking.remove();
      if (p.outcome.kind !== "ok") {
        const again = el("button", { type: "button", class: "secondary", text: "Volver a revisar", "data-document-action": "plan" });
        again.addEventListener("click", () => render());
        planBox.append(el("p", { class: "product-notice warning", text: p.outcome.message }), el("div", { class: "settings-actions" }, again));
      }
      else if (p.value.nothing) planBox.append(el("p", { class: "muted", text: p.value.summary }));
      else {
        const plan = p.value;
        planBox.append(el("p", { text: plan.summary }));
        const lists = [["Nuevos", plan.add], ["Actualizados", plan.update], ["Se vuelven a leer", plan.reread ?? []], ["Se retiran", plan.remove]];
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
          if (res.status === 409) { await render(res.outcome.message); return; } // La vista previa ya no vale: se muestra la nueva.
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
      if (view.unreadable) query.set("unreadable", "true");
      const r = await uxFetch("/api/documents?" + query);
      busy = false;
      if (r.outcome.kind === "ok" && r.value.manageable) { data.published = r.value.published; data.page = r.value.page; }
      else { status.textContent = r.outcome.kind === "ok" ? r.value.notice : r.outcome.message; view.offset = data.page.offset; view.filter = data.page.filter ?? ""; view.unreadable = data.page.onlyUnreadable; }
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
      const row = el("tr", {}, el("td", {}, d.path, d.unreadable ? el("div", { class: "compact doc-unreadable", text: `Sin contenido consultable: ${d.unreadable}` }) : null), el("td", { text: kib(d.bytes) }),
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
    if (!data.published.length) body.append(el("tr", {}, el("td", { colspan: isAdmin ? "4" : "3", class: "muted", text: view.filter || view.unreadable ? "Ningún documento coincide." : "Aún no hay documentos publicados." })));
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
    const problems = page.unreadable || view.unreadable ? el("button", { type: "button", class: "secondary", id: "doc-unreadable",
      text: view.unreadable ? "Ver todos" : page.unreadable === 1 ? "Ver el que no se pudo leer" : `Ver los ${page.unreadable} que no se pudieron leer` }) : null;
    problems?.addEventListener("click", () => { view.unreadable = !view.unreadable; view.offset = 0; turnPage("doc-unreadable"); });
    const tools = el("div", { class: "settings-actions" }, el("label", { for: "doc-filter", class: "compact", text: "Buscar: " }), filter, apply, problems);
    const filtered = page.all > page.limit || view.filter || problems;
    const pager = filtered ? el("div", { class: "settings-actions" }, prev, el("span", { class: "compact muted", text: shown }), next) : null;
    listing.replaceChildren(...[el("h2", { id: "doc-list-title", text: "Documentos publicados" }),
      filtered ? tools : null, table, pager].filter(Boolean));
    }
    showList();
    setBusy(false);
    if (notice) status.textContent = notice;
    notice = null;
  }
  await render();
  await uploads.pending();
})();
