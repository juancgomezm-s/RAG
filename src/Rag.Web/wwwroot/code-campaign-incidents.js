"use strict";
(() => {
  let active = null;
  const el = (tag, text) => { const x = document.createElement(tag); if (text !== undefined) x.textContent = String(text); return x; };
  function clear() { if (active) { active.controller.abort(); active.host.replaceChildren(); active = null; } }
  function render(host, context) {
    clear(); if (!host || !context || context.signal?.aborted) return;
    const s = { host, controller: new AbortController(), busy: false, uncertain: false, campaign: null, data: null, campaignOffset: 0, offset: 0, size: 20 }; active = s;
    context.signal?.addEventListener("abort", () => s.controller.abort(), { once: true });
    const root = el("section"); root.className = "panel code-evaluations-actions"; root.id = "campaign-incidents-panel";
    root.append(el("h3", "Incidencias de campaña"), el("p", "Registra una declaración de posible exposición de datos, referencia o mezcla de sesiones. No acredita el hecho ni acepta F2."));
    const status = el("p", "Carga las campañas de esta revisión."); status.id = "campaign-incidents-status"; status.setAttribute("role", "status");
    function button(id, label) { const x = el("button", label); x.id = id; x.type = "button"; return x; }
    function field(id, label, tag = "input") { const l = el("label", label), x = el(tag); x.id = id; l.append(x); return [l, x]; }
    const load = button("campaign-incidents-load", "Cargar campañas"), cp = button("campaign-incidents-campaign-prev", "Campañas anteriores"), cn = button("campaign-incidents-campaign-next", "Campañas siguientes");
    const [cl, campaign] = field("campaign-incidents-campaign", "Campaña", "select");
    const [sl, sample] = field("campaign-incidents-sample", "Muestra afectada", "select");
    const [vl, variant] = field("campaign-incidents-variant", "Clave de variante afectada (opcional)"); variant.maxLength = 80;
    const [kl, category] = field("campaign-incidents-category", "Tipo de incidencia", "select");
    const [rl, reporter] = field("campaign-incidents-reporter", "Identificador del declarante"); reporter.maxLength = 80;
    const [ml, reason] = field("campaign-incidents-reason", "Código de motivo"); reason.maxLength = 80;
    const [fl, confirm] = field("campaign-incidents-confirm", "Confirmo el alcance y la declaración"); confirm.type = "checkbox"; fl.className = "shared-files-confirm-label";
    const save = button("campaign-incidents-save", "Registrar incidencia"), prev = button("campaign-incidents-prev", "Historial anterior"), next = button("campaign-incidents-next", "Historial siguiente");
    const history = el("div"); history.id = "campaign-incidents-history";
    root.append(status, load, cp, cn, cl, sl, vl, kl, rl, ml, fl, save, prev, next, history); host.replaceChildren(root);
    const base = context.basePath + "/revisions/" + encodeURIComponent(context.snapshotId) + "/evaluations/campaigns";
    const query = "?generation=" + encodeURIComponent(context.generation) + "&configuration=" + encodeURIComponent(context.configuration);
    const alive = () => active === s && !s.controller.signal.aborted;
    function options(x, values) { x.replaceChildren(); for (const [v, t] of values) { const o = el("option", t); o.value = v; x.append(o); } }
    options(category, [["", "Selecciona el tipo"], ["DataLeak", "Posible exposición de datos"], ["ReferenceLeak", "Posible exposición de referencia"], ["SessionMix", "Posible mezcla de sesiones"]]);
    function gate() { const locked = s.busy || s.uncertain || !s.data || s.data.readOnly; load.disabled = s.busy; campaign.disabled = s.busy; cp.disabled = s.busy || s.campaignOffset === 0; cn.disabled = s.busy || !s.moreCampaigns;
      for (const x of [sample, variant, category, reporter, reason, confirm]) x.disabled = locked; save.disabled = locked || !confirm.checked; prev.disabled = s.busy || !s.data || s.offset === 0; next.disabled = s.busy || !s.data?.own.partial; }
    async function get(url) { const r = await fetch(url, { headers: { Accept: "application/json" }, signal: s.controller.signal }); const d = await r.json(); if (!r.ok) throw new Error(d?.message || d?.error || `HTTP ${r.status}`); return d; }
    async function campaigns(reset) { if (s.busy) return; if (reset) s.campaignOffset = 0; s.busy = true; s.data = null; s.campaign = null; confirm.checked = false; history.replaceChildren(); gate();
      try { const d = await get(base + "/shared-files" + query + `&offset=${s.campaignOffset}&take=${s.size}`); if (!alive()) return; s.uncertain = false; s.moreCampaigns = d.partial; options(campaign, [["", "Selecciona una campaña"], ...d.campaigns.map(x => [x.id, x.key + " · " + x.id])]); status.textContent = `Campañas: ${d.offset + (d.campaigns.length ? 1 : 0)}–${d.offset + d.campaigns.length} de ${d.total}.`; }
      catch (e) { if (alive()) status.textContent = e.message || "No se pudieron cargar campañas."; }
      finally { if (alive()) { s.busy = false; gate(); } } }
    async function refresh() { if (!campaign.value || s.busy) return false; const id = campaign.value; s.busy = true; s.data = null; confirm.checked = false; gate();
      try { const d = await get(base + "/" + encodeURIComponent(id) + "/incidents" + query + `&offset=${s.offset}&take=${s.size}`); if (!alive() || campaign.value !== id) return false;
        s.campaign = id; s.data = d; options(sample, [["", "Toda la campaña"], ...d.samples.map(x => [x.key, x.key + " · " + x.role])]); history.replaceChildren(); history.append(el("p", `Incidencias relacionadas: ${d.relevantCount}. Declaraciones propias: ${d.own.total}.`));
        for (const x of d.own.items) history.append(el("p", `${x.spec.category} · muestra ${x.spec.sampleKey || "todas"} · variante ${x.spec.variantKey || "todas"} · ${x.spec.reporterDeclaration} · ${x.spec.reasonCode} · ${x.id}`));
        status.textContent = d.readOnly ? "Copia de solo lectura." : "Revisa el historial antes de declarar una incidencia."; return true; }
      catch (e) { if (alive()) status.textContent = e.message || "No se pudo consultar el historial."; return false; }
      finally { if (alive()) { s.busy = false; gate(); } } }
    load.addEventListener("click", () => void campaigns(true)); cp.addEventListener("click", () => { s.campaignOffset = Math.max(0, s.campaignOffset - s.size); void campaigns(false); }); cn.addEventListener("click", () => { s.campaignOffset += s.size; void campaigns(false); });
    campaign.addEventListener("change", () => { s.offset = 0; s.data = null; s.campaign = null; confirm.checked = false; history.replaceChildren(); gate(); if (campaign.value) void refresh(); }); prev.addEventListener("click", () => { s.offset = Math.max(0, s.offset - s.size); void refresh(); }); next.addEventListener("click", () => { s.offset += s.size; void refresh(); });
    for (const x of [sample, variant, category, reporter, reason]) { x.addEventListener("change", () => { confirm.checked = false; gate(); }); x.addEventListener("input", () => { confirm.checked = false; gate(); }); }
    confirm.addEventListener("change", gate);
    save.addEventListener("click", async () => { if (s.busy || s.uncertain || !s.data || !confirm.checked) return;
      const key = /^[\p{L}\p{N}_-]{1,80}$/u; if (!category.value || !key.test(reporter.value.trim()) || !key.test(reason.value.trim()) || (variant.value.trim() && !key.test(variant.value.trim()))) { status.textContent = "Indica tipo, declarante y motivo válidos; la variante es opcional."; return; }
      const id = s.campaign, body = { expectedSnapshotId: context.snapshotId, expectedGeneration: context.generation, expectedIncidentToken: s.data.incidentToken,
        incident: { sampleKey: sample.value || null, variantKey: variant.value.trim() || null, category: category.value, reporterDeclaration: reporter.value.trim(), reasonCode: reason.value.trim() } };
      s.busy = true; gate(); let response;
      try { response = await fetch(base + "/" + encodeURIComponent(id) + "/incidents?configuration=" + encodeURIComponent(context.configuration), { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, body: JSON.stringify(body), signal: s.controller.signal }); const d = await response.json();
        if (!response.ok) { if (response.status >= 500) s.uncertain = true; throw new Error(d?.message || d?.error || `HTTP ${response.status}`); }
        if (!d?.id) { s.uncertain = true; throw new Error("Falta recibo."); } if (!alive()) return;
        window.codeCampaignAssessment?.invalidate(context, id);
        s.busy = false; const loaded = await refresh(); if (alive()) status.textContent = loaded ? "Incidencia registrada. Revisa el historial y prepara una evaluación nueva." : "Incidencia registrada; consulta el historial antes de continuar.";
      } catch (e) { if (alive()) { if (!response || response.ok || response.status >= 500) s.uncertain = true; if (s.uncertain) window.codeCampaignAssessment?.invalidate(context, id); s.data = null; status.textContent = s.uncertain ? "Resultado incierto. Consulta el historial; no se reintentó." : (e.message || "La declaración fue rechazada."); } }
      finally { if (alive()) { s.busy = false; gate(); } }
    });
    gate();
  }
  window.codeCampaignIncidents = Object.freeze({ render, clear });
})();
