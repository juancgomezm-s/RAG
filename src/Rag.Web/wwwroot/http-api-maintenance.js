"use strict";
let httpApiController = null;
let httpApiSelected = "";
function clearHttpApiMaintenance() {
  httpApiController?.abort(); httpApiController = null;
  document.getElementById("http-api-maintenance")?.replaceChildren();
}
async function loadHttpApiMaintenance(force = false) {
  const existing = document.getElementById("http-api-maintenance");
  if (!force && httpApiController && !httpApiController.signal.aborted && existing?.childElementCount) return;
  clearHttpApiMaintenance();
  const controller = new AbortController(); httpApiController = controller;
  const host = document.getElementById("http-api-maintenance"); if (!host) return;
  host.append(element("h2", "Servicios HTTP de lectura"));
  const status = element("p", "Cargando servicios configurados."); status.setAttribute("role", "status"); host.append(status);
  try {
    const data = await api("/api/http-api/sources", { signal: controller.signal });
    if (controller.signal.aborted) return;
    if (!data.enabled || !data.sources?.length) { status.textContent = "No hay servicios HTTP habilitados. El operador debe configurar sus orígenes en el host antes de importar un OpenAPI."; return; }
    status.textContent = "Importar descubre operaciones; no concede acceso ni ejecuta peticiones. El modelo no recibe herramientas libres.";
    const label = element("label", "Servicio configurado"); const select = element("select"); select.id = "http-api-source";
    for (const s of data.sources) { const o = element("option", s.label); o.value = s.id; select.append(o); }
    if (data.sources.some(s => s.id === httpApiSelected)) select.value = httpApiSelected;
    label.append(select); host.append(label); const pane = element("div"); host.append(pane);
    const render = () => { httpApiSelected = select.value; renderHttpApiSource(pane, data.sources.find(s => s.id === select.value), controller.signal); };
    select.addEventListener("change", render); render();
  } catch { if (!controller.signal.aborted) status.textContent = "No se pudo revisar el catálogo HTTP. No se ha ejecutado ninguna lectura."; }
}
function renderHttpApiSource(host, source, signal) {
  host.replaceChildren(); let documentText = "", plan = null, approvedInput = null, sequence = 0, busy = false;
  const renderToken = Symbol(); host.httpApiRenderToken = renderToken;
  const current = () => !signal.aborted && httpApiSelected === source.id && host.isConnected && host.httpApiRenderToken === renderToken;
  const buttons = [];
  const button = (text, fn) => { const b = element("button", text); b.type = "button"; b.addEventListener("click", fn); buttons.push(b); return b; };
  const message = element("p", ""); message.setAttribute("role", "status"); message.setAttribute("aria-live", "polite");
  const result = element("div"); result.id = "http-api-result"; let readButton = null;
  const invalidate = () => { sequence++; approvedInput = null; result.replaceChildren(); if (readButton) readButton.disabled = true; };
  async function run(action) {
    if (busy) return; busy = true; buttons.forEach(b => b.disabled = true); message.textContent = "Procesando…";
    try { await action(); } catch (e) { if (current()) { result.replaceChildren(); message.textContent = e.message || "Operación no completada; no hay datos confirmados."; } }
    finally { busy = false; if (current()) { buttons.forEach(b => b.disabled = false); if (readButton) readButton.disabled = !approvedInput; } }
  }
  const post = (action, body) => api("/api/http-api/sources/" + encodeURIComponent(source.id) + "/" + action, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal });
  host.append(element("p", source.origin + (source.fixture ? " · Ensayo loopback ficticio" : " · HTTPS del host")));
  host.append(element("p", "Revisión " + source.revision + " · " + (source.enabled && source.bindingCurrent ? "Lecturas aprobadas" : "Sin autorización vigente")));
  host.append(message);
  const uploadLabel = element("label", "Contrato OpenAPI JSON local (máximo 256 KiB)");
  const file = element("input"); file.type = "file"; file.accept = ".json,application/json"; file.id = "http-api-file"; uploadLabel.append(file); host.append(uploadLabel);
  const preview = element("div"); preview.id = "http-api-preview";
  file.addEventListener("change", async () => {
    invalidate(); plan = null; documentText = ""; preview.replaceChildren(); const n = sequence;
    const selected = file.files?.[0]; if (!selected) return;
    if (selected.size > 262144) { message.textContent = "El contrato supera 256 KiB."; return; }
    const text = await selected.text(); if (current() && n === sequence) { documentText = text; message.textContent = "Archivo listo para vista previa. No se ha publicado ni consultado."; }
  });
  const previewButton = button("Previsualizar contrato", () => run(async () => {
    invalidate(); preview.replaceChildren(); plan = null; if (!documentText) throw new Error("Selecciona un contrato JSON.");
    const text = documentText, n = sequence;
    const value = await post("preview", { document: text, expectedRevision: source.revision });
    if (!current() || n !== sequence || documentText !== text) return;
    plan = value; message.textContent = value.notice;
    preview.append(element("p", "OpenAPI " + value.openApiVersion + " · Huella " + value.documentSha256));
    const selections = [];
    for (const op of value.reads) {
      const row = element("label"); const check = element("input"); check.type = "checkbox"; check.dataset.operationId = op.id;
      row.append(check, document.createTextNode(" GET " + op.path + " · " + op.label)); preview.append(row);
      preview.append(element("p", op.parameters.map(p => p.name + " (" + p.location + ")").join(", ") || "Sin parámetros")); selections.push(check);
    }
    for (const op of value.excluded) preview.append(element("p", op.method + " " + op.path + ": " + op.reason, "muted"));
    const acknowledgement = element("label"); const ack = element("input"); ack.type = "checkbox"; ack.id = "http-api-ack";
    acknowledgement.append(ack, document.createTextNode(" Confirmo que las operaciones seleccionadas son de lectura y están autorizadas para este origen.")); preview.append(acknowledgement);
    preview.append(button("Aprobar lecturas seleccionadas", () => run(async () => {
      invalidate(); if (!ack.checked || !selections.some(c => c.checked)) throw new Error("Selecciona lecturas y confirma su autorización.");
      await post("approve", { document: text, expectedRevision: plan.revision, planToken: plan.planToken, operationIds: selections.filter(c => c.checked).map(c => c.dataset.operationId), acknowledgeReadOnly: true });
      if (current()) await loadHttpApiMaintenance(true);
    })));
  })); host.append(previewButton, preview);
  if (source.enabled) host.append(button("Revocar lecturas HTTP", () => run(async () => { invalidate(); await post("revoke", { expectedRevision: source.revision }); if (current()) await loadHttpApiMaintenance(true); })));
  if (!source.enabled || !source.bindingCurrent) { host.append(result); return; }
  const operationLabel = element("label", "Lectura aprobada"); const operations = element("select"); operations.id = "http-api-operation"; operations.append(element("option", "Elige una lectura"));
  for (const op of source.operations) { const o = element("option", "GET " + op.path + " · " + op.label); o.value = op.id; operations.append(o); }
  operations.firstChild.value = ""; operationLabel.append(operations); host.append(operationLabel);
  const parameters = element("div"); host.append(parameters); let inputs = [];
  operations.addEventListener("change", () => {
    invalidate(); parameters.replaceChildren(); inputs = []; readButton.disabled = true;
    const op = source.operations.find(x => x.id === operations.value); if (!op) return;
    for (const p of op.parameters) {
      const label = element("label", p.name + " (" + p.location + ")"); const input = element("input"); input.name = p.name; input.autocomplete = "off";
      input.type = p.kind === "Integer" || p.kind === 1 ? "number" : p.kind === "Boolean" || p.kind === 2 ? "checkbox" : "text";
      if (input.type === "text") input.maxLength = p.maxLength; input.addEventListener("input", () => { invalidate(); readButton.disabled = true; }); label.append(input); parameters.append(label); inputs.push({ p, input });
    }
  });
  const request = () => {
    if (!operations.value) throw new Error("Elige una lectura aprobada.");
    const values = {};
    for (const { p, input } of inputs) {
      if (input.type === "number") { const value = Number(input.value); if (!input.value || !Number.isSafeInteger(value)) throw new Error("Introduce un entero válido."); values[p.name] = value; }
      else values[p.name] = input.type === "checkbox" ? input.checked : input.value;
    }
    return { expectedRevision: source.revision, catalogVersion: source.catalogVersion, operationId: operations.value, parameters: values };
  };
  host.append(button("Revisar parámetros", () => run(async () => {
    invalidate(); const input = request(), n = sequence; const review = await post("review", input);
    if (current() && n === sequence) { approvedInput = { ...input, reviewToken: review.reviewToken }; readButton.disabled = false; message.textContent = review.notice; }
  })));
  readButton = button("Leer servicio HTTP", () => run(async () => {
    result.replaceChildren(); if (!approvedInput) throw new Error("Revisa los parámetros primero.");
    const input = approvedInput, n = sequence; const value = await post("read", input);
    if (!current() || n !== sequence) return;
    result.append(element("h3", value.rows.length ? "Respuesta de la fuente" : "La fuente devolvió cero registros"));
    result.append(element("pre", JSON.stringify(value.rows.map(r => r.values), null, 2)));
    const proof = element("details"); proof.append(element("summary", "Fuente y contrato"));
    proof.append(element("p", value.sourceId + " · " + value.method + " " + value.path));
    proof.append(element("p", "Revisión " + value.revision + " · Catálogo " + value.catalogVersion));
    proof.append(element("p", "Contrato " + value.contractSha256 + " · Respuesta " + value.responseSha256));
    proof.append(element("p", "Recuperado: " + value.retrievedUtc));
    proof.append(element("p", value.notice)); result.append(proof); message.textContent = "Lectura completada.";
  })); readButton.disabled = true; host.append(readButton, result);
}
