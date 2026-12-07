"use strict";
// Explicit structured demo, separate from documentary/name routing. No prompt, URL or operation comes from this form.
(async function () {
  const host = document.getElementById("loyalty-period-root"), el = window.ragEl;
  if (!host || !el || !await window.ragProduct) return;
  let generation = 0, controller = null, options = null;
  const details = el("details", { class: "panel loyalty-period" });
  const summary = el("summary", { text: "Puntos por periodo · demostración ficticia" });
  const status = el("p", { role: "status", "aria-live": "polite", id: "loyalty-period-status" });
  const content = el("div"), result = el("section", { id: "loyalty-period-result", "aria-label": "Respuesta de puntos por periodo", "aria-live": "polite" });
  details.append(summary, status, content, result);
  async function reload() {
    controller?.abort(); const ticket = ++generation; result.replaceChildren(); content.replaceChildren(); options = null;
    const response = await uxFetch("/api/loyalty-period/options");
    if (ticket !== generation) return;
    if (response.outcome.kind !== "ok") {
      if (response.status === 403 || response.status === 401) { host.replaceChildren(); return; }
      host.replaceChildren(details); status.textContent = response.value?.message || "No se pudo comprobar la fuente. No hay datos confirmados.";
      const retry = el("button", { type: "button", text: "Actualizar ámbitos", class: "secondary" }); retry.addEventListener("click", () => void reload()); content.append(retry); return;
    }
    if (!response.value.enabled) { host.replaceChildren(); return; }
    options = response.value; host.replaceChildren(details);
    status.textContent = options.rules;
    const refresh = el("button", { type: "button", class: "secondary", text: "Actualizar ámbitos" }); refresh.addEventListener("click", () => void reload());
    if (!options.grants.length) { content.append(el("p", { text: "No tienes una concesión vigente de red y sujeto para esta demostración." }), refresh); return; }
    const form = el("form", { id: "loyalty-period-form" }), select = el("select", { id: "loyalty-period-grant" });
    for (const g of options.grants) select.append(el("option", { value: g.id, text: g.label }));
    const from = el("input", { id: "loyalty-period-start", type: "date", required: true, min: "2000-01-01", max: "2100-12-31" });
    const to = el("input", { id: "loyalty-period-end", type: "date", required: true, min: "2000-01-01", max: "2100-12-31" });
    const read = el("button", { type: "submit", text: "Consultar periodo" }), stop = el("button", { type: "button", class: "secondary", text: "Detener", disabled: true });
    form.append(el("label", { for: select.id, text: "Red y sujeto autorizados" }), select,
      el("label", { for: from.id, text: "Desde (UTC, inclusive)" }), from, el("label", { for: to.id, text: "Hasta (UTC, inclusive)" }), to,
      el("div", { class: "ask-actions" }, read, stop, refresh)); content.append(form);
    let sending = false;
    form.addEventListener("input", () => { result.replaceChildren(); });
    stop.addEventListener("click", () => { ++generation; controller?.abort(); result.replaceChildren(); status.textContent = "Consulta interrumpida; no se muestran datos pendientes."; });
    form.addEventListener("submit", async event => {
      event.preventDefault(); if (sending) return; sending = true; const active = ++generation;
      result.replaceChildren(); controller = new AbortController(); status.textContent = "Consultando la fuente de demostración.";
      for (const node of [read, select, from, to]) node.disabled = true; stop.disabled = false;
      try {
        const r = await uxFetch("/api/loyalty-period/read", { method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ grantId: select.value, scopeSha256: options.scopeSha256, mappingSha256: options.mappingSha256, start: from.value, end: to.value }), signal: controller.signal });
        if (generation !== active || !host.isConnected) return;
        if (r.outcome.kind !== "ok") { status.textContent = r.value?.message || "No hay datos confirmados. Actualiza los ámbitos y vuelve a consultar."; return; }
        const v = r.value;
        result.append(el("h3", { text: "Resultado ficticio del periodo" }), el("p", { text: `${from.value} a ${to.value} · ${select.selectedOptions[0].textContent}` }));
        result.append(el("p", { id: "loyalty-period-points", text: v.points.state === "Known" ? `Puntos ganados: ${v.points.points.toLocaleString("es-MX")}.` : "Puntos ganados: desconocidos; no se confirman como cero." }));
        result.append(el("p", { id: "loyalty-period-order", text: v.lastEligibleOrder.state === "Known" ? `Último pedido elegible: ${v.lastEligibleOrder.date}.` : v.lastEligibleOrder.state === "None" ? "No hubo pedido elegible en este periodo, según la fuente completa." : "Fecha del último pedido elegible: desconocida." }));
        const proof = el("details", { class: "loyalty-period-proof" }, el("summary", { text: "Fuente y corte de datos" }));
        proof.append(el("p", { text: `${v.source.sourceId} · ${v.source.operationId} · corte ${v.source.dataCut} · recuperado ${v.source.retrievedUtc}` }),
          el("p", { text: `Revisión ${v.source.revision} · catálogo ${v.source.catalogVersion}` }),
          el("p", { text: `Contrato ${v.source.contractSha256} · respuesta ${v.source.responseSha256}` })); result.append(proof);
        status.textContent = v.message;
      } catch { if (generation === active) status.textContent = "Fuente no disponible. No hay datos confirmados."; }
      finally { sending = false; for (const node of [read, select, from, to]) node.disabled = false; stop.disabled = true; }
    });
  }
  await reload();
})();
