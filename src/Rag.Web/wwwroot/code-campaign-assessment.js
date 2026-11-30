"use strict";
(() => {
  let active = null;
  function element(tag, text) { const e = document.createElement(tag); if (text !== undefined) e.textContent = String(text); return e; }
  const states = Object.freeze({ Pending: "Pendiente", Blocked: "Bloqueado", ReadyForIndependentReview: "Listo para revisión independiente", Blocking: "Bloqueante", Informational: "Informativo", TargetsMet: "Criterios alcanzados", NotConfigured: "Criterios no configurados" });
  const dimensions = Object.freeze({ Rule: "Reglas", Condition: "Condiciones", Effect: "Efectos", Evidence: "Evidencia", Exception: "Excepciones", Scope: "Alcance", Validity: "Vigencia" });
  const messages = Object.freeze({
    HELDOUT_SHARED_FILE_CONTENT_REVIEW: "Hay archivos compartidos entre muestras; revisa las coincidencias y decisiones registradas.",
    HELDOUT_REUSED_CONTENT_OR_REFERENCE: "La muestra comparte el corpus completo o referencia con una muestra previa.",
    INCIDENT_OVERLAP_UNDETERMINED: "No se pudo determinar si una incidencia afecta a esta campaña.",
    CORPUS_PARTIAL_OR_EMPTY: "El inventario de la muestra está incompleto o vacío.", PROFILE_UNKNOWN: "Falta información del perfil de la muestra.",
    CORPUS_FILE_HASH_UNKNOWN: "No se pudo comprobar la huella de algún archivo incluido.", TUNING_ANTECEDENT_NOT_DECLARED: "Falta declarar una muestra de desarrollo previa.",
    RUN_NOT_RECORDED: "No hay una salida registrada para esta muestra y variante.", MEASUREMENT_NOT_SELECTED: "Falta seleccionar una medición.",
    ADJUDICATION_INCOMPLETE: "La adjudicación está incompleta o contiene elementos no adjudicables.", PRIOR_CRITERION_NOT_CONFIGURED: "Falta configurar un criterio previo requerido.",
    REQUIRED_METRIC_UNAVAILABLE: "No está disponible una métrica requerida.", MINIMUM_SAMPLE_NOT_MET: "No se alcanza el mínimo de elementos adjudicados.", PRIOR_TARGET_NOT_MET: "No se alcanzó una meta previamente declarada."
  });
  const state = value => states[value] || value;
  const issueText = issue => `${state(issue.severity)} · ${messages[issue.code] || "Consulta el código de la incidencia."} [${issue.code}]${issue.sampleKey ? " · muestra " + issue.sampleKey : ""}${issue.variantKey ? " · variante " + issue.variantKey : ""}${issue.dimension ? " · " + (dimensions[issue.dimension] || issue.dimension) : ""}`;
  function clear() { if (active) { active.controller.abort(); active.host.replaceChildren(); active = null; } }
  function render(host, context) {
    clear(); if (!host || !context || context.signal?.aborted) return;
    const s = { host, context, controller: new AbortController(), catalog: null, campaign: null, token: null, selection: new Map(), busy: false, uncertain: false,
      campaignOffset: 0, optionOffset: 0, planOffset: 0, resultOffset: 0, size: 20, sequence: 0, invalidation: 0 };
    active = s; context.signal?.addEventListener("abort", () => s.controller.abort(), { once: true });
    const root = element("section"); root.className = "panel code-evaluations-actions"; root.id = "campaign-assessment-panel";
    root.append(element("h3", "Preparación técnica de una campaña"), element("p", "Selecciona mediciones ya registradas. Calcular la preparación no ejecuta modelos, fuentes ni referencias y no acepta F2."));
    const status = element("p", "Carga las campañas de esta revisión."); status.id = "campaign-assessment-status"; status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
    const reload = element("button", "Cargar campañas para evaluación"); reload.type = "button"; reload.id = "campaign-assessment-load";
    const label = element("label", "Campaña"); const campaigns = element("select"); campaigns.id = "campaign-assessment-campaign"; label.append(campaigns);
    function pager(prefix, name) { const box = element("div"); box.className = "code-actions"; const prev = element("button", name + ": anteriores"); prev.type = "button"; prev.id = prefix + "-previous";
      const next = element("button", name + ": siguientes"); next.type = "button"; next.id = prefix + "-next"; const text = element("span", "Sin página cargada."); text.id = prefix + "-page"; text.setAttribute("role", "status"); box.append(prev, next, text); return { box, prev, next, text }; }
    const cp = pager("campaign-assessment-campaign", "Campañas"), op = pager("campaign-assessment-option", "Mediciones"), pp = pager("campaign-assessment-plan", "Planes"), rp = pager("campaign-assessment-result", "Resultados");
    const optionLabel = element("label", "Medición disponible"); const option = element("select"); option.id = "campaign-assessment-option"; optionLabel.append(option);
    const refLabel = element("label", "Comparación de referencia opcional"); const reference = element("select"); reference.id = "campaign-assessment-reference"; refLabel.append(reference);
    const add = element("button", "Añadir medición seleccionada"); add.type = "button"; add.id = "campaign-assessment-add";
    const chosen = element("div"); chosen.id = "campaign-assessment-selections";
    const reviewerLabel = element("label", "Identificador del revisor declarado"); const reviewer = element("input"); reviewer.id = "campaign-assessment-reviewer"; reviewer.maxLength = 80; reviewerLabel.append(reviewer);
    const confirmLabel = element("label", "Confirmo las mediciones seleccionadas (una selección vacía deja resultados pendientes) "); confirmLabel.className = "shared-files-confirm-label";
    const confirmation = element("input"); confirmation.type = "checkbox"; confirmation.id = "campaign-assessment-confirm"; confirmLabel.append(confirmation);
    const prepare = element("button", "Preparar evaluación técnica"); prepare.type = "button"; prepare.id = "campaign-assessment-prepare";
    const planLabel = element("label", "Plan preparado y vigente"); const plan = element("select"); plan.id = "campaign-assessment-plan"; planLabel.append(plan);
    const run = element("button", "Calcular preparación técnica"); run.type = "button"; run.id = "campaign-assessment-run";
    const results = element("div"); results.id = "campaign-assessment-results";
    const detail = element("div"); detail.id = "campaign-assessment-detail";
    root.append(status, reload, cp.box, label, optionLabel, refLabel, add, op.box, chosen, reviewerLabel, confirmLabel, prepare,
      planLabel, pp.box, run, rp.box, results, detail); host.replaceChildren(root);
    const base = context.basePath + "/revisions/" + encodeURIComponent(context.snapshotId) + "/evaluations/campaigns";
    const query = "?generation=" + encodeURIComponent(context.generation) + "&configuration=" + encodeURIComponent(context.configuration);
    const alive = () => active === s && !s.controller.signal.aborted;
    function options(select, rows, placeholder) { select.replaceChildren(); const blank = element("option", placeholder); blank.value = ""; select.append(blank); for (const [value, text] of rows) { const o = element("option", text); o.value = String(value); select.append(o); } }
    function describe(p, data) { p.text.textContent = !data ? "Sin página cargada." : data.total === 0 ? "Sin resultados." : data.items.length ? `Mostrando ${data.offset + 1}–${data.offset + data.items.length} de ${data.total}.` : `Sin resultados en esta página. Total: ${data.total}.`; }
    function gate() { const locked = s.busy || s.uncertain || !s.catalog || s.catalog.readOnly === true;
      reload.disabled = s.busy; campaigns.disabled = s.busy; option.disabled = reference.disabled = s.busy || !s.catalog;
      cp.prev.disabled = s.busy || s.campaignOffset === 0; cp.next.disabled = s.busy || !s.campaignsPartial;
      for (const [pager, offset, data] of [[op, s.optionOffset, s.catalog?.options], [pp, s.planOffset, s.catalog?.plans], [rp, s.resultOffset, s.catalog?.results]]) { pager.prev.disabled = s.busy || !data || offset === 0; pager.next.disabled = s.busy || !data?.partial; }
      add.disabled = locked || !option.value; reviewer.disabled = confirmation.disabled = locked; prepare.disabled = locked || !confirmation.checked;
      plan.disabled = s.busy || !s.catalog; run.disabled = locked || !plan.value; }
    async function get(url) { const r = await fetch(url, { headers: { Accept: "application/json" }, signal: s.controller.signal }); const v = await r.json(); if (!r.ok) throw new Error(v?.message || v?.error || `HTTP ${r.status}`); return v; }
    function selections() { chosen.replaceChildren(); chosen.append(element("p", `Mediciones seleccionadas: ${s.selection.size}. Las no seleccionadas permanecen pendientes.`));
      for (const [key, item] of s.selection) { const line = element("div"); line.append(element("span", `${item.sampleKey} · ${item.variantKey} · ${item.sourceResultId}${item.referenceResultId ? " · comparación " + item.referenceResultId : ""} `));
        const remove = element("button", "Quitar"); remove.type = "button"; remove.addEventListener("click", () => { if (s.busy || s.uncertain) return; s.selection.delete(key); confirmation.checked = false; selections(); gate(); }); line.append(remove); chosen.append(line); } }
    async function loadCampaigns(reset) { if (s.busy) return; if (reset) s.campaignOffset = 0; s.busy = true; s.catalog = null; s.campaign = null; s.token = null; s.selection.clear(); detail.replaceChildren(); confirmation.checked = false; selections(); gate();
      try { const d = await get(base + "/shared-files" + query + "&offset=" + s.campaignOffset + "&take=" + s.size); if (!alive()) return; s.uncertain = false; s.campaignsPartial = d.partial;
        options(campaigns, d.campaigns.map(c => [c.id, c.key + " · " + c.id]), "Selecciona una campaña"); describe(cp, { offset: d.offset, total: d.total, items: d.campaigns });
        for (const p of [op, pp, rp]) describe(p, null); options(option, [], "Selecciona una medición"); options(reference, [], "Sin comparación"); options(plan, [], "Selecciona un plan"); results.replaceChildren(); status.textContent = d.campaigns.length ? "Selecciona una campaña." : "No hay campañas en esta página.";
      } catch (e) { if (alive()) status.textContent = e.message || "No se pudieron cargar campañas."; }
      finally { if (alive()) { s.busy = false; gate(); } } }
    async function loadAssessment() { if (!campaigns.value) return false; const id = campaigns.value, sequence = ++s.sequence, invalidation = s.invalidation; s.campaign = id; s.busy = true; s.catalog = null; detail.replaceChildren(); confirmation.checked = false; gate();
      try { const d = await get(base + "/" + encodeURIComponent(id) + "/assessment" + query + `&optionOffset=${s.optionOffset}&planOffset=${s.planOffset}&resultOffset=${s.resultOffset}&take=${s.size}`);
        if (!alive() || sequence !== s.sequence || campaigns.value !== id || invalidation !== s.invalidation) return false;
        const changed = s.token && s.token !== d.stateToken; if (changed) s.selection.clear(); s.token = d.stateToken; s.catalog = d; s.campaign = id;
        options(option, d.options.items.map((x, i) => [i + 1, `${x.sampleKey} · ${x.variantKey} · ${x.sourceResultId}${x.complete ? " · completa" : " · parcial"}`]), "Selecciona una medición"); options(reference, [], "Sin comparación");
        options(plan, d.plans.items.filter(x => x.canRun).map(x => [x.id, `${x.id} · ${x.taskState} · ${x.selections} mediciones`]), "Selecciona un plan pendiente");
        describe(op, d.options); describe(pp, d.plans); describe(rp, d.results); results.replaceChildren(); results.append(element("h4", "Resultados anteriores"));
        if (!d.results.items.length) results.append(element("p", "No hay resultados en esta página."));
        for (const r of d.results.items) { const line = element("p", `${state(r.status)} · ${r.current ? "vigente" : "histórico"} · ${r.selectedSlots}/${r.plannedSlots} selecciones · ${r.id}`); line.setAttribute("style", "overflow-wrap:anywhere"); results.append(line);
          const show = element("button", "Ver detalle"); show.type = "button"; show.setAttribute("aria-label", "Ver detalle del resultado " + r.id); show.addEventListener("click", () => void showDetail(r.id)); results.append(show);
          const download = element("button", "Descargar informe JSON"); download.type = "button"; download.setAttribute("aria-label", "Descargar informe del resultado " + r.id); download.addEventListener("click", () => void exportResult(r.id)); results.append(download);
          for (const issue of r.issues) results.append(element("p", issueText(issue))); }
        selections(); status.textContent = changed ? "Las entradas cambiaron; vuelve a seleccionar las mediciones." : d.readOnly ? "Copia en solo lectura." : "Selecciona mediciones y confirma. No se ejecuta la reserva."; return true;
      } catch (e) { if (alive() && sequence === s.sequence) status.textContent = e.message || "No se pudo consultar la evaluación."; return false; }
      finally { if (alive() && sequence === s.sequence) { s.busy = false; gate(); } } }
    async function showDetail(id) {
      if (s.busy || !s.campaign || !s.catalog) return; const campaign = s.campaign, sequence = ++s.sequence, invalidation = s.invalidation; s.busy = true; detail.replaceChildren(); gate();
      try { const d = await get(base + "/" + encodeURIComponent(campaign) + "/assessment/results/" + encodeURIComponent(id) + query);
        if (!alive() || sequence !== s.sequence || s.campaign !== campaign || invalidation !== s.invalidation) return;
        const a = d.result.assessment; const heading = element("h4", "Detalle del resultado " + d.result.id); heading.setAttribute("style", "overflow-wrap:anywhere"); detail.append(heading, element("p", `${d.current ? "Vigente" : "Histórico"} · ${state(a.status)} · ${a.selectedSlots}/${a.plannedSlots} selecciones`), element("p", d.scope));
        for (const slot of a.slots) { detail.append(element("h5", `${slot.sampleKey} · ${slot.role} · ${slot.variantKey} · ${slot.outcome}`));
          if (slot.sourceResultId) detail.append(element("p", "Medición: " + slot.sourceResultId));
          for (const [label, measurement] of [["Original", slot.original], ["Referencia ajustada", slot.referenceComparison?.adjusted]]) {
            if (!measurement) continue; detail.append(element("p", `${label} · ${measurement.complete ? "completa" : "parcial"} · pendientes ${measurement.pendingClaims} · ${measurement.decision}`));
            for (const m of measurement.metrics) { const fraction = f => f?.denominator == null ? `${f?.numerator ?? "?"}/desconocido` : f.denominator === 0 ? `${f.numerator}/0 (no definida)` : `${f.numerator}/${f.denominator}`;
              detail.append(element("p", `${dimensions[m.dimension] || m.dimension} · ${state(m.criterionState)} · precisión ${fraction(m.precision)} · recuperación ${fraction(m.recall)} · pendientes ${m.pending}`)); }
            for (const limit of measurement.limits) detail.append(element("p", "Límite: " + limit));
          }
        }
        for (const issue of a.issues) detail.append(element("p", "Incidencia: " + issueText(issue)));
        for (const limit of a.limits) detail.append(element("p", "Límite: " + limit));
        status.textContent = "Detalle consultado; no se recalculó ni se acepta F2.";
      } catch (e) { if (alive() && sequence === s.sequence) status.textContent = e.message || "No se pudo consultar el resultado."; }
      finally { if (alive() && sequence === s.sequence) { s.busy = false; gate(); } }
    }
    async function exportResult(id) {
      if (s.busy || !s.campaign || !s.catalog) return; const campaign = s.campaign, sequence = ++s.sequence, invalidation = s.invalidation; s.busy = true; gate();
      try {
        const d = await get(base + "/" + encodeURIComponent(campaign) + "/assessment/results/" + encodeURIComponent(id) + query);
        if (!alive() || sequence !== s.sequence || s.campaign !== campaign || invalidation !== s.invalidation) return;
        if (d.campaignId !== campaign || d.snapshotId !== context.snapshotId || d.generation !== context.generation || d.result?.id !== id || typeof d.current !== "boolean") throw new Error("El resultado recibido no corresponde a la selección.");
        const packet = { format: "rag-campaign-assessment-export/1", exportedAtUtc: new Date().toISOString(), snapshotId: d.snapshotId, generation: d.generation, campaignId: d.campaignId, currentAtExport: d.current, scope: d.scope, result: d.result };
        const url = URL.createObjectURL(new Blob([JSON.stringify(packet, null, 2)], { type: "application/json;charset=utf-8" }));
        try { const link = element("a"); link.href = url; link.download = "informe-evaluacion-campana.json"; link.click(); }
        finally { setTimeout(() => URL.revokeObjectURL(url), 1000); }
        status.textContent = "Descarga solicitada con el estado consultado; no se recalculó ni se acepta F2.";
      } catch (e) { if (alive() && sequence === s.sequence) status.textContent = e.message || "No se pudo descargar el informe."; }
      finally { if (alive() && sequence === s.sequence) { s.busy = false; gate(); } }
    }
    reload.addEventListener("click", () => void loadCampaigns(true)); cp.prev.addEventListener("click", () => { s.campaignOffset = Math.max(0, s.campaignOffset - s.size); void loadCampaigns(false); }); cp.next.addEventListener("click", () => { s.campaignOffset += s.size; void loadCampaigns(false); });
    campaigns.addEventListener("change", () => { s.selection.clear(); s.token = null; s.campaign = null; s.catalog = null; confirmation.checked = false; s.optionOffset = s.planOffset = s.resultOffset = 0; selections(); results.replaceChildren(); detail.replaceChildren(); gate(); if (campaigns.value) void loadAssessment(); });
    for (const [pager, field] of [[op, "optionOffset"], [pp, "planOffset"], [rp, "resultOffset"]]) { pager.prev.addEventListener("click", () => { s[field] = Math.max(0, s[field] - s.size); void loadAssessment(); }); pager.next.addEventListener("click", () => { s[field] += s.size; void loadAssessment(); }); }
    option.addEventListener("change", () => { const item = s.catalog?.options.items[Number(option.value) - 1]; options(reference, (item?.referenceResultIds || []).map(id => [id, id]), "Sin comparación"); confirmation.checked = false; gate(); });
    reference.addEventListener("change", () => { confirmation.checked = false; gate(); });
    add.addEventListener("click", () => { const x = s.catalog?.options.items[Number(option.value) - 1]; if (!x || s.busy || s.uncertain) return;
      const item = { sampleKey: x.sampleKey, variantKey: x.variantKey, sourceResultId: x.sourceResultId, referenceResultId: reference.value || null }; s.selection.set(x.sampleKey + "\u0000" + x.variantKey, item); confirmation.checked = false; selections(); gate(); });
    reviewer.addEventListener("input", () => { confirmation.checked = false; gate(); }); confirmation.addEventListener("change", gate); plan.addEventListener("change", gate);
    async function post(url, body, kind) { if (s.busy || s.uncertain || !s.catalog || s.catalog.readOnly) return; const invalidation = s.invalidation; s.busy = true; gate(); let response;
      try { response = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, body: JSON.stringify(body), signal: s.controller.signal }); const v = await response.json();
        if (!response.ok) { if (response.status >= 500) s.uncertain = true; throw new Error(v?.message || v?.error || `HTTP ${response.status}`); }
        if (!v?.id && !v?.planId) { s.uncertain = true; throw new Error("Falta recibo verificable."); }
        if (alive() && invalidation !== s.invalidation) { status.textContent = kind + " confirmado; las incidencias o decisiones cambiaron. Actualiza la campaña antes de continuar."; return; }
        if (alive()) { const produced = kind !== "Cálculo" || !!v.resultId; s.busy = false; const loaded = await loadAssessment();
          if (alive()) status.textContent = produced ? (loaded ? kind + " confirmado. Revisa planes y resultados; no acepta F2." : kind + " confirmado, pero no se pudo actualizar. Consulta antes de continuar.")
            : "No se publicó un resultado. Revisa el estado y los bloqueos del plan antes de continuar."; }
      } catch (e) { if (alive()) { if (!response || response.ok || response.status >= 500) s.uncertain = true; s.catalog = null; status.textContent = s.uncertain ? "Resultado incierto. Consulta el estado antes de otra acción; no se reintentó." : (e.message || "La operación fue rechazada."); } }
      finally { if (alive()) { s.busy = false; gate(); } } }
    prepare.addEventListener("click", () => { if (!s.catalog || !confirmation.checked || !/^[\p{L}\p{N}_-]{1,80}$/u.test(reviewer.value.trim())) { status.textContent = "Confirma la selección e indica el revisor declarado."; return; }
      void post(base + "/" + encodeURIComponent(s.campaign) + "/assessment/plans?configuration=" + encodeURIComponent(context.configuration), { expectedSnapshotId: context.snapshotId, expectedGeneration: context.generation, expectedStateToken: s.token, reviewerDeclaration: reviewer.value.trim(), selections: [...s.selection.values()] }, "Plan"); });
    run.addEventListener("click", () => { if (!plan.value) return; void post(base + "/" + encodeURIComponent(s.campaign) + "/assessment/plans/" + encodeURIComponent(plan.value) + "/run?configuration=" + encodeURIComponent(context.configuration), { expectedSnapshotId: context.snapshotId, expectedGeneration: context.generation }, "Cálculo"); });
    s.invalidate = () => { s.invalidation++; s.catalog = null; s.token = null; s.selection.clear(); confirmation.checked = false; selections();
      options(option, [], "Selecciona una medición"); options(reference, [], "Sin comparación"); options(plan, [], "Selecciona un plan"); results.replaceChildren(); detail.replaceChildren();
      for (const p of [op, pp, rp]) describe(p, null); status.textContent = "Las incidencias o decisiones pueden haber cambiado. Actualiza las campañas antes de evaluar."; gate(); };
    selections(); gate();
  }
  function invalidate(context, campaignId) { if (active && active.context === context && active.campaign && campaignId) active.invalidate(); }
  window.codeCampaignAssessment = Object.freeze({ render, clear, invalidate });
})();
