"use strict";

const explorationDecisions = {
  candidate: { Supported: "Apoyada por la evidencia", Rejected: "Descartada", NeedsEvidence: "Falta evidencia" },
  openQuestion: { Resolved: "Resuelta", Open: "Sigue abierta", NeedsEvidence: "Falta evidencia" }
};
const decisionAnalysisStates = {
  current: "Análisis vigente",
  "historical-inventory": "Inventario sustituido",
  "historical-profile": "Perfil sustituido",
  "historical-result": "Recorrido sustituido"
};

function isManagedExploration(params) {
  return /^[a-z0-9][a-z0-9_-]{0,63}$/.test(params.source ?? "");
}

function explorationEndpoint(params, revision, suffix) {
  return codeApiUrl("/revisions/" + encodeURIComponent(revision.id) + "/exploration" + suffix, params);
}

async function renderExplorationPreparation(card, params, revision, signal) {
  const preparation = await api(explorationEndpoint(params, revision, "/preparation"), { signal });
  if (signal.aborted) return;
  if (preparation.snapshotId !== revision.id) throw new Error("La preparación pertenece a otra revisión.");
  if (!preparation.canRun) {
    if (preparation.reason) card.append(element("p", preparation.reason, "muted compact"));
    return;
  }
  const panel = element("details", null, "code-discovery-preparation");
  panel.append(element("summary", "Preparar o continuar exploración"));
  const form = element("form", null, "code-discovery-review-form");
  const schema = element("fieldset");
  const roots = element("fieldset");
  schema.append(element("legend", "Esquema de datos"));
  roots.append(element("legend", "Unidades desde las que se explorará"));
  const schemas = await createExplorationSelector(schema, params, revision, preparation.generation, "schemas", 32, signal);
  if (signal.aborted) return;
  const entries = await createExplorationSelector(roots, params, revision, preparation.generation, "roots", 1000, signal);
  if (signal.aborted) return;
  const options = element("fieldset"); options.append(element("legend", "Dirección y presupuesto del recorrido"));
  const direction = element("select");
  for (const [value,label] of [["both","Ambas direcciones"],["incoming","Dependencias entrantes"],["outgoing","Dependencias salientes"]]) {
    const option = element("option", label); option.value = value; direction.append(option);
  }
  direction.value = "both";
  const pipelineBudget = element("input"), explorationBudget = element("input");
  for (const [input,label] of [[pipelineBudget,"Tareas por etapa"],[explorationBudget,"Tareas de exploración"]]) {
    input.type="number"; input.min="1"; input.max="100"; input.value="25";
    const box=element("label", label); box.append(input); options.append(box);
  }
  const directionBox=element("label","Dirección"); directionBox.append(direction); options.append(directionBox);
  const submit = element("button", "Iniciar exploración");
  submit.type = "submit";
  const message = element("p", "", "muted compact");
  message.setAttribute("role", "status");
  form.append(schema, roots, options, submit, message);
  panel.append(form);
  card.append(panel);
  if (preparation.reason) message.textContent = preparation.reason;
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (submit.disabled || signal.aborted) return;
    if (schemas.busy() || entries.busy()) { message.textContent="Espera la lectura del catálogo."; return; }
    const schemaUnitPaths = schemas.values();
    const rootPaths = entries.values();
    const maxTasksPerPipeline=Number(pipelineBudget.value), maxExplorationTasks=Number(explorationBudget.value);
    if (![maxTasksPerPipeline,maxExplorationTasks].every(n=>Number.isInteger(n)&&n>=1&&n<=100)) {
      message.textContent="Los presupuestos deben ser enteros de 1 a 100 tareas."; return;
    }
    if (!schemaUnitPaths.length || !rootPaths.length) {
      message.textContent = "Selecciona el esquema y al menos una unidad.";
      return;
    }
    schemas.setLocked(true); entries.setLocked(true);
    for (const control of form.elements) control.disabled = true;
    form.setAttribute("aria-busy", "true");
    message.textContent = "Procesando las tareas pendientes del recorrido…";
    try {
      const url = explorationEndpoint(params, revision, "/run") + "?configuration=" + preparation.configurationRevision;
      const result = await api(url, { method: "POST", signal, headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ snapshotId: revision.id, generation: preparation.generation, schemaUnitPaths, roots: rootPaths, direction:direction.value, maxTasksPerPipeline, maxExplorationTasks }) });
      if (signal.aborted) return;
      if (result.snapshotId !== revision.id || result.generation !== preparation.generation)
        throw new Error("El recorrido devuelto pertenece a otra revisión.");
      const completed = result.results?.find(item => item.complete);
      if (completed) {
        location.hash = codeRoute({ ...params, explorationResult: completed.id, explorationNode: undefined });
        return;
      }
      const partial = result.results?.[0];
      if (partial) {
        message.textContent = "El recorrido quedó parcial. Puedes consultar sus preguntas y fronteras.";
        message.append(codeButton("Abrir recorrido parcial", () => {
          location.hash = codeRoute({ ...params, explorationResult: partial.id, explorationNode: undefined });
        }, false));
      } else {
        message.textContent = result.reason ?? "Quedaron tareas pendientes. Puedes continuar con la misma selección.";
        submit.textContent = "Continuar exploración";
      }
    } catch (error) {
      if (!signal.aborted) message.textContent = error.message;
    } finally {
      if (!signal.aborted) {
        form.removeAttribute("aria-busy");
        for (const control of form.elements) control.disabled = false;
        schemas.setLocked(false); entries.setLocked(false);
      }
    }
  });
}

