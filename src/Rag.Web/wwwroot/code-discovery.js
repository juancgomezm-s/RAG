"use strict";

function clearCodeDiscovery() {}

async function loadCodeDiscovery(container, params, revision, signal) {
  const card = element("section", null, "panel review-card code-discovery");
  if (params.sourceHistory === "1" && !params.reviewTargetId) {
    card.append(element("h2", "Historial de decisiones de esta fuente"));
    container.append(card);
    try {
      if (!isManagedExploration(params)) throw new Error("Selecciona una fuente administrada.");
      await renderSourceDecisionHistory(card, params, revision, signal);
    } catch (error) {
      if (!signal.aborted) card.append(element("p", error.message, "alert"));
    }
    return;
  }
  if (params.reviewTargetId) {
    card.append(element("h2", params.historyOnly === "1" ? "Historial de decisión"
      : params.reviewTargetType === "candidate" ? "Revisar hipótesis" : "Revisar pregunta"));
    container.append(card);
    if (params.historyOnly === "1") {
      try { await renderHistoricalDecisionDetail(card, params, revision, signal); }
      catch (error) { if (!signal.aborted) card.append(element("p", error.message, "alert")); }
      return;
    }
    try {
      await renderCodeDiscoveryReview(card, params, revision, { id: params.explorationResult }, signal);
    } catch (error) {
      if (!signal.aborted) card.append(element("p", error.message, "alert"));
    }
    return;
  }
  card.append(element("h2", "Exploración técnica"),
    element("p", "Preguntas abiertas, candidatos técnicos y citas del resultado seleccionado. La vista solo lee el estado de esta fuente y revisión."));
  container.append(card);
  const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(revision.id) + "/exploration", params);
  if (!endpoint) {
    card.append(element("p", "Faltan las revisiones fijadas para consultar este análisis.", "badge warning"));
    return;
  }
  try {
    const overview = await api(endpoint, { signal });
    if (signal.aborted) return;
    const metadata = element("p", `Perfil ${overview.snapshot.profileId} · generación ${overview.snapshot.generation}`,
      "compact muted");
    card.append(metadata);
    if (overview.snapshot.isPartial) card.append(element("p", "El inventario original es parcial.", "badge warning"));
    if (overview.snapshot.analysisCurrent === false) card.append(element("p",
      "Este análisis no coincide con la configuración vigente: " + (overview.snapshot.staleReason ?? "perfil o revisión distinta") + ".",
      "badge warning"));
    if (isManagedExploration(params)) {
      const current = overview.snapshot.current && overview.snapshot.analysisCurrent !== false;
      try {
        card.append(codeLink("Historial de decisiones de esta fuente", { source: params.source,
          revision: revision.id, sourceHistory: "1" }));
        await renderExplorationDecisionArchive(card, params, revision, signal);
        if (current) await renderExplorationPreparation(card, params, revision, signal);
      } catch (error) {
        if (!signal.aborted) card.append(element("p", error.message, "badge warning"));
      }
      if (signal.aborted || !current) return;
    }

    const allResults = (overview.plans ?? []).flatMap(plan => (plan.results ?? []).map(result => ({ plan, result })));
    const inputs = element("details", null, "code-discovery-inputs");
    inputs.append(element("summary", "Mapas compatibles de esta revisión"));
    const dynamic = overview.maps?.dynamic ?? [];
    const data = overview.maps?.data ?? [];
    inputs.append(element("p", "Mapas dinámicos vigentes: " + (dynamic.length ? dynamic.map(map => map.id).join(", ") : "ninguno") + ".", "compact"),
      element("p", "Mapas de datos vigentes: " + (data.length ? data.map(map => map.id).join(", ") : "ninguno") + ".", "compact"));
    card.append(inputs);

    if (!allResults.length) {
      card.append(element("p", "No hay recorridos de exploración vigentes para esta revisión.", "badge warning"));
      return;
    }
    const resultList = element("div", null, "code-discovery-results");
    resultList.append(element("h3", "Recorridos disponibles"));
    for (const { plan, result } of allResults) {
      const row = element("article", null, "code-discovery-result");
      row.append(element("strong", result.rootPath),
        element("p", `${result.visitedNodes} nodos visitados · ${result.candidateArcs} arcos candidatos · ${result.openQuestions} preguntas abiertas · ${result.frontier} fronteras`, "compact"),
        element("p", `Dirección ${plan.direction} · plan ${plan.id} · resultado ${result.id}`, "muted compact"));
      if (!result.complete) row.append(element("p", "Recorrido parcial; no se propondrán hipótesis desde este resultado.", "badge warning"));
      row.append(codeButton(params.explorationResult === result.id ? "Expediente seleccionado" : "Abrir expediente", () => {
        location.hash = codeRoute({ ...params, explorationResult: result.id,
          explorationNode: params.explorationResult === result.id ? params.explorationNode : undefined });
      }, false));
      resultList.append(row);
    }
    card.append(resultList);
    if (params.explorationResult) {
      const selected = allResults.find(row => row.result.id === params.explorationResult);
      if (!selected) {
        card.append(element("p", "El resultado fijado no pertenece a la revisión actual. No se reemplazó por otro recorrido.", "badge warning"));
        return;
      }
      await renderCodeDiscoveryReview(card, params, revision, selected.result, signal);
      if (!signal.aborted && isManagedExploration(params)
        && overview.snapshot.current === true && overview.snapshot.analysisCurrent === true) {
        await renderRuleCandidatePanel(card, params, revision, selected.result, signal, overview.snapshot);
      }
    }
  } catch (error) {
    if (!signal.aborted) card.append(element("p", error.message, "alert"));
  }
}

