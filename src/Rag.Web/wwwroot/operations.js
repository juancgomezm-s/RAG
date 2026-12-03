"use strict";
// F5 (UX-038, UX-042): consulta de operaciones de negocio de solo lectura. La UI no decide ámbito ni permisos: los aplica el servidor.
const operationStateText = {
  Available: ["Disponible", "good"],
  ConfirmedZero: ["Cero confirmado por la fuente", "good"],
  NoRecords: ["Sin registros (no equivale a cero)", "warning"],
  Partial: ["Resultado parcial: se alcanzó un límite", "warning"],
  Unauthorized: ["Sin permiso para este ámbito", "bad"],
  Unavailable: ["Fuente no disponible", "bad"],
  Stale: ["Datos desactualizados: no se muestran", "bad"],
  InvalidRequest: ["Solicitud inválida", "bad"]
};
function operationsEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
function operationStateLabel(state) { return (operationStateText[state] ?? ["Estado desconocido: " + state, "bad"])[0]; }
function operationSummary(r) {
  const parts = [operationStateLabel(r.state)];
  if (r.sourceAsOfUtc) parts.push("corte de la fuente " + r.sourceAsOfUtc + (r.sourceAgeMinutes !== null && r.sourceAgeMinutes !== undefined ? " (hace " + Math.round(r.sourceAgeMinutes) + " min)" : ""));
  if (r.staleWarning) parts.push("aviso de frescura");
  if (r.temporalMode) parts.push(r.temporalMode);
  if (r.hasMore) parts.push("hay más páginas");
  if ((r.omittedFields ?? []).length) parts.push("campos reservados omitidos: " + r.omittedFields.join(", "));
  return parts.join(" · ");
}
async function operationsRequest(path, body, signal) {
  const response = await fetch(path, body === undefined ? { cache: "no-store", signal } : { method: "POST", cache: "no-store", signal, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const value = await response.json().catch(() => ({}));
  return { status: response.status, value };
}
async function startOperations(host, knownCatalog) {
  const status = operationsEl("p", "Leyendo el catálogo…", "compact muted"); status.setAttribute("role", "status");
  host.append(operationsEl("h1", "Operaciones de negocio (solo lectura)"), status);
  const { status: code, value: catalog } = knownCatalog ? { status: 200, value: knownCatalog } : await operationsRequest("/api/operations/catalog");
  if (code !== 200) { status.textContent = code === 404 ? "Las operaciones no están habilitadas en este servidor." : "No se pudo leer el catálogo (" + code + ")."; return; }
  status.textContent = catalog.statement;
  const select = operationsEl("select"), params = operationsEl("div", null, "code-actions"), result = operationsEl("section", null, "panel"), question = operationsEl("input"), route = operationsEl("p", null, "compact muted");
  select.setAttribute("aria-label", "Operación");
  for (const op of catalog.operations) { const o = operationsEl("option", op.purpose); o.value = op.id; select.append(o); }
  question.placeholder = "Pregunta en lenguaje natural (opcional)"; question.maxLength = 500; question.setAttribute("aria-label", "Pregunta");
  const ask = operationsEl("button", "Sugerir operación", "secondary"); ask.type = "button";
  const run = operationsEl("button", "Consultar"); run.type = "button";
  let generation = 0, active = null;
  function invalidate() { generation++; active?.abort(); active = null; run.disabled = ask.disabled = false; result.replaceChildren(); route.textContent = ""; }
  function renderParams() {
    params.replaceChildren();
    const op = catalog.operations.find(o => o.id === select.value);
    for (const p of op.parameters.filter(p => p.name !== "offset")) {
      const box = operationsEl("label", p.name), input = operationsEl("input"); input.name = p.name; if (p.maxLength) input.maxLength = p.maxLength; box.append(input); params.append(box);
    }
    params.append(operationsEl("p", `Unidad: ${op.semantics.unit}${op.semantics.currency ? " " + op.semantics.currency : ""} · ${op.semantics.aggregation} · ${op.semantics.exclusions} · frescura máxima ${op.freshnessMaxMinutes} min (${op.freshness === "Block" ? "bloquea" : "avisa"})`, "compact muted"));
  }
  select.addEventListener("change", () => { invalidate(); renderParams(); });
  params.addEventListener("input", invalidate); question.addEventListener("input", invalidate);
  document.addEventListener("rag-query-source-changed", invalidate);
  ask.addEventListener("click", async () => {
    invalidate(); const current = generation, request = new AbortController(); active = request; ask.disabled = true;
    try {
    const { status: c, value } = await operationsRequest("/api/operations/route", { question: question.value }, request.signal);
    if (current !== generation) return;
    if (c !== 200) { route.textContent = value.error ?? "No se pudo enrutar."; return; }
    route.textContent = value.operations.length ? "Operaciones compatibles: " + value.operations.join(", ") : "Ninguna operación compatible: no se consulta la fuente.";
    if (value.operations.length) { select.value = value.operations[0]; renderParams(); }
    } catch { if (current === generation) route.textContent = "No se pudo comprobar el catálogo. No se consultó la fuente."; }
    finally { if (current === generation) { ask.disabled = false; active = null; } }
  });
  run.addEventListener("click", async () => {
    invalidate(); const current = generation, request = new AbortController(); active = request;
    const parameters = {};
    for (const input of params.querySelectorAll("input")) if (input.value.trim()) parameters[input.name] = input.value.trim();
    run.disabled = true; result.replaceChildren(operationsEl("p", "Consultando la fuente…", "compact muted"));
    try {
      const { status: c, value: r } = await operationsRequest("/api/operations/" + encodeURIComponent(select.value) + "/execute", { parameters }, request.signal);
      if (current !== generation) return;
      result.replaceChildren();
      if (!r.state) { result.append(operationsEl("p", c === 404 ? "Operación ajena al catálogo." : (r.error ?? "Error " + c), "badge bad")); return; }
      const [, tone] = operationStateText[r.state] ?? ["", "bad"];
      result.append(operationsEl("p", operationSummary(r), "badge " + tone));
      if (r.message) result.append(operationsEl("p", r.message));
      for (const t of r.totals ?? []) {
        const line = operationsEl("p", `${t.name}: ${t.value ?? "desconocido"} ${t.unit ?? ""}`);
        const cite = t.citations?.[0]; if (cite) line.append(operationsEl("span", ` · cita ${cite.queryId} (${cite.queryFingerprint.slice(0, 12)}) fila ${cite.rowKey}`, "compact muted"));
        result.append(line);
      }
      if ((r.rows ?? []).length) {
        const list = operationsEl("ul");
        for (const row of r.rows) list.append(operationsEl("li", row.key + ": " + row.values.map(v => `${v.name}=${v.value ?? "desconocido"}`).join(", ")));
        result.append(list);
      }
      result.append(operationsEl("p", "Huella de la respuesta " + (r.responseSha256 || "—").slice(0, 16) + " · " + r.semantics.sourceCalculation, "compact muted"));
    } catch { if (current === generation) result.replaceChildren(operationsEl("p", "La fuente no está disponible. No se conserva un saldo anterior.", "badge bad")); }
    finally { if (current === generation) { run.disabled = false; active = null; } }
  });
  host.append(select, question, ask, route, params, run, result);
  renderParams();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("operations-root")?.dataset.inline !== "true" && document.getElementById("operations-root")) void startOperations(document.getElementById("operations-root"));
if (typeof module !== "undefined") module.exports = { operationSummary, operationStateLabel };
