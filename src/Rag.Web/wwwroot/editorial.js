"use strict";

const editorialApi = async (path, options = {}) => {
  const response = await fetch("/api/editorial" + path, {
    ...options,
    headers: { Accept: "application/json", ...(options.body ? { "Content-Type": "application/json" } : {}), ...options.headers }
  });
  let body = null;
  try { body = await response.json(); } catch { /* an empty error response is still reported below */ }
  if (!response.ok) {
    const error = new Error(body?.message || body?.error || `La solicitud no pudo completarse (${response.status}).`);
    error.status = response.status;
    throw error;
  }
  return body;
};
const el = (tag, text, cls) => { const node = document.createElement(tag); if (text != null) node.textContent = text; if (cls) node.className = cls; return node; };
const contractFields = { Definition: "definition", Condition: "conditions", Effect: "effects", Exception: "exceptions", Scope: "scope", Validity: "validity" };
const editorialFields = Object.values(contractFields);
const publicationStates = { Draft: "Borrador", Reviewed: "Revisado", Published: "Publicado", Withdrawn: "Retirado" };
const fieldLabel = { definition: "Definición", conditions: "Condiciones", effects: "Efectos", exceptions: "Excepciones", scope: "Alcance", validity: "Vigencia", audiences: "Audiencias" };
let editorialMode = "";
let editorialRevision = null;
let readerRequest = 0;
let editorialRenderGeneration = 0;
let editorialActionBusy = false;
let editorialActionNeedsRefresh = false;
let editorialActionController = null;