async function renderCodeDiscoveryReview(card, params, revision, result, signal) {
  const focused = Boolean(params.reviewTargetId);
  const query = focused ? "" : params.explorationQuery ?? "";
  const form = element("form", null, "code-discovery-filter code-actions");
  const label = element("label", "Filtrar candidatos y preguntas (ruta o texto)", "code-discovery-search");
  const input = element("input");
  input.type = "search";
  input.maxLength = 120;
  input.value = query;
  label.append(input);
  const search = codeButton("Filtrar", () => {
    location.hash = codeRoute({ ...params, explorationResult: result.id, explorationQuery: input.value.trim() });
  }, false);
  search.type = "button";
  form.append(label, search);
  if (!focused) card.append(form);
  const reviewUrl = codeApiUrl("/revisions/" + encodeURIComponent(revision.id) + "/exploration/"
    + encodeURIComponent(result.id) + "/review", params, { q: query, maxQuestions: 200, maxCandidates: 200, maxEvidenceReferences: 400,
      ...(isManagedExploration(params) ? { reviewable: true } : {}),
      ...(focused ? { focusedTargetType: params.reviewTargetType, focusedTargetId: params.reviewTargetId }
        : params.explorationNode ? { graphNode: params.explorationNode } : {}) });
  if (!reviewUrl) throw new Error("Faltan las revisiones fijadas para leer el expediente.");
  const report = await api(reviewUrl, { signal });
  if (signal.aborted) return;
  if (focused && (report.resultId !== result.id || report.snapshotId !== revision.id
    || (params.reviewTargetType === "candidate" ? report.candidates[0]?.key : report.openQuestions[0]?.id) !== params.reviewTargetId)) {
    card.append(element("p", "El elemento fijado ya no está disponible en este expediente.", "badge warning"));
    return;
  }
  const summary = element("section", null, "code-discovery-summary");
  summary.append(element("h3", "Expediente de descubrimiento"),
    element("p", `${report.openQuestions.length} preguntas · ${report.candidates.length} candidatos · ${report.citations.length} citas verificadas`, "compact"),
    element("p", `Fuente ${report.sourceId} · snapshot ${report.snapshotId} · perfil ${report.profileId}`, "muted compact"),
    element("p", report.scopeStatement, "muted compact"));
  if (!report.knownGraphWalkComplete) summary.append(element("p", "El grafo conocido no se recorrió por completo; la salida es parcial.", "badge warning"));
  if (!focused && !report.candidateDiscoveryAvailable) summary.append(element("p", "El recorrido no está completo: no se calcularon candidatos.", "badge warning"));
  else if (report.candidateDiscoveryAvailable && !report.candidateDiscoveryComplete) summary.append(element("p",
    "La propuesta quedó parcial por límites: " + (report.candidateStopReasons ?? []).join(", ")
      + ` · ${report.remainingBindings} bindings restantes.`, "badge warning"));
  if (report.questionsTruncated || report.evidenceTruncated || report.candidatesTruncated) summary.append(element("p",
    "La vista tiene topes explícitos. Reduce la consulta para ver el subconjunto restante.", "badge warning"));
  if ((report.unanchoredEvidenceReferences ?? []).length) summary.append(element("p",
    "IDs de evidencia conservados sin un ancla física de extracción compatible; no se muestran como citas directas: "
      + report.unanchoredEvidenceReferences.join(", "), "badge warning"));
  card.append(summary);

  if (!focused) {
    if (isManagedExploration(params) && (!report.objectRelations || !report.bufferFields))
      await renderExplorationAugmentation(card, report, params, signal);
    if (signal.aborted) return;
    renderObjectRelations(card, report, params, signal);
    renderBufferFields(card, report, params, signal);
  }

  if ((report.queryTerms ?? []).length) {
    summary.append(element("p", "Términos: " + report.queryTerms.join(" · "), "muted compact"));
    const facets = (report.searchFacets ?? []).map(facet => `${facet.value}: ${facet.count}`).join(" · ");
    summary.append(element("p", facets ? "Coincidencias por campo: " + facets : "Sin facetas para esta consulta.", "muted compact"));
  }
  const traceFor = (targetType, targetId) => (report.matchTraces ?? []).find(trace =>
    trace.targetType === targetType && trace.targetId === targetId);
  const traceView = (targetType, targetId) => {
    const trace = traceFor(targetType, targetId);
    if (!trace) return null;
    const details = trace.terms.map(term => `${term.term} → ${term.fields.join(", ")}`
      + (term.values?.length ? ` (${term.values.join("; ")})` : "")).join(" · ");
    return element("p", "Coincidencias: " + details, "muted compact");
  };

  const citations = report.citations ?? [];
  const citationPanel = (targetType, targetId) => citations.filter(citation =>
    (citation.uses ?? []).some(use => use.targetType === targetType && use.targetId === targetId));
  const citationView = (citation, targetType, targetId, aspect = null) => {
    const quote = element("blockquote", citation.text ?? "El original se cotejó, pero el perfil de codificación no permitió decodificar este rango.");
    const meta = element("p", `${citation.unitPath} · bytes ${citation.location.byteOffset}–${citation.location.byteOffset + citation.location.byteLength} · SHA-256 ${citation.rangeSha256}`, "muted compact");
    const open = codeButton("Abrir evidencia en el original", () =>
      codeOpenEvidence({ resultId: report.snapshotId, id: citation.evidenceId }, params, signal), false);
    const item = element("div", null, "code-discovery-citation");
    const linkedReferences = (citation.uses ?? []).filter(use => use.targetType === targetType && use.targetId === targetId
      && (targetType !== "candidate" || use.aspect === aspect));
    const referencedIds = [...new Set(linkedReferences.map(use => use.referencedEvidenceId).filter(Boolean))];
    item.append(meta, quote);
    if (referencedIds.length) item.append(element("p", "Referencias derivadas conservadas (no son citas físicas adicionales): " + referencedIds.join(", "), "muted compact"));
    item.append(open);
    return item;
  };
  let decisionControls;
  try {
    decisionControls = await attachExplorationDecisions(card, params, revision, report, signal);
  } catch (error) {
    if (!signal.aborted) summary.append(element("p", error.message, "badge warning"));
  }
  if (signal.aborted) return;

  const questionSection = element("section", null, "code-discovery-section");
  questionSection.append(element("h3", `Preguntas abiertas (${report.totalOpenQuestions})`));
  if (!report.openQuestions.length) questionSection.append(element("p", "No hay preguntas abiertas que coincidan con el filtro.", "compact"));
  for (const question of report.openQuestions) {
    const item = element("article", null, "code-discovery-question");
    item.id = "code-question-" + question.id;
    item.append(element("strong", question.code),
      element("p", [question.unitPath, question.nodeLabel].filter(Boolean).join(" · ") || "Ámbito del snapshot, sin nodo de código", "compact"));
    const questionTrace = traceView("openQuestion", question.id);
    if (questionTrace) item.append(questionTrace);
    if (decisionControls) item.append(decisionControls("openQuestion", question.id, question.code,
      citationPanel("openQuestion", question.id)));
    for (const citation of citationPanel("openQuestion", question.id)) item.append(citationView(citation, "openQuestion", question.id));
    if(question.code.startsWith("DATA_"))renderDiscoveryNominalSupport(item,report,{key:question.id,unitPath:question.unitPath},params,signal,true,"openQuestion");
    questionSection.append(item);
  }

  const graphSection = element("section", null, "code-discovery-section");
  const graphNodes = report.graphNodeItems ?? [];
  graphSection.append(element("h3", `Mapa técnico del expediente (${graphNodes.length} nodos · ${report.graphRelations.length} relaciones)`));
  graphSection.append(element("p", "Solo relaciones candidatas registradas en el grafo de esta revisión/snapshot. No representan llamadas ejecutadas ni reglas de negocio.", "muted compact"));
  if (report.graphTruncated) graphSection.append(element("p", `Vista acotada: ${report.graphNodes} nodos y ${report.graphCandidateEdges} relaciones en el grafo fijado.`, "badge warning"));
  if (!graphNodes.length) graphSection.append(element("p", "El expediente no contiene nodos de grafo para mostrar.", "compact"));
  else {
    const pickerLabel = element("label", "Seleccionar concepto técnico");
    const picker = element("select");
    picker.setAttribute("aria-label", "Seleccionar nodo del mapa técnico");
    for (const node of graphNodes) {
      const option = element("option", `${node.kind} · ${node.label} · ${node.unitPath}`);
      option.value = node.id;
      picker.append(option);
    }
    picker.value = report.selectedGraphNodeId;
    const selectNode = id => { location.hash = codeRoute({ ...params, explorationNode: id }); };
    pickerLabel.append(picker);
    const relationList = element("div", null, "code-discovery-relations");
    const renderRelations = () => {
      relationList.replaceChildren();
      const selectedNode = graphNodes.find(node => node.id === picker.value);
      if (!selectedNode) return;
      relationList.append(element("h4", `${selectedNode.kind} · ${selectedNode.label}`),
        element("p", selectedNode.unitPath, "muted compact"));
      const adjacent = report.graphRelations.filter(relation => relation.from === selectedNode.id || relation.to === selectedNode.id);
      if (!adjacent.length) relationList.append(element("p", "Sin relaciones entrantes o salientes en el grafo visible.", "compact"));
      for (const relation of adjacent) {
        const outgoing = relation.from === selectedNode.id;
        const otherId = outgoing ? relation.to : relation.from;
        const other = graphNodes.find(node => node.id === otherId);
        const article = element("article", null, "code-discovery-relation");
        article.append(element("strong", `${outgoing ? "Saliente" : "Entrante"} · ${relation.kind}`),
          element("p", `${outgoing ? "hacia" : "desde"} ${other?.kind ?? "nodo"} · ${other?.label ?? otherId} · ${other?.unitPath ?? ""}`, "compact"),
          element("p", `Relación candidata ${relation.id}; ${relation.evidenceIds.length} referencias de evidencia.`, "muted compact"));
        if (other && other.id !== selectedNode.id) article.append(codeButton("Explorar " + other.label, () => selectNode(other.id), false));
        for (const association of relation.associations ?? []) {
          const label = association.targetType === "candidate" ? "Hipótesis candidata" : "Pregunta abierta";
          const target = element("p", `${label} ${association.targetId}; asociación por identidad de evidencia (${association.evidenceIds.join(", ")}).`, "compact");
          const jump = codeButton("Ir al elemento", () => {
            const targetNode = document.getElementById((association.targetType === "candidate" ? "code-candidate-" : "code-question-") + association.targetId);
            targetNode?.scrollIntoView({ behavior: "smooth", block: "center" });
          }, false);
          target.append(jump);
          article.append(target);
        }
        const relationCitations = citationPanel("relation", relation.id);
        for (const citation of relationCitations) article.append(citationView(citation, "relation", relation.id));
        if (!relationCitations.length) article.append(element("p", report.evidenceTruncated
          ? "No se devolvió una cita física para esta relación. El expediente alcanzó su límite de citas."
          : "No se encontró una cita física verificable para esta relación.", "muted compact"));
        relationList.append(article);
      }
    };
    picker.addEventListener("change", () => selectNode(picker.value));
    graphSection.append(pickerLabel, relationList);
    renderRelations();
  }
  if (!focused) card.append(graphSection);
  if (!focused || params.reviewTargetType === "openQuestion") card.append(questionSection);

  const candidateSection = element("section", null, "code-discovery-section");
  candidateSection.append(element("h3", `Candidatos técnicos (${report.returnedCandidates} de ${report.totalMatchingCandidates})`));
  if (!report.candidates.length) candidateSection.append(element("p", report.candidateDiscoveryAvailable
    ? "No hay sugerencias de código que coincidan con el filtro." : "No se generan sugerencias desde recorridos incompletos.", "compact"));
  for (const candidate of report.candidates) {
    const item = element("article", null, "code-discovery-candidate");
    item.id = "code-candidate-" + candidate.key;
    item.append(element("h4", candidate.proposal.concept),
      element("p", `${candidate.role} · ${candidate.unitPath} · ${candidate.bindingStatus}`, "compact"),
      element("p", candidate.proposal.summary, "muted compact"));
    const candidateTrace = traceView("candidate", candidate.key);
    if (candidateTrace) item.append(candidateTrace);
    renderDiscoveryNominalSupport(item,report,candidate,params,signal,true);
    if (decisionControls) item.append(decisionControls("candidate", candidate.key, candidate.proposal.concept,
      citationPanel("candidate", candidate.key)));
    if (candidate.contextUnknown || candidate.contextTruncated) item.append(element("p",
      candidate.contextTruncated ? "El contexto de control está limitado." : "El contexto de control es desconocido.", "badge warning"));
    const aspects = element("dl", null, "code-discovery-aspects");
    for (const aspect of candidate.proposal.aspects ?? []) {
      aspects.append(element("dt", aspect.kind), element("dd", aspect.proposal ?? "Desconocido: no se asume una condición, excepción, alcance o vigencia."));
      for (const citation of citationPanel("candidate", candidate.key).filter(row =>
        row.uses.some(use => use.targetType === "candidate" && use.targetId === candidate.key && use.aspect === aspect.kind))) aspects.append(citationView(citation, "candidate", candidate.key, aspect.kind));
    }
    item.append(aspects);
    if (candidate.warnings?.length) item.append(element("p", "Advertencias: " + candidate.warnings.join(", "), "muted compact"));
    candidateSection.append(item);
  }
  if (!focused || params.reviewTargetType === "candidate") card.append(candidateSection);
}