function renderDecisionEvents(host, events, params, snapshotId, signal, exportHref) {
  host.replaceChildren();
  if (!events.length) {
    host.append(element("p", "Sin decisiones registradas.", "muted compact"));
    return;
  }
  const list = element("ol", null, "code-decision-history");
  for (const entry of [...events].reverse()) {
    const item = element("li");
    const label = explorationDecisions[entry.targetType]?.[entry.outcome] ?? entry.outcome;
    item.append(element("strong", label),
      element("p", `Decisión ${entry.revision} · Configuración ${entry.catalogRevision} · ${entry.declaredAuthor} · ${new Date(entry.atUtc).toLocaleString("es-MX")}`, "muted compact"),
      element("p", entry.reason, "compact"));
    if (entry.evidenceIds?.length) {
      const links = element("div", null, "code-actions");
      entry.evidenceIds.forEach((id, index) => links.append(codeButton("Abrir evidencia " + (index + 1),
        () => codeOpenEvidence({ resultId: snapshotId, id }, params, signal), false)));
      item.append(links);
    }
    list.append(item);
  }
  host.append(list);
  if (exportHref) {
    const download = element("a", "Descargar registro de decisiones", "button secondary");
    download.href = exportHref;
    host.append(download);
  }
}

async function renderSourceDecisionHistory(card, params, revision, signal) {
  const offset = Number(params.historyOffset ?? 0);
  const query = new URLSearchParams({ offset, take: 50 });
  if (params.historyView) query.set("viewToken", params.historyView);
  const href = explorationEndpoint(params, revision, "/source-history") + "?" + query;
  const response = await api(href, { signal });
  if (signal.aborted) return;
  if (response.catalogId !== params.source || response.snapshotId !== revision.id)
    throw new Error("El historial pertenece a otra fuente o revisión.");
  const page = response.page;
  const panel = element("div", null, "code-source-decision-history code-discovery-results");
  if (page.reset) panel.append(element("p", "Cambió el historial. Se volvió al primer tramo.", "badge warning"));
  if (page.items.length) panel.append(element("p", `Decisiones ${page.offset + 1}–${page.offset + page.items.length}`, "muted compact"));
  else panel.append(element("p", "No hay decisiones en este tramo.", "muted compact"));
  const currentView = { ...params, historyView: page.viewToken, historyOffset: page.offset || undefined };
  for (const entry of page.items) {
    const row = element("article", null, "code-discovery-candidate");
    const outcome = explorationDecisions[entry.targetType]?.[entry.outcome] ?? entry.outcome;
    row.append(element("h4", entry.targetLabel), element("p",
      `${entry.targetType === "candidate" ? "Hipótesis" : "Pregunta"} · ${outcome} · ${entry.declaredAuthor} · ${new Date(entry.atUtc).toLocaleString("es-MX")}`,
      "muted compact"), badge(decisionAnalysisStates[entry.analysisStatus], entry.analysisStatus === "current" ? "good" : "warning"),
    element("p", `Perfil productor ${entry.producerProfileName} (${entry.profileId.slice(0, 12)}) · Generación ${entry.generation}`, "compact muted"),
    element("p", `Revisión ${entry.snapshotId.slice(0, 12)} · Decisión ${entry.latestRevision}`, "compact muted"),
    element("p", entry.reason, "compact"));
    row.append(codeLink("Abrir historial de la decisión", { ...currentView, revision: entry.snapshotId, historySnapshot: revision.id,
      explorationResult: entry.resultId, reviewTargetType: entry.targetType,
      reviewTargetId: entry.targetId, historyOnly: "1" }));
    panel.append(row);
  }
  const pages = element("div", null, "code-actions");
  if (page.offset > 0) pages.append(codeLink("Tramo anterior", { ...currentView, historyOffset: Math.max(0, page.offset - page.take) }));
  if (page.hasMore && page.nextOffset !== null)
    pages.append(codeLink("Siguiente tramo", { ...currentView, historyOffset: page.nextOffset }));
  card.append(panel, pages);
}