function status(message, tone = "") {
  const node = document.getElementById("editorial-status");
  node.textContent = message;
  node.className = tone ? `results-status alert ${tone}` : "results-status";
}
function inputField(form, name, label, { multiline = false, required = false, type = "text", value = "" } = {}) {
  const wrap = el("div", null, "editorial-field");
  const id = `editorial-${name}`;
  const caption = el("label", label); caption.htmlFor = id;
  const control = document.createElement(multiline ? "textarea" : "input");
  control.id = id; control.name = name; control.required = required;
  if (multiline) control.rows = 3; else control.type = type;
  if (value) control.value = value;
  wrap.append(caption, control); form.append(wrap); return control;
}
function prettyDate(value) {
  if (!value) return "Sin fecha";
  const date = new Date(value);
  return Number.isNaN(date.valueOf()) ? value : new Intl.DateTimeFormat("es-MX", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" }).format(date) + " UTC";
}
function appendOriginalLink(host, publicationId, revision, citation) {
  const a = el("a", "Abrir cita verificada en el original", "button secondary");
  const params = new URLSearchParams({ publication: publicationId, revision: String(revision), citation: citation.citationId });
  a.href = "/editorial.html?" + params.toString();
  a.addEventListener("click", async event => {
    event.preventDefault();
    status("Volviendo a comprobar el acceso y la cita en el original…");
    try {
      const exact = await editorialApi(`/knowledge/${encodeURIComponent(publicationId)}/${encodeURIComponent(revision)}/citations/${encodeURIComponent(citation.citationId)}`);
      const quote = el("blockquote", exact.excerpt || "La cita no contiene texto visible.", "excerpt");
      const dialog = document.createElement("dialog"); dialog.className = "editorial-dialog";
      const close = el("button", "Cerrar", "secondary"); close.type = "button"; close.addEventListener("click", () => dialog.close());
      dialog.append(el("h2", "Cita del original"), el("p", `Publicación ${publicationId} · revisión ${revision}`), quote, close);
      document.body.append(dialog); dialog.addEventListener("close", () => dialog.remove(), { once: true }); dialog.showModal();
      status("La cita se verificó de nuevo con el servicio.");
    } catch (error) { status("No se pudo abrir la cita: " + error.message, "bad"); }
  });
  host.append(a);
}
function citationCard(publication, citation) {
  const card = el("article", null, "panel editorial-citation");
  card.append(el("p", citation.excerpt || "Cita disponible en la fuente original.", "excerpt"));
  const sha = el("p", "Huella de cita: " + (citation.sha256 || "No disponible"), "compact muted");
  card.append(sha);
  appendOriginalLink(card, publication.id, publication.revision, citation);
  return card;
}
async function renderReader(host) {
  host.replaceChildren();
  const form = el("form", null, "panel editorial-search");
  const query = inputField(form, "query", "Buscar conocimiento publicado"); query.type = "search"; query.autocomplete = "off";
  const submit = el("button", "Buscar"); submit.type = "submit"; form.append(submit);
  form.addEventListener("submit", async event => {
    event.preventDefault(); await loadReader(query.value.trim());
  });
  host.append(form);
  const results = el("div", null, "editorial-results"); results.id = "editorial-results"; host.append(results);
  const params = new URLSearchParams(location.search);
  if (params.has("publication") || params.has("revision") || params.has("citation")) {
    if (!params.has("publication") || !params.has("revision") || !params.has("citation")) {
      status("El vínculo de cita está incompleto. No se buscará otra publicación o revisión.", "bad"); return;
    }
    const exact = await editorialApi(`/knowledge/${encodeURIComponent(params.get("publication"))}/${encodeURIComponent(params.get("revision"))}/citations/${encodeURIComponent(params.get("citation"))}`);
    const box = el("section", null, "panel"); box.append(el("h2", "Cita solicitada"), el("blockquote", exact.excerpt || "Sin texto visible.", "excerpt"));
    results.append(box); status("Se mostró la cita exacta después de volver a comprobar el acceso."); return;
  }
  await queryReader("", results);
}
async function queryReader(query, target) {
  const request = ++readerRequest;
  status("Buscando publicaciones aprobadas vigentes…"); target.replaceChildren();
  try {
    const report = await editorialApi("/knowledge" + (query ? "?q=" + encodeURIComponent(query) : ""));
    if (request !== readerRequest) return;
    const hits = report.hits || [];
    if (!hits.length) { target.append(el("p", "No hay conocimiento publicado vigente para mostrar.")); status("Búsqueda completada."); return; }
    for (const publication of hits) {
      const card = el("article", null, "panel editorial-hit");
      card.id = `publication-${publication.id}-revision-${publication.revision}`;
      card.append(el("h2", publication.text.definition), el("p", "Revisión " + publication.revision, "compact muted"));
      for (const key of editorialFields) {
        const value = publication.text?.[key]; if (!value || key === "definition") continue;
        const part = el("section", null, "editorial-text"); part.append(el("h3", fieldLabel[key]), el("p", value)); card.append(part);
      }
      if (publication.validFromUtc && publication.validToUtc) {
        card.append(el("p", "Vigencia de publicación de " + prettyDate(publication.validFromUtc) + " a " + prettyDate(publication.validToUtc) + ".", "compact muted"));
      }
      const citations = el("div", null, "editorial-citations"); citations.append(el("h3", "Citas verificables"));
      for (const citation of publication.citations || []) citations.append(citationCard(publication, citation));
      card.append(citations); target.append(card);
    }
    status(`${hits.length} publicación${hits.length === 1 ? "" : "es"} aprobada${hits.length === 1 ? "" : "s"} disponible${hits.length === 1 ? "" : "s"}.`);
  } catch (error) {
    if (request === readerRequest) status("No se pudo consultar el conocimiento publicado: " + error.message, "bad");
  }
}
async function loadReader(query) {
  const target = document.getElementById("editorial-results"); if (target) await queryReader(query, target);
}

function reviewChecklist(form) {
  const section = el("fieldset", null, "editorial-approval"); section.append(el("legend", "Confirmaciones de revisión"));
  for (const [key, label] of Object.entries(fieldLabel)) {
    const row = el("label", null, "editorial-check"); const check = document.createElement("input");
    check.type = "checkbox"; check.name = `approval-${key}`; check.dataset.approval = key; check.required = true;
    row.append(check, document.createTextNode(`Revisé ${label.toLowerCase()}`)); section.append(row);
  }
  form.append(section);
}
function candidateLabel(item) { return `${item.concept || item.conceptKey} · expediente ${item.resultId}`; }
async function renderEditor(host) {
  const generation = ++editorialRenderGeneration;
  const knowledgeResponse = await fetch("/api/document-knowledge", { headers: { Accept: "application/json" } });
  if (!knowledgeResponse.ok) throw new Error("No se pudo leer el selector de expedientes de conocimiento.");
  const knowledge = await knowledgeResponse.json();
  if (generation !== editorialRenderGeneration) return;
  const dossierResults = knowledge?.results || [];
  const candidateReport = await editorialApi("/candidates");
  if (generation !== editorialRenderGeneration) return;
  const candidates = Array.isArray(candidateReport) ? candidateReport : candidateReport.items || [];
  const publicationReport = await editorialApi("/publications");
  if (generation !== editorialRenderGeneration) return;
  const records = Array.isArray(publicationReport) ? publicationReport : publicationReport.items || [];
  if (Number.isSafeInteger(publicationReport.revision)) editorialRevision = publicationReport.revision;
  else if (Array.isArray(publicationReport)) editorialRevision = records.reduce((sum, item) => sum + Math.max(0, Number(item.revision) || 0), 0);
  else editorialRevision = null;
  host.replaceChildren();
  const panel = el("section", null, "panel"); panel.append(el("h2", "Preparar publicación"), el("p", "Selecciona el expediente y concepto exactos; revisa cada texto, su alcance y su vigencia antes de enviar a revisión.", "muted"));
  const form = el("form", null, "editorial-form");
  const dossierWrap = el("div", null, "editorial-field"); const dossierLabel = el("label", "Expediente técnico"); dossierLabel.htmlFor = "editorial-dossier";
  const dossierSelect = document.createElement("select"); dossierSelect.id = "editorial-dossier"; dossierSelect.name = "resultId"; dossierSelect.required = true;
  const blankDossier = el("option", "Selecciona un expediente vigente"); blankDossier.value = ""; blankDossier.disabled = true; blankDossier.selected = true; dossierSelect.append(blankDossier);
  for (const dossier of dossierResults) {
    const option = el("option", `${dossier.key ?? dossier.id} · ${dossier.current ? "vigente" : "histórico"}${dossier.limited ? " · parcial" : ""}`);
    option.value = dossier.id; dossierSelect.append(option);
  }
  dossierWrap.append(dossierLabel, dossierSelect); form.append(dossierWrap);
  const conceptWrap = el("div", null, "editorial-field"); const conceptLabel = el("label", "Concepto del expediente"); conceptLabel.htmlFor = "editorial-concept";
  const conceptSelect = document.createElement("select"); conceptSelect.id = "editorial-concept"; conceptSelect.name = "conceptKey"; conceptSelect.required = true; conceptSelect.disabled = true;
  const blankConcept = el("option", "Selecciona un concepto"); blankConcept.value = ""; blankConcept.disabled = true; blankConcept.selected = true; conceptSelect.append(blankConcept);
  conceptWrap.append(conceptLabel, conceptSelect); form.append(conceptWrap);
  const proposalBox = el("div", null, "editorial-proposals"); proposalBox.id = "editorial-proposals"; form.append(proposalBox);
  const controls = {};
  for (const key of editorialFields) controls[key] = inputField(form, key, fieldLabel[key], { multiline: true, required: true });
  controls.validFromUtc = inputField(form, "validFromUtc", "Vigente desde (UTC)", { required: true, type: "datetime-local" });
  controls.validToUtc = inputField(form, "validToUtc", "Vigente hasta (UTC)", { required: true, type: "datetime-local" });
  const audienceBox = el("fieldset", null, "editorial-audiences"); audienceBox.append(el("legend", "Audiencias autorizadas"));
  for (const audience of editorialSession.audiences || []) {
    const row = el("label", null, "editorial-check"); const check = document.createElement("input"); check.type = "checkbox"; check.name = "audience"; check.value = audience.id;
    row.append(check, document.createTextNode(audience.label || audience.id)); audienceBox.append(row);
  }
  form.append(audienceBox);
  controls.responsible = inputField(form, "responsible", "Responsable declarado", { required: true });
  controls.rationale = inputField(form, "rationale", "Motivo y contexto de la revisión", { multiline: true, required: true });
  const actions = el("div", null, "editorial-actions"); const draft = el("button", "Guardar borrador"); draft.type = "submit"; actions.append(draft); form.append(actions);
  dossierSelect.addEventListener("change", () => {
    conceptSelect.replaceChildren(); const placeholder = el("option", "Selecciona un concepto"); placeholder.value = ""; placeholder.disabled = true; placeholder.selected = true; conceptSelect.append(placeholder);
    for (const item of candidates.filter(candidate => candidate.resultId === dossierSelect.value)) {
      const option = el("option", candidateLabel(item)); option.value = item.conceptKey; conceptSelect.append(option);
    }
    conceptSelect.disabled = conceptSelect.options.length < 2;
    proposalBox.replaceChildren();
    for (const key of editorialFields) controls[key].value = "";
  });
  conceptSelect.addEventListener("change", () => {
    const resultId = dossierSelect.value; const conceptKey = conceptSelect.value;
    const item = candidates.find(candidate => candidate.resultId === resultId && candidate.conceptKey === conceptKey);
    proposalBox.replaceChildren();
    if (!item) return;
    proposalBox.append(el("h3", "Propuestas y citas del expediente"));
    for (const field of item.fields || []) {
      const key = contractFields[field.kind];
      const part = el("section", null, "proposal-field"); part.append(el("h4", fieldLabel[key] || field.kind));
      if (field.proposal) part.append(el("p", field.proposal));
      for (const quote of field.quotes || []) {
        const quoteCard = el("div", null, "proposal-quote"); quoteCard.append(el("blockquote", quote.text, "excerpt"));
        const useQuote = el("button", `Usar esta cita en ${fieldLabel[key] || field.kind}`, "secondary"); useQuote.type = "button";
        useQuote.addEventListener("click", () => {
          if (controls[key]) controls[key].value = quote.text;
        });
        quoteCard.append(useQuote); part.append(quoteCard);
      }
      proposalBox.append(part);
    }
    for (const key of editorialFields) {
      const field = item.fields.find(field => contractFields[field.kind] === key);
      controls[key].value = field?.quotes.some(quote => quote.text === field.proposal) ? field.proposal
        : !field?.proposal && !field?.quotes.length && key !== "definition" ? "No declarado" : "";
    }
  });
  const requestedDossier = new URLSearchParams(location.search).get("result");
  if (requestedDossier && [...dossierSelect.options].some(option => option.value === requestedDossier)) {
    dossierSelect.value = requestedDossier;
    dossierSelect.dispatchEvent(new Event("change"));
  }
  form.addEventListener("submit", async event => {
    event.preventDefault();
    const resultId = dossierSelect.value; const conceptKey = conceptSelect.value;
    if (!resultId || !conceptKey) { status("Selecciona el expediente y concepto exactos.", "bad"); return; }
    const validFromUtc = new Date(controls.validFromUtc.value + "Z"); const validToUtc = new Date(controls.validToUtc.value + "Z");
    if (!Number.isFinite(validFromUtc.valueOf()) || !Number.isFinite(validToUtc.valueOf()) || validFromUtc >= validToUtc) { status("La vigencia debe usar fechas UTC válidas y el inicio debe ser anterior al fin.", "bad"); return; }
    if (!Number.isSafeInteger(editorialRevision)) { status("El servicio no entregó la revisión actual del historial. No se guardó el borrador.", "bad"); return; }
    const body = { expectedRevision: editorialRevision, resultId, conceptKey, definition: controls.definition.value.trim(), conditions: controls.conditions.value.trim(), effects: controls.effects.value.trim(), exceptions: controls.exceptions.value.trim(), scope: controls.scope.value.trim(), validity: controls.validity.value.trim(), validFromUtc: validFromUtc.toISOString(), validToUtc: validToUtc.toISOString(), audiences: [...audienceBox.querySelectorAll("input:checked")].map(input => input.value), responsible: controls.responsible.value.trim(), rationale: controls.rationale.value.trim() };
    try { const created = await editorialApi("/publications", { method: "POST", body: JSON.stringify(body) }); editorialRevision = created.expectedRevision; status("Borrador guardado. Puedes revisarlo y registrar el dictamen explícito."); await renderEditor(host); document.getElementById(`publication-record-${created.publication?.id}`)?.scrollIntoView({ block: "center" }); }
    catch (error) { status("No se guardó el borrador: " + error.message, "bad"); }
  });
  panel.append(form); host.append(panel);
  const history = el("section", null, "panel editorial-history"); history.append(el("h2", "Publicaciones e historial"));
  for (const record of records) history.append(renderRecord(record, host));
  if (!records.length) history.append(el("p", "Aún no hay borradores o publicaciones."));
  host.append(history);
}
function assessmentOutcomeLabel(outcome) {
  return ({ Current: "Vigente al evaluar", Affected: "Evidencia afectada", Indeterminate: "Indeterminado" })[outcome]
    || outcome || "Resultado no disponible";
}
function assessmentActionLabel(action) {
  return action === "Hold" ? "Retención para revisión" : action === "Assess" ? "Evaluación de evidencia" : action || "Acción no disponible";
}
function assessmentFindingsLabel(assessment) {
  const findings = Array.isArray(assessment?.findings) ? assessment.findings : [];
  return findings.length ? findings.map(finding =>
    `${finding.code || "Código no disponible"}${finding.citationId ? ` (cita ${finding.citationId})` : ""}`).join("; ") : "Sin códigos de hallazgo.";
}
function assessmentAuditLink(publication, assessment) {
  const link = el("a", "Abrir evaluación en Auditoría", "compact");
  const query = new URLSearchParams({ publicationImpact: publication.id, assessment: assessment.id });
  link.href = "/editorial.html?" + query.toString();
  return link;
}
function renderAssessmentHistory(record) {
  const history = Array.isArray(record.assessmentHistory) ? record.assessmentHistory : [];
  const ordered = [...history].sort((left, right) =>
    (Date.parse(right.observedAtUtc) || 0) - (Date.parse(left.observedAtUtc) || 0));
  const last = ordered[0] || record.lastAssessment || null;
  if (record.status !== "Published" && !record.reviewHold && !last && !history.length) return null;

  const section = el("section", null, "editorial-impact");
  section.append(el("h4", "Evaluación de evidencia"),
    el("p", "Registro puntual solicitado por una persona responsable; no hay monitoreo continuo.", "compact muted"));
  if (record.reviewHold) {
    section.append(el("p", "Retención activa para revisión. La publicación se excluye de lectura. Restablecer la fuente no libera ni republica este registro; para volver a publicar, crea un nuevo borrador y completa revisión y publicación explícitas.", "alert warning"));
  } else {
    section.append(el("p", "Sin retención activa. Una evaluación no retira ni publica automáticamente el contenido.", "compact"));
  }
  if (last) {
    section.append(el("p", `Último resultado: ${assessmentOutcomeLabel(last.outcome)} · ${prettyDate(last.observedAtUtc)}.`, "compact"),
      el("p", `Acción: ${assessmentActionLabel(last.action)} · responsable declarado: ${last.responsible || "Sin declarar"}.`, "compact"),
      el("p", `Códigos: ${assessmentFindingsLabel(last)}`, "compact"));
    if (last.resultId) section.append(el("p", `Resultado de evidencia: ${last.resultId}`, "compact muted"));
    if (last.modelSha256) section.append(el("p", `SHA-256 del modelo: ${last.modelSha256}`, "compact muted"));
    if (last.rationale) section.append(el("p", `Motivo declarado: ${last.rationale}`, "compact"));
  } else {
    section.append(el("p", "Aún no hay una evaluación de evidencia registrada.", "compact"));
  }

  if (history.length) {
    const details = el("details", null, "editorial-assessment-history");
    details.append(el("summary", `Historial de evaluaciones (${history.length})`));
    const query = new URLSearchParams(location.search);
    const targetPublication = query.get("publicationImpact") === record.id;
    const targetAssessment = targetPublication ? query.get("assessment") : null;
    const visible = ordered.slice(0, 5);
    if (targetAssessment && !visible.some(entry => entry.id === targetAssessment)) {
      const target = ordered.find(entry => entry.id === targetAssessment);
      if (target) visible.push(target);
    }
    if (ordered.length > 5) details.append(el("p", `Se muestran las cinco más recientes de ${ordered.length}${visible.length > 5 ? " y el evento solicitado" : ""}.`, "compact muted"));
    const list = el("ol");
    for (const entry of visible) {
      const item = el("li", null, "editorial-assessment-entry");
      item.dataset.editorialAssessmentId = String(entry.id || "");
      item.dataset.editorialAssessmentPublicationId = record.id;
      item.append(el("p", `${prettyDate(entry.observedAtUtc)} · ${assessmentActionLabel(entry.action)} · ${assessmentOutcomeLabel(entry.outcome)}.`, "compact"),
        el("p", `Revisión de publicación ${entry.publicationRevision ?? "no disponible"} · resultado ${entry.resultId || "no disponible"}.`, "compact muted"),
        el("p", `Códigos: ${assessmentFindingsLabel(entry)}`, "compact"),
        el("p", `Responsable declarado: ${entry.responsible || "Sin declarar"}. Motivo: ${entry.rationale || "Sin motivo registrado"}`, "compact"));
      if (entry.modelSha256) item.append(el("p", `SHA-256 del modelo: ${entry.modelSha256}`, "compact muted"));
      if (entry.id) item.append(assessmentAuditLink(record, entry));
      list.append(item);
    }
    details.append(list);
    section.append(details);
  }
  return section;
}
function renderRecord(record, host) {
  const card = el("article", null, "editorial-record panel"); card.id = `publication-record-${record.id}`; card.dataset.status = record.status;
  const statusBadge = el("span", publicationStates[record.status] || record.status, "badge " + (record.status === "Published" ? "good" : record.status === "Withdrawn" ? "bad" : "warning"));
  card.append(el("h3", `${record.conceptKey} · revisión ${record.revision}`), statusBadge, el("p", `Expediente ${record.resultId} · responsable declarado: ${record.responsible || "Sin declarar"}`));
  if (record.reviewHold) card.append(el("span", "Retención para revisión activa", "badge warning"));
  for (const key of editorialFields) if (record.reviewed?.[key]) card.append(el("p", `${fieldLabel[key]}: ${record.reviewed[key]}`, "compact"));
  card.append(el("p", "Audiencias: " + record.reviewed.audiences.map(id => editorialSession.audiences.find(audience => audience.id === id)?.label || id).join(", "), "compact"),
    el("p", "Vigencia de publicación de " + prettyDate(record.reviewed.validFromUtc) + " a " + prettyDate(record.reviewed.validToUtc) + ".", "compact"));
  if (record.evidenceStatus === "Unavailable")
    card.append(el("p", "Evidencia no verificable. La publicación dejó de estar disponible para sus lectores.", "alert warning"));
  const assessment = renderAssessmentHistory(record);
  if (assessment) card.append(assessment);
  const details = el("details"); details.append(el("summary", "Ver dictamen e historial de citas"));
  for (const entry of record.audit || []) {
    const item = el("p", `${entry.atUtc || "Fecha no disponible"} · ${entry.status} · ${entry.responsible || "Responsable no declarado"}: ${entry.rationale || "Sin motivo registrado"}`, "compact");
    item.dataset.editorialAuditRevision = String(entry.revision);
    details.append(item);
  }
  for (const [key, ok] of Object.entries(record.approval || {})) details.append(el("p", `${fieldLabel[key] || key}: ${ok ? "revisado" : "pendiente"}`, "compact"));
  for (const citation of record.citations || []) details.append(el("p", `Cita ${citation.citationId} · SHA-256 ${citation.quoteSha256}`, "compact"));
  card.append(details);
  if (record.status === "Withdrawn") return card;
  const form = el("form", null, "editorial-decision"); form.dataset.editorialRevision = String(editorialRevision);
  const reason = inputField(form, `rationale-${record.id}`, "Motivo de la revisión, evaluación o retiro", { required: true });
  const confirmer = el("input"); confirmer.type = "text"; confirmer.name = `responsible-${record.id}`; confirmer.required = true; confirmer.setAttribute("aria-label", "Responsable declarado del dictamen"); confirmer.placeholder = "Responsable declarado"; form.append(confirmer);
  if (record.status === "Draft") reviewChecklist(form);
  const actions = el("div", null, "editorial-actions");
  const addAction = (label, action) => {
    const button = el("button", label, action === "withdraw" ? "danger" : "secondary");
    button.type = "button"; button.dataset.action = action;
    button.disabled = editorialActionBusy || editorialActionNeedsRefresh;
    button.addEventListener("click", () => void actOnRecord(record, action, reason, confirmer, form, actions, host));
    actions.append(button);
  };
  if (record.status === "Draft") addAction("Registrar revisión", "review");
  if (record.status === "Reviewed" && !record.reviewHold) addAction("Publicar", "publish");
  if (record.status === "Published") {
    addAction("Evaluar evidencia ahora", "assess");
    if (!record.reviewHold) addAction("Marcar para revisión", "hold");
    addAction("Retirar publicación", "withdraw");
  }
  form.append(actions); card.append(form); return card;
}
function setEditorialActionButtonsDisabled(disabled) {
  for (const button of document.querySelectorAll(".editorial-decision button")) button.disabled = disabled;
}
function requireEditorialRefresh(host, actions, message) {
  editorialActionNeedsRefresh = true;
  setEditorialActionButtonsDisabled(true);
  const refresh = el("button", "Actualizar historial antes de reintentar", "secondary");
  refresh.type = "button";
  refresh.addEventListener("click", async () => {
    if (editorialActionBusy) return;
    editorialActionBusy = true;
    editorialActionNeedsRefresh = false;
    refresh.disabled = true;
    setEditorialActionButtonsDisabled(true);
    try {
      await renderEditor(host);
      editorialActionNeedsRefresh = false;
      status("Historial actualizado. Revisa el estado antes de iniciar otra acción.");
      setEditorialActionButtonsDisabled(false);
    } catch (error) {
      editorialActionNeedsRefresh = true;
      refresh.disabled = false;
      status("No se pudo actualizar el historial. No repitas la acción hasta obtener el estado actual: " + error.message, "bad");
    } finally {
      editorialActionBusy = false;
    }
  });
  actions.replaceChildren(refresh);
  status(message, "bad");
}
async function actOnRecord(record, action, reason, responsible, form, actions, host) {
  if (editorialActionBusy || editorialActionNeedsRefresh) return;
  const approval = {};
  for (const key of Object.keys(fieldLabel)) approval[key] = Boolean(form.querySelector(`[data-approval="${key}"]`)?.checked);
  if (!responsible.value.trim() || !reason.value.trim() || (action === "review" && Object.values(approval).some(value => !value))) {
    status("Completa responsable, motivo y cada confirmación de revisión antes de continuar.", "bad"); return;
  }
  const expectedRevision = Number(form.dataset.editorialRevision);
  if (!Number.isSafeInteger(expectedRevision) || expectedRevision !== editorialRevision) {
    requireEditorialRefresh(host, actions, "La tarjeta se preparó con otra revisión. Actualiza el historial antes de actuar.");
    return;
  }
  const labels = {
    review: "registrar esta revisión", publish: "publicar este contenido para las audiencias seleccionadas",
    withdraw: "retirar esta publicación", assess: "registrar una evaluación puntual de la evidencia",
    hold: "marcar esta publicación para revisión con una retención permanente"
  };
  if (!window.confirm(`¿Confirmas ${labels[action]}? Esta acción quedará en el historial.`)) return;
  if (editorialRevision !== expectedRevision) {
    requireEditorialRefresh(host, actions, "La revisión editorial cambió antes de confirmar. Actualiza el historial antes de reintentar.");
    return;
  }

  const controller = new AbortController();
  editorialActionController = controller;
  editorialActionBusy = true;
  setEditorialActionButtonsDisabled(true);
  const cancel = el("button", "Cancelar solicitud", "secondary");
  cancel.type = "button";
  cancel.addEventListener("click", () => controller.abort());
  actions.append(cancel);
  window.addEventListener("pagehide", () => controller.abort(), { once: true });
  const isEvidenceAction = action === "assess" || action === "hold";
  const route = action === "assess" ? "assess" : action === "hold" ? "hold" : action;
  const body = { expectedRevision, responsible: responsible.value.trim(), rationale: reason.value.trim() };
  if (!isEvidenceAction) body.approval = approval;

  try {
    let changed;
    try {
      changed = await editorialApi(`/publications/${encodeURIComponent(record.id)}/${route}`, {
        method: "POST", body: JSON.stringify(body), signal: controller.signal
      });
    } catch (error) {
      if (error.status === 409) {
        editorialActionBusy = true;
        try {
          await renderEditor(host);
          editorialActionNeedsRefresh = false;
          editorialActionBusy = false;
          setEditorialActionButtonsDisabled(false);
          status("La revisión cambió. El historial se actualizó; revisa la publicación antes de volver a actuar.", "bad");
        } catch (refreshError) {
          editorialActionBusy = false;
          requireEditorialRefresh(host, actions, "La revisión cambió y no se pudo actualizar el historial. No repitas la acción.");
        }
        return;
      }
      const uncertain = controller.signal.aborted || error.name === "AbortError" || !Number.isInteger(error.status) || error.status >= 500;
      if (uncertain) {
        requireEditorialRefresh(host, actions, "La respuesta de la publicación es incierta. No se repitió la solicitud; actualiza el historial antes de intentar otra acción.");
      } else {
        status("La acción no se registró: " + error.message, "bad");
        setEditorialActionButtonsDisabled(false);
      }
      return;
    }

    if (!Number.isSafeInteger(changed?.expectedRevision) || changed.expectedRevision <= expectedRevision
      || isEvidenceAction && (!changed.publication || action === "hold" && changed.publication.reviewHold !== true)) {
      requireEditorialRefresh(host, actions, "La respuesta no confirmó el nuevo estado. No repitas la solicitud; actualiza el historial.");
      return;
    }
    editorialRevision = changed.expectedRevision;
    editorialActionBusy = false;
    editorialActionController = null;
    cancel.remove();
    const message = action === "withdraw" ? "Publicación retirada y acción registrada en el historial."
      : action === "publish" ? "Publicación aprobada y visible para sus audiencias."
        : action === "review" ? "Revisión registrada. Publicar requiere una acción separada."
          : action === "hold" ? "Retención para revisión registrada. No se libera al restablecer la fuente ni se republica; para volver a publicar se requiere un nuevo borrador y decisiones explícitas."
            : `Evaluación puntual registrada: ${assessmentOutcomeLabel(changed.publication?.lastAssessment?.outcome)}. No es monitoreo continuo ni publica o retira automáticamente.`;
    status(message);
    try {
      await renderEditor(host);
      status(message);
    } catch (error) {
      requireEditorialRefresh(host, actions, "La acción quedó registrada, pero no se pudo recargar el historial. No repitas la acción: actualízalo antes de continuar.");
    }
  } finally {
    editorialActionBusy = false;
    if (editorialActionController === controller) editorialActionController = null;
    cancel.remove();
    if (!editorialActionNeedsRefresh) setEditorialActionButtonsDisabled(false);
  }
}
let editorialSession;
function openEditorialAudit() {
  const query = new URLSearchParams(location.search);
  if (query.has("publicationImpact") || query.has("assessment")) {
    const publication = query.get("publicationImpact");
    const assessment = query.get("assessment");
    const record = publication && document.getElementById("publication-record-" + publication);
    const item = record && assessment && [...record.querySelectorAll("[data-editorial-assessment-id]")]
      .find(row => row.dataset.editorialAssessmentId === assessment
        && row.dataset.editorialAssessmentPublicationId === publication);
    if (!item) {
      status("La evaluación editorial solicitada no está disponible en el historial acotado.", "bad");
      return;
    }
    item.closest("details").open = true;
    item.classList.add("operation-audit-target");
    item.tabIndex = -1;
    item.focus();
    status("Se abrió la evaluación editorial exacta registrada para esta publicación.");
    return;
  }
  if (!query.has("publicationAudit") && !query.has("revision")) return;
  const publication = query.get("publicationAudit");
  const revision = query.get("revision");
  const record = document.getElementById("publication-record-" + publication);
  const item = record && [...record.querySelectorAll("[data-editorial-audit-revision]")]
    .find(row => row.dataset.editorialAuditRevision === revision);
  if (!item) {
    status("El registro editorial solicitado no está disponible.", "bad");
    return;
  }
  item.closest("details").open = true;
  item.classList.add("operation-audit-target");
  item.tabIndex = -1;
  item.focus();
  status("Registro editorial de la revisión " + revision + ".");
}

async function startEditorial() {
  try {
    editorialSession = await editorialApi("/session"); editorialMode = editorialSession.mode;
    if (editorialMode === "editor") {
      for (const link of document.querySelectorAll("[data-editorial-admin-link]")) link.hidden = false;
      document.getElementById("editor-view").hidden = false; document.getElementById("reader-view").hidden = true;
      document.getElementById("editorial-mode-label").textContent = "Modo de edición";
      document.getElementById("editorial-title").textContent = "Revisión y publicación";
      document.getElementById("editorial-intro").textContent = "Prepara un borrador, registra la revisión y publica o retira mediante acciones separadas.";
      await renderEditor(document.getElementById("editor-view"));
      status("Modo de edición habilitado por el servicio anfitrión.");
      openEditorialAudit();
    } else if (["audience-a", "audience-b", "reader"].includes(editorialMode)) {
      document.getElementById("reader-view").hidden = false;
      await renderReader(document.getElementById("reader-view"));
    } else throw new Error("El servicio no habilitó una vista editorial conocida.");
  } catch (error) {
    document.getElementById("reader-view").hidden = false;
    document.getElementById("editor-view").hidden = true;
    status("Las publicaciones no están disponibles en este espacio: " + error.message, "bad");
  }
}
document.addEventListener("DOMContentLoaded", startEditorial);