function renderObjectRelations(container, report, params, signal) {
  const relations = report.objectRelations;
  if (!relations) return;
  const section = element("section", null, "code-discovery-section code-discovery-object-relations");
  section.setAttribute("data-object-relations", "true");
  section.append(element("h3", "Herencia declarada y llamadas SUPER"),
    element("p", "Unidad: " + (relations.rootPath ?? report.rootPath), "compact"),
    element("p", relations.scopeStatement, "muted compact"));
  if (!relations.complete) section.append(element("p", "El análisis de esta unidad es parcial.", "badge warning"));
  const declared = relations.class;
  if (declared) {
    const classCard = element("article", null, "code-discovery-candidate code-discovery-object-class");
    classCard.setAttribute("data-object-class", declared.name ?? "");
    classCard.append(element("strong", "Clase " + (declared.name ?? "desconocida")),
      element("p", declared.baseName ? "Hereda textualmente de " + declared.baseName : "Sin clase base declarada en la cabecera.", "compact"));
    const headerOpen = objectEvidenceButton("Abrir cabecera de clase", declared.headerEvidenceId,
      "class-header", report, params, signal);
    const classActions = element("div", null, "code-actions");
    if (headerOpen) classActions.append(headerOpen);
    if (declared.baseName) {
      const baseOpen = objectEvidenceButton("Abrir evidencia de clase base", declared.baseEvidenceId,
        "class-base", report, params, signal);
      if (baseOpen) classActions.append(baseOpen);
      const resolution = declared.resolution;
      if (resolution?.status === "Missing") {
        classCard.append(element("p", declared.baseName + " está ausente del inventario. La clase base queda sin resolver.", "badge warning"));
      } else if (resolution?.status === "QualifiedUniqueInventoryCandidate") {
        classCard.append(element("p", "Candidato del inventario: " + resolution.targetUnitPath, "muted compact"));
      } else {
        const descriptions = {
          SimpleUnresolved: "Nombre simple con resolución pendiente.",
          Ambiguous: "Hay varias clases candidatas en el inventario.",
          Self: "La cabecera apunta a la misma clase.",
          Cycle: "Las declaraciones candidatas forman un ciclo."
        };
        classCard.append(element("p", descriptions[resolution?.status] ?? "Clase base sin resolver.", "badge warning"));
      }
    }
    if (classActions.childElementCount) classCard.append(classActions);
    section.append(classCard);
  } else {
    section.append(element("p", "No hay una declaración de clase única para esta unidad.", "badge warning"));
  }

  const sites = relations.superSites ?? [];
  const list = element("div", null, "code-discovery-section code-discovery-object-sites");
  list.setAttribute("data-object-super-sites", "true");
  list.append(element("h4", `Llamadas SUPER explícitas (${sites.length})`));
  if (!sites.length) list.append(element("p", "No se extrajeron llamadas SUPER explícitas en esta unidad.", "compact"));
  sites.forEach((site, index) => {
    const item = element("article", null, "code-discovery-candidate code-discovery-object-site");
    item.setAttribute("data-object-super-site", String(index));
    item.append(element("strong", `SUPER:${site.methodName ?? "?"}`),
      element("p", "Método llamador: " + (site.callerName ?? site.callerRoutineId ?? "desconocido"), "compact"),
      element("p", "Despacho sin resolver", "muted compact"));
    const open = objectEvidenceButton("Abrir llamada SUPER", site.evidenceId,
      "super-site", report, params, signal);
    if (open) {
      open.setAttribute("data-object-super-site-index", String(index));
      item.append(open);
    }
    list.append(item);
  });
  section.append(list);
  container.append(section);
}

