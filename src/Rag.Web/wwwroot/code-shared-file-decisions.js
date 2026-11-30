"use strict";
(() => {
  let active = null;
  function node(tag, text) { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; return e; }
  function clear() { if (active) { active.controller.abort(); active.host.replaceChildren(); active = null; } }
  function render(host, context) {
    clear();
    if (!host || !context || context.signal?.aborted) return;
    const state = { host, context, controller: new AbortController(), review: null, catalog: null, busy: false, reading: false, uncertain: false,
      campaignOffset: 0, matchOffset: 0, historyOffset: 0, pageSize: 20, request: 0 };
    active = state;
    context.signal?.addEventListener("abort", () => state.controller.abort(), { once: true });
    const section = node("section"); section.className = "panel code-evaluations-actions"; section.id = "shared-files-panel";
    section.append(node("h3", "Archivos compartidos entre muestras"), node("p", "Revisa cada coincidencia y registra la decisión acordada. La declaración no acredita identidad, independencia ni aceptación de F2."));
    const status = node("p", "Carga las campañas de esta revisión."); status.id = "shared-files-status"; status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
    const campaignLabel = node("label", "Campaña de evaluación"); const campaign = node("select"); campaign.id = "shared-files-campaign"; campaignLabel.append(campaign);
    const matchLabel = node("label", "Coincidencia por muestras, huella y tamaño"); const match = node("select"); match.id = "shared-files-match"; matchLabel.append(match);
    const decisionLabel = node("label", "Decisión"); const decision = node("select"); decision.id = "shared-files-decision";
    for (const [value, label] of [["", "Selecciona una decisión"], ["Accept", "Aceptar la coincidencia declarada"], ["Withdraw", "Retirar aceptación"]]) { const o = node("option", label); o.value = value; decision.append(o); } decisionLabel.append(decision);
    function field(id, label) { const l = node("label", label); const input = node("input"); input.id = id; input.maxLength = 80; input.required = true; l.append(input); return [l, input]; }
    const [reviewerLabel, reviewer] = field("shared-files-reviewer", "Identificador del revisor declarado");
    const [reasonLabel, reason] = field("shared-files-reason", "Código de motivo");
    const [evidenceLabel, evidence] = field("shared-files-evidence", "Identificador de evidencia protegida");
    const confirmationLabel = node("label", "Confirmo que revisé la coincidencia y la decisión acordada "); confirmationLabel.className = "shared-files-confirm-label"; const confirmation = node("input"); confirmation.type = "checkbox"; confirmation.id = "shared-files-confirm"; confirmationLabel.append(confirmation);
    const refresh = node("button", "Cargar o actualizar campañas"); refresh.type = "button"; refresh.id = "shared-files-refresh";
    function pager(prefix, label) {
      const box = node("div"); box.className = "code-actions";
      const previous = node("button", label + ": anteriores"); previous.type = "button"; previous.id = prefix + "-previous";
      const next = node("button", label + ": siguientes"); next.type = "button"; next.id = prefix + "-next";
      const description = node("span", "Sin página cargada."); description.id = prefix + "-page"; description.setAttribute("role", "status");
      box.append(previous, next, description); return { box, previous, next, description };
    }
    const campaignPages = pager("shared-files-campaign", "Campañas");
    const matchPages = pager("shared-files-match", "Coincidencias");
    const historyPages = pager("shared-files-history", "Historial");
    const submit = node("button", "Registrar decisión"); submit.type = "button"; submit.id = "shared-files-submit"; submit.disabled = true;
    const fields = node("div"); fields.className = "code-evaluations-fields"; fields.append(campaignLabel, matchLabel, decisionLabel, reviewerLabel, reasonLabel, evidenceLabel);
    const history = node("div"); history.id = "shared-files-history";
    section.append(status, refresh, campaignPages.box, fields, matchPages.box, confirmationLabel, submit, historyPages.box, history); host.replaceChildren(section);
    const base = context.basePath + "/revisions/" + encodeURIComponent(context.snapshotId) + "/evaluations/campaigns";
    const query = "?generation=" + encodeURIComponent(context.generation) + "&configuration=" + encodeURIComponent(context.configuration);
    const still = () => active === state && !state.controller.signal.aborted;
    const gate = () => { const blocked = state.busy || state.reading;
      for (const control of [campaign, match, decision, reviewer, reason, evidence, confirmation, refresh]) control.disabled = blocked;
      campaignPages.previous.disabled = blocked || !state.catalog || state.campaignOffset === 0;
      campaignPages.next.disabled = blocked || !state.catalog?.partial;
      matchPages.previous.disabled = blocked || !state.review || state.matchOffset === 0;
      matchPages.next.disabled = blocked || !state.review?.matchesPartial;
      historyPages.previous.disabled = blocked || !state.review || state.historyOffset === 0;
      historyPages.next.disabled = blocked || !state.review?.historyPartial;
      submit.disabled = blocked || state.uncertain || !state.review || state.review.readOnly === true || !match.value || !decision.value || !confirmation.checked; };
    function options(select, rows, placeholder) { select.replaceChildren(); const first = node("option", placeholder); first.value = ""; select.append(first); for (const [value, label] of rows) { const o = node("option", label); o.value = value; select.append(o); } }
    async function get(url) { const r = await fetch(url, { headers: { Accept: "application/json" }, signal: state.controller.signal }); const body = await r.json(); if (!r.ok) throw new Error(body?.message || body?.error || `HTTP ${r.status}`); return body; }
    function describe(page, offset, total, count) {
      page.description.textContent = total === 0 ? "Sin resultados." : count === 0 ? `Sin resultados en esta página. Total: ${total}.` : `Mostrando ${offset + 1}–${offset + count} de ${total}.`;
    }
    async function loadReview() {
      state.review = null; options(match, [], "Selecciona una coincidencia"); history.replaceChildren(); confirmation.checked = false; gate();
      if (!campaign.value) return;
      const selected = campaign.value, request = ++state.request; state.reading = true; gate();
      try { const data = await get(base + "/" + encodeURIComponent(selected) + "/shared-files" + query + "&matchOffset=" + state.matchOffset + "&historyOffset=" + state.historyOffset + "&take=" + state.pageSize); if (!still() || campaign.value !== selected || request !== state.request) return;
        state.review = data; options(match, data.matches.map((m, i) => [String(i + 1), `${m.heldSampleKey} ↔ ${m.previousSampleKey} · ${m.sha256} · ${m.bytes} bytes`]), "Selecciona una coincidencia");
        describe(matchPages, data.matchOffset, data.matchTotal, data.matches.length);
        describe(historyPages, data.historyOffset, data.historyTotal, data.history.length);
        history.append(node("h4", "Historial de decisiones"));
        if (!data.history.length) history.append(node("p", data.historyTotal ? "No hay decisiones en esta página." : "Sin decisiones registradas."));
        for (const item of data.history) history.append(node("p", `${item.spec.decision === "Accept" ? "Aceptación" : "Retirada"} · ${item.spec.heldSampleKey} ↔ ${item.spec.previousSampleKey} · ${item.spec.sha256} · ${item.spec.reviewerDeclaration} · ${item.spec.reasonCode} · ${item.spec.evidenceReference}`));
        status.textContent = data.readOnly ? "Copia en solo lectura." : "Selecciona una coincidencia y completa la declaración."; return true;
      } catch (error) { if (still() && request === state.request) { status.textContent = error.message || "No se pudo cargar la campaña."; state.review = null; } return false;
      } finally { if (still() && request === state.request) { state.reading = false; gate(); } }
    }
    async function loadCampaigns() { if (state.busy || state.reading) return; state.reading = true; const request = ++state.request; state.review = null; gate(); try {
      const data = await get(base + "/shared-files" + query + "&offset=" + state.campaignOffset + "&take=" + state.pageSize); if (!still() || request !== state.request) return;
      state.uncertain = false; options(campaign, data.campaigns.map(c => [c.id, c.key + " · " + c.id]), "Selecciona una campaña");
      state.catalog = data; state.matchOffset = 0; state.historyOffset = 0; options(match, [], "Selecciona una coincidencia"); history.replaceChildren(); confirmation.checked = false;
      describe(campaignPages, data.offset, data.total, data.campaigns.length); matchPages.description.textContent = historyPages.description.textContent = "Sin página cargada.";
      status.textContent = data.campaigns.length ? "Selecciona una campaña." : "No hay campañas en esta página.";
    } catch (error) { if (still() && request === state.request) { state.catalog = null; status.textContent = error.message || "No se pudieron cargar las campañas."; } } finally { if (still() && request === state.request) { state.reading = false; gate(); } } }
    refresh.addEventListener("click", () => { state.campaignOffset = 0; void loadCampaigns(); });
    campaignPages.previous.addEventListener("click", () => { state.campaignOffset = Math.max(0, state.campaignOffset - state.pageSize); void loadCampaigns(); });
    campaignPages.next.addEventListener("click", () => { state.campaignOffset += state.pageSize; void loadCampaigns(); });
    matchPages.previous.addEventListener("click", () => { state.matchOffset = Math.max(0, state.matchOffset - state.pageSize); void loadReview(); });
    matchPages.next.addEventListener("click", () => { state.matchOffset += state.pageSize; void loadReview(); });
    historyPages.previous.addEventListener("click", () => { state.historyOffset = Math.max(0, state.historyOffset - state.pageSize); void loadReview(); });
    historyPages.next.addEventListener("click", () => { state.historyOffset += state.pageSize; void loadReview(); });
    campaign.addEventListener("change", () => { state.matchOffset = 0; state.historyOffset = 0; void loadReview(); });
    for (const control of [match, decision, reviewer, reason, evidence]) {
      const changed = () => { confirmation.checked = false; gate(); };
      control.addEventListener("change", changed); control.addEventListener("input", changed);
    }
    confirmation.addEventListener("change", gate); gate();
    submit.addEventListener("click", async () => {
      const selected = state.review?.matches?.[Number(match.value) - 1]; const key = /^[\p{L}\p{N}_-]{1,80}$/u;
      if (state.busy || state.reading || state.uncertain || !selected || !confirmation.checked || !["Accept", "Withdraw"].includes(decision.value) || ![reviewer.value, reason.value, evidence.value].every(x => key.test(x.trim()))) { status.textContent = "Selecciona una coincidencia y completa identificadores válidos y la confirmación."; return; }
      const campaignId = campaign.value; const payload = { expectedSnapshotId: context.snapshotId, expectedGeneration: context.generation, expectedDecisionToken: state.review.decisionToken,
        decision: { ...selected, decision: decision.value, reviewerDeclaration: reviewer.value.trim(), reasonCode: reason.value.trim(), evidenceReference: evidence.value.trim() } };
      state.busy = true; gate(); let response;
      try { response = await fetch(base + "/" + encodeURIComponent(campaignId) + "/shared-files/decisions?configuration=" + encodeURIComponent(context.configuration), { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, body: JSON.stringify(payload), signal: state.controller.signal });
        const body = await response.json(); if (!response.ok) { if (response.status >= 500) state.uncertain = true; throw new Error(body?.message || body?.error || `HTTP ${response.status}`); }
        if (!body?.id) { state.uncertain = true; throw new Error("El servidor no devolvió un recibo verificable."); }
        if (still()) { window.codeCampaignAssessment?.invalidate(context, campaignId); state.historyOffset = 0; const refreshed = await loadReview(); if (still()) status.textContent = refreshed ? "Decisión registrada. Prepara una nueva evaluación para aplicarla." : "Decisión registrada, pero no se pudo actualizar el historial. Actualiza antes de otra acción."; }
      } catch (error) { if (still()) { if (!response || response.ok || response.status >= 500) state.uncertain = true; window.codeCampaignAssessment?.invalidate(context, campaignId); state.review = null; status.textContent = state.uncertain ? "Resultado incierto. Actualiza y comprueba el historial antes de decidir otra acción; no se reintentó." : (error.message || "No se registró la decisión. Actualiza el estado."); } }
      finally { if (still()) { state.busy = false; gate(); } }
    });
  }
  window.codeSharedFileDecisions = Object.freeze({ render, clear });
})();