async function renderHistoricalDecisionDetail(card, params, revision, signal) {
  if (!isManagedExploration(params) || !params.reviewTargetType || !params.reviewTargetId || !params.explorationResult)
    throw new Error("Falta el ámbito exacto de la decisión histórica.");
  const endpoint = explorationEndpoint(params, revision, "/" + encodeURIComponent(params.explorationResult) + "/decisions");
  const query = new URLSearchParams({ targetType: params.reviewTargetType, targetId: params.reviewTargetId });
  const detail = await api(endpoint + "?" + query, { signal });
  if (signal.aborted) return;
  if (detail.overview.catalogId !== params.source || detail.overview.snapshotId !== revision.id
    || detail.overview.resultId !== params.explorationResult || detail.history?.targetType !== params.reviewTargetType
    || detail.history.targetId !== params.reviewTargetId)
    throw new Error("El detalle devuelto no coincide con la revisión y el elemento solicitados.");
  const events = detail.history.events;
  if (events.length) {
    const { producerProfileName, profileId, generation, snapshotId, resultId, analysisStatus } = detail.overview;
    card.append(element("p", events.at(-1).targetLabel, "compact"),
      badge(decisionAnalysisStates[analysisStatus], analysisStatus === "current" ? "good" : "warning"),
      element("p", `Perfil productor ${producerProfileName} · Generación ${generation}`, "compact"));
    const identifiers = element("details", null, "code-decision-archive");
    const values = element("dl", null, "code-discovery-aspects");
    for (const [label, value] of [["Huella del perfil productor", profileId], ["Revisión de inventario", snapshotId],
      ["Resultado de exploración", resultId], ["Elemento", params.reviewTargetId]])
      values.append(element("dt", label), element("dd", value));
    identifiers.append(element("summary", "Identificadores de procedencia"), values);
    card.append(identifiers);
  }
  const history = element("div");
  renderDecisionEvents(history, events, params, revision.id, signal, endpoint + "/export");
  card.append(history, codeLink("Volver al historial de la fuente", { ...params, revision: params.historySnapshot ?? revision.id,
    explorationResult: undefined, reviewTargetType: undefined, reviewTargetId: undefined,
    historyOnly: undefined, historySnapshot: undefined, sourceHistory: "1" }));
}