function objectEvidenceButton(label, evidenceId, kind, report, params, signal) {
  if (!evidenceId) return null;
  const button = codeButton(label, () => codeOpenEvidence({ resultId: report.snapshotId, id: evidenceId }, params, signal), false);
  button.setAttribute("data-object-evidence-open", kind);
  button.setAttribute("data-evidence-id", evidenceId);
  return button;
}

async function renderExplorationAugmentation(container, report, params, signal) {
  const section = element("div", null, "code-actions");
  const base = "/revisions/" + encodeURIComponent(report.snapshotId)
    + "/exploration/" + encodeURIComponent(report.resultId);
  try {
    const capability = await api(codeApiUrl(base + "/augmentation", params), { signal });
    if (signal.aborted || !capability.canRun || capability.snapshotId !== report.snapshotId
      || capability.resultId !== report.resultId || capability.graphId !== report.graphId
      || capability.generation !== report.generation) return;
    const status = element("p", "", "muted compact");
    status.setAttribute("role", "status");
    const prepare = codeButton("Preparar herencia y accesos a campos", async () => {
      if (prepare.disabled || signal.aborted) return;
      prepare.disabled = true;
      status.textContent = "Preparando los mapas del expediente…";
      try {
        const endpoint = codeApiUrl(base + "/augment", params, { configuration: capability.configurationRevision });
        const result = await api(endpoint, { method: "POST", signal, headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ snapshotId: report.snapshotId, graphId: report.graphId, generation: report.generation }) });
        if (signal.aborted) return;
        if (result.graphId !== report.graphId || result.resultId !== report.resultId)
          throw new Error("Los mapas devueltos pertenecen a otro expediente.");
        if (result.objectRelations?.resultId || result.bufferFields?.resultId) await loadCode();
        else status.textContent = result.reason ?? "Los mapas siguen pendientes.";
      } catch (error) {
        if (!signal.aborted) status.textContent = error.message;
      } finally {
        if (!signal.aborted) prepare.disabled = false;
      }
    }, true);
    prepare.dataset.explorationAugment = "true";
    section.append(prepare, status);
    container.append(section);
  } catch (error) {
    if (!signal.aborted) container.append(element("p", error.message, "badge warning"));
  }
}

