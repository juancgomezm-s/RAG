"use strict";
(() => {
  let active = null;
  const kinds = ["Rule", "Condition", "Effect", "Exception", "Scope", "Validity", "Evidence"];
  const names = { Rule: "Reglas", Condition: "Condiciones", Effect: "Efectos", Exception: "Excepciones", Scope: "Alcance", Validity: "Vigencia", Evidence: "Evidencia" };
  function element(tag, text) { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; return e; }
  function clear() { if (active) { active.controller.abort(); active.host.replaceChildren(); active = null; } }
  function render(host, context) {
    clear(); if (!host || !context || context.signal?.aborted) return;
    const state = { host, context, controller: new AbortController(), catalog: null, offset: 0, size: 20, busy: false, uncertain: false, dev: null, held: null };
    active = state; context.signal?.addEventListener("abort", () => state.controller.abort(), { once: true });
    const section = element("section"); section.id = "campaign-registration-panel"; section.className = "panel code-evaluations-actions";
    section.append(element("h3", "Preparar campaña de evaluación"), element("p", "Selecciona dos protocolos existentes y declara los criterios antes de preparar propuestas. La muestra reservada es una declaración: el sistema no acredita custodia ni independencia."));
    const status = element("p", "Carga los protocolos de esta carpeta autorizada."); status.id = "campaign-registration-status"; status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
    const reload = element("button", "Cargar protocolos"); reload.type = "button"; reload.id = "campaign-registration-load";
    const prev = element("button", "Protocolos anteriores"); prev.type = "button"; prev.id = "campaign-registration-previous";
    const next = element("button", "Protocolos siguientes"); next.type = "button"; next.id = "campaign-registration-next";
    const page = element("span", "Sin página cargada."); page.id = "campaign-registration-page";
    const pages = element("div"); pages.className = "code-actions"; pages.append(reload, prev, next, page);
    const protocolLabel = element("label", "Protocolo disponible"); const protocol = element("select"); protocol.id = "campaign-registration-protocol"; protocolLabel.append(protocol);
    const details = element("div"); details.id = "campaign-registration-details";
    const useDev = element("button", "Usar como desarrollo"); useDev.type = "button"; useDev.id = "campaign-registration-dev";
    const useHeld = element("button", "Usar como muestra reservada declarada"); useHeld.type = "button"; useHeld.id = "campaign-registration-held";
    const assignments = element("p", "Desarrollo: sin seleccionar · Reservada: sin seleccionar."); assignments.id = "campaign-registration-assignments";
    const keyLabel = element("label", "Clave de campaña"); const key = element("input"); key.id = "campaign-registration-key"; key.maxLength = 80; keyLabel.append(key);
    const criteria = element("fieldset"); criteria.append(element("legend", "Criterios declarados por dimensión"));
    const controls = new Map();
    function check(label, id) { const wrapper = element("label", label + " "); wrapper.className = "shared-files-confirm-label"; const input = element("input"); input.type = "checkbox"; input.id = id; wrapper.append(input); return [wrapper, input]; }
    for (const kind of kinds) {
      const row = element("div"); row.className = "campaign-criteria-row"; row.append(element("strong", names[kind]));
      const [pl, precision] = check("Exigir precisión", `campaign-${kind}-precision`); row.append(pl);
      let recall = null; if (kind !== "Evidence") { const [rl, control] = check("Exigir recuperación", `campaign-${kind}-recall`); recall = control; row.append(rl); } else row.append(element("span", "No aplica"));
      const [ml, minimum] = check("Exigir muestra mínima", `campaign-${kind}-minimum`); row.append(ml); controls.set(kind, { precision, recall, minimum }); criteria.append(row);
    }
    const [confirmLabel, confirmation] = check("Confirmo protocolos y criterios declarados", "campaign-registration-confirm");
    const submit = element("button", "Registrar campaña"); submit.type = "button"; submit.id = "campaign-registration-submit";
    section.append(status, pages, protocolLabel, details, useDev, useHeld, assignments, keyLabel, criteria, confirmLabel, submit); host.replaceChildren(section);
    const base = context.basePath + "/revisions/" + encodeURIComponent(context.snapshotId) + "/evaluations/campaigns";
    const query = "?generation=" + encodeURIComponent(context.generation) + "&configuration=" + encodeURIComponent(context.configuration);
    const alive = () => active === state && !state.controller.signal.aborted;
    const validKey = value => /^[\p{L}\p{N}_-]{1,80}$/u.test(value.trim());
    function selected() { return state.catalog?.protocols?.[Number(protocol.value) - 1] || null; }
    function requirements() { const list = []; for (const [dimension, c] of controls) { const precision = c.precision.checked, recall = !!c.recall?.checked;
      if (c.minimum.checked && !precision && !recall) throw new Error("La muestra mínima requiere seleccionar precisión o recuperación para " + dimension + ".");
      if (precision || recall) list.push({ dimension, precision, recall, minimumSample: c.minimum.checked }); } if (!list.length) throw new Error("Selecciona al menos una métrica."); return list; }
    function gate() {
      const blocked = state.busy || state.uncertain || !state.catalog || state.catalog.readOnly === true; const chosen = selected();
      prev.disabled = state.busy || !state.catalog || state.offset === 0; next.disabled = state.busy || !state.catalog?.partial; reload.disabled = state.busy;
      protocol.disabled = state.busy || !state.catalog; useDev.disabled = blocked || !chosen?.canDevelop; useHeld.disabled = blocked || !chosen;
      key.disabled = blocked; confirmation.disabled = blocked; for (const c of controls.values()) { c.precision.disabled = blocked; if (c.recall) c.recall.disabled = blocked; c.minimum.disabled = blocked; }
      submit.disabled = blocked || !state.dev || !state.held || state.dev.protocolId === state.held.protocolId || !confirmation.checked;
    }
    function requireReconfirmation() { confirmation.checked = false; gate(); }
    key.addEventListener("input", requireReconfirmation);
    for (const c of controls.values()) { c.precision.addEventListener("change", requireReconfirmation); c.recall?.addEventListener("change", requireReconfirmation); c.minimum.addEventListener("change", requireReconfirmation); }
    function assignmentText() { assignments.textContent = `Desarrollo: ${state.dev ? state.dev.sampleKey + " · " + state.dev.protocolId : "sin seleccionar"} · Reservada: ${state.held ? state.held.sampleKey + " · " + state.held.protocolId : "sin seleccionar"}.`; }
    async function load(reset) {
      if (state.busy) return; if (reset) { state.offset = 0; state.dev = state.held = null; confirmation.checked = false; assignmentText(); }
      state.catalog = null; state.busy = true; protocol.replaceChildren(); details.replaceChildren(); gate();
      try { const response = await fetch(base + "/protocols" + query + "&offset=" + state.offset + "&take=" + state.size, { headers: { Accept: "application/json" }, signal: state.controller.signal }); const data = await response.json();
        if (!response.ok) throw new Error(data?.message || data?.error || `HTTP ${response.status}`); if (!alive()) return;
        state.catalog = data; const first = element("option", "Selecciona un protocolo"); first.value = ""; protocol.append(first);
        data.protocols.forEach((p, i) => { const option = element("option", `${p.sampleKey} · ${p.visibilityDeclaration} · ${p.protocolId}`); option.value = String(i + 1); protocol.append(option); });
        page.textContent = data.total === 0 ? "Sin protocolos disponibles." : data.protocols.length ? `Mostrando ${data.offset + 1}–${data.offset + data.protocols.length} de ${data.total}.` : `Sin resultados en esta página. Total: ${data.total}.`;
        status.textContent = state.uncertain ? "Resultado incierto: consulta las campañas registradas antes de volver a esta sección." : data.readOnly ? "Copia en solo lectura." : "Asigna explícitamente un protocolo a cada muestra.";
      } catch (error) { if (alive()) status.textContent = error.message || "No se pudieron cargar los protocolos."; }
      finally { if (alive()) { state.busy = false; gate(); } }
    }
    reload.addEventListener("click", () => void load(true)); prev.addEventListener("click", () => { state.offset = Math.max(0, state.offset - state.size); void load(false); }); next.addEventListener("click", () => { state.offset += state.size; void load(false); });
    protocol.addEventListener("change", () => { const p = selected(); details.replaceChildren();
      if (p) { details.append(element("p", `Método: ${p.matchingVersion || "no informado"} · snapshot: ${p.snapshotId || "no informado"} · perfil: ${p.profileId || "no informado"}.`));
        for (const d of p.dimensions || []) details.append(element("p", `${names[d.kind] || d.kind}: precisión ${d.minimumPrecision ?? "sin fijar"}, recuperación ${d.minimumRecall ?? "sin fijar"}, muestra mínima ${d.minimumAdjudicated ?? "sin fijar"}.`));
        for (const v of p.variants || []) details.append(element("p", `Variante ${v.key}: sistema ${v.systemVersion}, instrucciones ${v.instructionsSha256}, modelo ${v.modelVersion ?? "sin fijar"}.`)); }
      gate(); }); useDev.addEventListener("click", () => { const p = selected(); if (p?.canDevelop) { state.dev = p; confirmation.checked = false; assignmentText(); gate(); } });
    useHeld.addEventListener("click", () => { const p = selected(); if (p) { state.held = p; confirmation.checked = false; assignmentText(); gate(); } }); confirmation.addEventListener("change", gate);
    submit.addEventListener("click", async () => {
      if (state.busy || state.uncertain || !state.catalog || state.catalog.readOnly || !state.dev || !state.held || state.dev.protocolId === state.held.protocolId || !confirmation.checked || !validKey(key.value)) { status.textContent = "Completa la clave y selecciona dos protocolos distintos y la confirmación."; return; }
      let selectedRequirements; try { selectedRequirements = requirements(); } catch (error) { status.textContent = error.message; return; }
      const body = { expectedSnapshotId: context.snapshotId, expectedGeneration: context.generation, key: key.value.trim(), developmentProtocolId: state.dev.protocolId, heldProtocolId: state.held.protocolId, requirements: selectedRequirements };
      state.busy = true; gate(); let response;
      try { response = await fetch(base + "?configuration=" + encodeURIComponent(context.configuration), { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, body: JSON.stringify(body), signal: state.controller.signal });
        const value = await response.json(); if (!response.ok) { if (response.status >= 500) state.uncertain = true; throw new Error(value?.message || value?.error || `HTTP ${response.status}`); }
        if (!value?.id) { state.uncertain = true; throw new Error("El servidor no devolvió un recibo verificable."); }
        if (alive()) { status.textContent = "Campaña registrada: " + value.id + ". Actualiza la sección de archivos compartidos para revisarla."; confirmation.checked = false; }
      } catch (error) { if (alive()) { if (!response || response.ok || response.status >= 500) state.uncertain = true; status.textContent = state.uncertain ? "Resultado incierto. Consulta el estado antes de decidir otra acción; no se reintentó." : (error.message || "No se registró la campaña."); } }
      finally { if (alive()) { state.busy = false; gate(); } }
    });
    gate();
  }
  window.codeCampaignRegistration = Object.freeze({ render, clear });
})();