async function attachExplorationDecisions(card, params, revision, report, signal) {
  if (!isManagedExploration(params)) return null;
  const endpoint = explorationEndpoint(params, revision, "/" + encodeURIComponent(report.resultId) + "/decisions");
  const view = await api(endpoint, { signal });
  if (signal.aborted) return null;
  if (view.overview.resultId !== report.resultId || view.overview.snapshotId !== revision.id)
    throw new Error("Las decisiones pertenecen a otro expediente.");
  const entries = new Map(view.overview.decisions.map(item => [item.targetType + ":" + item.targetId, item]));
  const panel = element("section", null, "code-decision-panel");
  panel.hidden = true;
  const heading = element("h3");
  heading.tabIndex = -1;
  const messages = element("p", "", "muted compact");
  messages.setAttribute("role", "status");
  const editor = element("div");
  const history = element("div");
  panel.append(heading, messages, editor, history);
  card.append(panel);
  let opened = 0;

  async function open(type, id, label, citations, updateBadge) {
    const sequence = ++opened;
    panel.hidden = false;
    heading.textContent = label;
    heading.focus();
    panel.scrollIntoView({ block: "start" });
    editor.replaceChildren();
    history.replaceChildren();
    messages.textContent = "Cargando historial…";
    const key = type + ":" + id;
    try {
      const detail = await api(endpoint + "?" + new URLSearchParams({ targetType: type, targetId: id }), { signal });
      if (signal.aborted || sequence !== opened) return;
      if (detail.overview.resultId !== report.resultId || detail.history.targetId !== id || detail.history.targetType !== type)
        throw new Error("La respuesta pertenece a otra revisión o elemento.");
      const events = detail.history.events;
      const latest = events.at(-1);
      if (latest) entries.set(key, latest);
      updateBadge();
      renderDecisionEvents(history, events, params, revision.id, signal, endpoint + "/export");
      messages.textContent = detail.canWrite ? "Autoría declarada en este espacio local." : "Historial de solo lectura.";
      if (detail.canWrite) renderEditor(detail, events);
    } catch (error) {
      if (!signal.aborted && sequence === opened) messages.textContent = error.message;
    }

    function renderEditor(detail, events) {
      const form = element("form", null, "code-discovery-review-form");
      const field = (text, tag, name, maxLength) => {
        const labelElement = element("label", text, "code-field");
        const input = element(tag);
        input.name = name;
        input.required = true;
        if (maxLength) input.maxLength = maxLength;
        labelElement.append(input);
        form.append(labelElement);
        return input;
      };
      const outcome = field("Decisión", "select", "outcome");
      outcome.append(option("", "Seleccionar decisión"));
      for (const [value, text] of Object.entries(explorationDecisions[type])) outcome.append(option(value, text));
      const author = field("Autor declarado", "input", "declaredAuthor", 120);
      author.autocomplete = "off";
      const reason = field("Motivo", "textarea", "reason", 2000);
      reason.rows = 3;
      const evidence = element("fieldset");
      evidence.append(element("legend", "Citas que respaldan la decisión"));
      const options = citations.map(citation => {
        const labelElement = element("label", null, "check-label");
        const input = element("input");
        input.type = "checkbox";
        input.value = citation.evidenceId;
        labelElement.append(input, document.createTextNode(` ${citation.unitPath} · byte ${citation.location.byteOffset}`));
        evidence.append(labelElement);
        if (params.reviewTargetId) evidence.append(codeButton("Abrir evidencia en el original", () =>
          codeOpenEvidence({ resultId: revision.id, id: citation.evidenceId }, params, signal), false));
        return input;
      });
      if (!options.length) evidence.append(element("p", "Este elemento carece de citas físicas disponibles en el expediente.", "muted compact"));
      form.append(evidence);
      const save = element("button", "Guardar decisión técnica");
      save.type = "submit";
      form.append(save);
      editor.replaceChildren(form);
      let previousBody = "";
      let operationId;
      form.addEventListener("submit", async event => {
        event.preventDefault();
        if (signal.aborted || sequence !== opened || save.disabled) return;
        const evidenceIds = options.filter(input => input.checked).map(input => input.value);
        if (evidenceIds.length > 100) {
          messages.textContent = "Selecciona como máximo 100 citas.";
          return;
        }
        if ((outcome.value === "Supported" || outcome.value === "Resolved") && !evidenceIds.length) {
          messages.textContent = "Selecciona al menos una cita que respalde la decisión.";
          return;
        }
        const body = { expectedRevision: detail.history.revision, catalogId: params.source, catalogRevision: detail.configurationRevision,
          sourceId: report.sourceId, snapshotId: revision.id, profileId: report.profileId, generation: report.generation,
          resultId: report.resultId, targetType: type, targetId: id, outcome: outcome.value, reason: reason.value.trim(),
          declaredAuthor: author.value.trim(), evidenceIds };
        const canonical = JSON.stringify(body);
        if (canonical !== previousBody) operationId = crypto.randomUUID();
        previousBody = canonical;
        for (const control of form.elements) control.disabled = true;
        messages.textContent = "Guardando la decisión…";
        let reopen = false;
        try {
          const result = await api(endpoint + "?configuration=" + detail.configurationRevision, { method: "POST", signal,
            headers: { "Content-Type": "application/json" }, body: JSON.stringify({ ...body, operationId }) });
          if (signal.aborted || sequence !== opened) return;
          const entry = result.event;
          if (entry.targetId !== id || entry.targetType !== type || entry.snapshotId !== revision.id || entry.operationId !== operationId)
            throw new Error("La decisión guardada pertenece a otro elemento.");
          if (result.revision !== entry.revision) {
            await open(type, id, label, citations, updateBadge);
            return;
          }
          entries.set(key, entry);
          updateBadge();
          if (!events.some(prior => prior.operationId === entry.operationId)) events.push(entry);
          detail.history.revision = entry.revision;
          renderDecisionEvents(history, events, params, revision.id, signal, endpoint + "/export");
          form.reset();
          messages.textContent = "Decisión técnica guardada. Disponible en el historial.";
          if (params.queueView) messages.append(" ", codeReviewQueueLink(params));
        } catch (error) {
          if (signal.aborted || sequence !== opened) return;
          reopen = error.status === 409;
          messages.textContent = reopen ? "La revisión cambió. Vuelve a abrir el elemento antes de guardar." : error.message;
        } finally {
          if (!signal.aborted && sequence === opened)
            for (const control of form.elements) control.disabled = reopen;
        }
      });
    }
  }

  return (type, id, label, citations) => {
    const controls = element("div", null, "code-actions");
    const status = badge("");
    const key = type + ":" + id;
    const update = () => { status.textContent = explorationDecisions[type][entries.get(key)?.outcome] ?? "Sin revisar"; };
    update();
    controls.append(status);
    if (view.canWrite || entries.has(key)) controls.append(codeButton(view.canWrite ? "Revisar" : "Ver decisión",
      () => open(type, id, label, citations, update), false));
    if (type === params.reviewTargetType && id === params.reviewTargetId && (view.canWrite || entries.has(key)))
      queueMicrotask(() => { if (!signal.aborted) void open(type, id, label, citations, update); });
    return controls;
  };
}