function renderBufferFields(container, report, params, signal) {
  const fields = report.bufferFields;
  if (!fields || (fields.complete && !fields.accesses.length)) return;
  const section = element("section", null, "code-discovery-section");
  section.dataset.bufferFields = fields.id;
  section.append(element("h3", "Accesos BUFFER-FIELD y asignaciones"),
    element("p", fields.scopeStatement, "muted compact"));
  if (!fields.complete) section.append(element("p", "El análisis de esta unidad es parcial.", "badge warning"));
  const originalText = new Map(report.citations.map(citation => [citation.evidenceId, citation.text]));
  const roles = {
    access: "Abrir acceso",
    assignment: "Abrir asignación",
    read: "Abrir expresión de lectura",
    guard: "Abrir condición",
    lookup: "Abrir búsqueda",
    receiver: "Abrir receptor",
    receiverSource: "Abrir origen del receptor",
    candidateInclude: "Abrir referencia al include",
    candidateDeclaration: "Abrir declaración candidata",
    alternative: "Abrir rango relacionado"
  };
  const groups = new Map();
  for (const entry of fields.accesses) {
    const { access, anchors } = entry;
    let group = groups.get(access.routineId);
    if (!group) {
      group = element("div", null, "code-discovery-section");
      group.append(element("h4", access.routineName));
      groups.set(access.routineId, group);
      section.append(group);
    }
    const row = element("article", null, "code-discovery-candidate");
    row.dataset.bufferAccess = entry.id;
    row.dataset.operation = access.operation;
    row.dataset.field = access.fieldName;
    const operation = { Read: "Lectura", Write: "Escritura", ReadWrite: "Lectura y escritura" }[access.operation]
      ?? "Acceso de tipo desconocido";
    row.append(element("strong", operation + " · " + access.recordName + "." + access.fieldName));
    const condition = anchors.find(anchor => anchor.role === "guard");
    if (condition && originalText.get(condition.evidenceId)) {
      const branch = /Else/i.test(condition.kind) ? "Rama ELSE de " : "Condición textual: ";
      row.append(element("p", branch + originalText.get(condition.evidenceId), "compact"));
    }
    const expression = anchors.find(anchor => anchor.role === "read");
    if (access.operation === "Write" && expression && originalText.get(expression.evidenceId))
      row.append(element("p", "Expresión: " + originalText.get(expression.evidenceId), "compact"));
    const lookup = anchors.find(anchor => anchor.role === "lookup");
    if (lookup && originalText.get(lookup.evidenceId))
      row.append(element("p", "Búsqueda: " + originalText.get(lookup.evidenceId), "compact"));
    if (access.candidateBufferName)
      row.append(element("p", "Candidato del inventario: " + access.candidateBufferName, "compact"));
    const actions = element("div", null, "code-actions");
    const context = element("details");
    const supporting = element("div", null, "code-actions");
    context.append(element("summary", "Evidencias relacionadas"), supporting);
    for (const anchor of anchors) {
      const role = anchor.role.split(":")[0];
      const label = { ElseBranch: "Abrir rama ELSE", CandidateDeclaration: "Abrir tabla temporal declarada" }[anchor.kind]
        ?? roles[role] ?? "Abrir evidencia";
      const button = codeButton(label, () =>
        codeOpenEvidence({ resultId: report.snapshotId, id: anchor.evidenceId }, params, signal), false);
      button.dataset.bufferEvidenceRole = anchor.role;
      button.dataset.evidenceId = anchor.evidenceId;
      (role === "access" ? actions : supporting).append(button);
    }
    row.append(actions);
    if (supporting.childElementCount) row.append(context);
    group.append(row);
  }
  container.append(section);
}

function renderDiscoveryNominalSupport(host,review,candidate,params,signal,typed=false,targetType="candidate"){
 const output=element("div");let busy=false;
 const button=codeButton("Consultar apoyo nominal de este candidato",async()=>{
  if(busy||signal.aborted)return;busy=true;button.disabled=true;output.replaceChildren();
  try{
   const url=codeApiUrl("/revisions/"+encodeURIComponent(review.snapshotId)+"/exploration/"+encodeURIComponent(review.resultId)+(typed?"/typed-nominal-support":"/nominal-support"),params,typed?{targetType,targetId:candidate.key,expectedDataMapId:review.dataMapId}:{candidateKey:candidate.key,expectedDataMapId:review.dataMapId});
   const r=await api(url,{signal});if(signal.aborted)return;
   if(r.version!==(typed?"code-discovery-nominal-support/2":"code-discovery-nominal-support/1")||(typed&&(r.targetType!==targetType||r.targetId!==candidate.key))||r.resultId!==review.resultId||r.dataMapId!==review.dataMapId||r.graphId!==review.graphId||r.snapshotId!==review.snapshotId||r.profileId!==review.profileId||r.generation!==review.generation||(targetType==="candidate"?r.candidateKey!==candidate.key:r.candidateKey!=="")||(targetType==="candidate"&&(r.bindingId!==candidate.bindingId||r.unitResultId!==candidate.dataResultId))||r.unitPath!==candidate.unitPath||(targetType==="candidate"&&r.dataBindingStatus!==candidate.bindingStatus)||r.effectiveBindingVerified!==false||r.runtimeVerified!==false||!Array.isArray(r.blockReasons)||r.complete!==(r.blockReasons.length===0))throw Error("Apoyo nominal ajeno, obsoleto o con certeza incompatible.");
   output.append(element("p","Apoyo de solo lectura bajo perfil declarado, no verificado efectivo. No modifica decisiones ni confirma binding o ejecucion.","badge warning"));
   if(!r.complete){output.append(element("p",r.blockReasons.join("; ")));return;}
   if((!r.reference&&!r.typedReference)||(r.reference&&r.reference.accessId!==r.accessId)||!r.expanded||r.expanded.snapshotId!==r.snapshotId||r.expanded.profileId!==r.profileId||r.expanded.generation!==r.generation||r.expanded.includeMapId!==r.includeMapId||r.expanded.rootPath!==r.unitPath||r.expanded.symbolsResolved!==false||r.expanded.runtimeVerified!==false||r.expanded.effectiveExpansionVerified!==false)throw Error("Referencia nominal incompatible.");
   if(r.typedReference){
    const t=r.typedReference;const owner=r.expanded.scopes.find(s=>s.id===t.scopeId);const table=t.tableDeclarationId?r.expanded.typedDeclarations.find(d=>d.declaration.id===t.tableDeclarationId):null;const field=t.fieldDeclarationId?r.expanded.typedDeclarations.find(d=>d.declaration.id===t.fieldDeclarationId):null;
    if(!owner||!owner.parentId||!Array.isArray(t.origins)||!t.origins.length||t.origins.some(o=>o.sourceUnitPath!==r.unitPath||o.sourceSha256!==r.sourceSha256)||t.tableDeclarationId&&(!table||table.declaration.kind!=="TempTable"||table.scopeId!==owner.parentId)||t.fieldDeclarationId&&(!field||field.declaration.kind!=="Field"||field.declaration.parentId!==t.tableDeclarationId||field.scopeId!==owner.parentId))throw Error("Propiedad tipada incompatible.");
    output.append(element("p",t.name+": "+t.status),element("p","Vetos persistidos: "+t.dataContextReasons.join("; ")));
    for(const origin of t.origins.slice(0,5))if(origin.sourceEvidenceId)output.append(codeButton("Abrir acceso tipado",()=>codeOpenEvidence({resultId:review.snapshotId,id:origin.sourceEvidenceId},params,signal),false));
    if(t.candidateDeclarationIds.length>20)output.append(element("p","Vista limitada a 20 candidatos; ninguno confirma binding."));
    for(const id of t.candidateDeclarationIds.slice(0,20)){const d=r.expanded.typedDeclarations.find(d=>d.declaration.id===id);if(!d)throw Error("Declaracion tipada ajena.");output.append(element("p","Candidato tipado, no binding: "+d.declaration.name));for(const o of d.origins.slice(0,5))if(o.sourceEvidenceId)output.append(codeButton("Abrir declaracion tipada",()=>codeOpenEvidence({resultId:review.snapshotId,id:o.sourceEvidenceId},params,signal),false));}return;
   }
   output.append(element("p",r.reference.name+": "+r.reference.status),element("p",r.reference.reasons.join("; ")));
   output.append(codeButton("Abrir uso nominal",()=>codeOpenEvidence({resultId:review.snapshotId,id:r.reference.accessEvidenceId},params,signal),false));
   for(const id of r.reference.candidateDeclarationIds.slice(0,20)){
    const d=r.expanded.declarations.find(d=>d.declaration.id===id);if(!d)throw Error("Declaracion candidata ausente.");
    output.append(element("p","Declaracion candidata, no vinculada: "+d.declaration.name));
    for(const evidenceId of [...new Set(d.origins.filter(o=>o.sourceUnitPath&&o.sourceEvidenceId).map(o=>o.sourceEvidenceId))].slice(0,5))output.append(codeButton("Abrir declaracion candidata",()=>codeOpenEvidence({resultId:review.snapshotId,id:evidenceId},params,signal),false));
   }
  }catch(e){if(!signal.aborted){output.replaceChildren(element("p",e.message,"badge warning"));}}finally{busy=false;if(!signal.aborted)button.disabled=false;}
 },false);host.append(button,output);
}