async function renderExplorationDecisionArchive(card, params, revision, signal) {
  const archive = await api(explorationEndpoint(params, revision, "/decision-catalog"), { signal });
  if (signal.aborted) return;
  if (archive.snapshotId !== revision.id) throw new Error("El historial pertenece a otra revisión.");
  const pinnedIndex = archive.items.findIndex(entry => entry.resultId === params.explorationResult
    && entry.targetType === params.followUpType && entry.targetId === params.followUpTarget);
  if (params.followUpTarget && pinnedIndex < 0)
    card.append(element("p", "La decisión fijada no está disponible en esta revisión.", "badge warning"));
  if (!archive.items.length) return;
  const panel = element("details", null, "code-decision-archive");
  panel.open = !revision.current || pinnedIndex >= 0;
  panel.append(element("summary", "Decisiones guardadas de esta revisión"));
  const selector = element("select");
  const label = element("label", "Elemento revisado", "code-field");
  selector.append(option("", "Seleccionar elemento"));
  for (const [index, entry] of archive.items.entries()) {
    const type = entry.targetType === "candidate" ? "Hipótesis" : "Pregunta";
    const outcome = explorationDecisions[entry.targetType][entry.outcome];
    selector.append(option(String(index), `${type} · ${entry.targetLabel} · ${outcome} · recorrido ${entry.resultId.slice(0, 10)}`));
  }
  label.append(selector);
  const status = element("p", "", "muted compact");
  status.setAttribute("role", "status");
  const history = element("div");
  panel.append(label, status, history);
  card.append(panel);
  let selection = 0;
  async function showSelection() {
    const selected = ++selection;
    history.replaceChildren();
    status.textContent = "";
    if (selector.value === "") return;
    const entry = archive.items[Number(selector.value)];
    status.textContent = "Cargando historial…";
    try {
      const path = explorationEndpoint(params, revision, "/" + encodeURIComponent(entry.resultId) + "/decisions");
      const query = new URLSearchParams({ targetType: entry.targetType, targetId: entry.targetId });
      const view = await api(path + "?" + query, { signal });
      if (signal.aborted || selected !== selection) return;
      if (view.overview.snapshotId !== revision.id || view.overview.resultId !== entry.resultId
        || view.history.targetType !== entry.targetType || view.history.targetId !== entry.targetId)
        throw new Error("El historial devuelto corresponde a otro elemento.");
      status.textContent = `Activación ${entry.generation} · Perfil ${entry.profileId.slice(0, 12)}`;
      renderDecisionEvents(history, view.history.events, params, revision.id, signal, path + "/export");
    } catch (error) {
      if (!signal.aborted && selected === selection) status.textContent = error.message;
    }
  }
  selector.addEventListener("change", showSelection);
  if (pinnedIndex >= 0) {
    selector.value = String(pinnedIndex);
    await showSelection();
    if (!signal.aborted) panel.scrollIntoView({ block: "start" });
  }
}
