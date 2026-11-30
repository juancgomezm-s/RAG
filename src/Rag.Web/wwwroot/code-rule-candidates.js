"use strict";

const ruleCandidateDefaults = Object.freeze({
  maxBindings: 20000,
  maxCandidates: 1000,
  maxEvidenceReferences: 20000,
  maxParents: 128
});
const memberAssignmentDefaults = Object.freeze({
  maxStatements: 10000,
  maxAssignments: 10000,
  maxMapAssignments: 100000
});
const ruleCandidateDisplayLimit = 100;
const ruleDeclarationDisplayLimit = 100;

async function renderRuleCandidatePanel(container, params, revision, result, signal, snapshot) {
  const panel = element("details", null, "code-rule-candidate-panel code-discovery-section");
  panel.open = params.extractive === "1";
  const summary = element("summary", "Candidatos de regla F2 y preparación de hipótesis");
  const status = element("p", "El reporte se consulta solo cuando lo solicitas.", "compact muted");
  status.setAttribute("role", "status");
  status.setAttribute("aria-live", "polite");
  const note = element("p", "Reporte técnico local con citas y límites explícitos. Las propuestas no son políticas aprobadas; preparar solo crea un plan pendiente y no lo ejecuta ni acepta.", "compact");
  const toolbar = element("div", null, "code-rule-candidate-toolbar");
  const output = element("div", null, "code-rule-candidate-output");
  const loadButton = codeButton("Consultar candidatos", () => void loadReport(), false);
  loadButton.id = "rule-candidates-load";
  const assignmentPanel = element("details", null, "code-discovery-inputs code-member-assignment-panel");
  assignmentPanel.append(element("summary", "Asignaciones a miembros: mapas y extracción explícita"),
    element("p", "Extrae sobre una copia administrada y un mapa de control vigente. Preparar y ejecutar son acciones separadas; ninguna hipótesis se ejecuta o acepta.", "compact muted"));
  const assignmentToolbar = element("div", null, "code-rule-candidate-toolbar");
  const mapsButton = codeButton("Consultar mapas de control y asignaciones", () => void loadAssignmentCatalog(), false);
  mapsButton.id = "member-assignment-maps-load";
  const assignmentStatus = element("p", "El catálogo se consulta solo cuando lo solicitas.", "compact muted");
  assignmentStatus.setAttribute("role", "status");
  assignmentStatus.setAttribute("aria-live", "polite");
  const assignmentOutput = element("div", null, "code-rule-candidate-output");
  assignmentToolbar.append(mapsButton);
  assignmentPanel.append(assignmentToolbar, assignmentStatus, assignmentOutput);
  const snapshotCurrent = snapshot?.current === true && snapshot?.analysisCurrent === true
    && revision?.id === snapshot?.snapshotId;
  const current = snapshotCurrent && result?.complete === true;
  const managedSource = isManagedExploration(params);
  if (!managedSource || !current) {
    loadButton.disabled = true;
    status.textContent = !managedSource
      ? "Este corte admite fuentes de código administradas. Las cargas y snapshots de repositorio no están habilitados aquí."
      : "El resultado o perfil no es el expediente actual; no se habilita un reporte para preparar hipótesis.";
  }
  if (!managedSource || !snapshotCurrent) {
    mapsButton.disabled = true;
    assignmentStatus.textContent = !managedSource
      ? "La extracción de asignaciones está limitada a código administrado; no se admiten cargas ni snapshots de repositorio."
      : "El perfil o la revisión no son actuales; no se habilita la extracción.";
  }
  toolbar.append(loadButton);
  panel.append(summary, note, assignmentPanel, toolbar, status, output);
  container.append(panel);

  let busy = false;
  let assignmentBusy = false;
  let latest = null;
  let latestMemberAssignmentMapId = null;
  let selectedMemberAssignmentMapId = params.extractive === "1" ? (params.memberAssignmentMapId || null) : null;
  let assignmentCatalog = null;
  let displayGeneration = 0;
  const base = "/revisions/" + encodeURIComponent(revision.id) + "/exploration/"
    + encodeURIComponent(result.id) + "/rule-candidates";

  if (params.extractive === "1" && params.ruleCandidateReportId && current && managedSource) await loadReport();

  async function loadReport() {
    if (busy || assignmentBusy || signal.aborted || !current) return;
    busy = true;
    const generation = ++displayGeneration;
    latest = null;
    output.replaceChildren();
    loadButton.disabled = true;
    loadButton.textContent = "Consultando reporte…";
    status.textContent = "Leyendo candidatos y verificando citas del expediente.";
    const query = { ...ruleCandidateDefaults };
    if (selectedMemberAssignmentMapId) query.memberAssignmentMapId = selectedMemberAssignmentMapId;
    const endpoint = codeApiUrl(base, params, query);
    try {
      if (!endpoint) throw new Error("Faltan las revisiones fijadas para consultar este expediente.");
      const response = await api(endpoint, { signal });
      if (signal.aborted || generation !== displayGeneration) return;
      if (!response || !response.report || response.report.exploreResultId !== result.id
        || response.report.snapshotId !== revision.id || typeof response.report.id !== "string"
        || !Array.isArray(response.report.candidates) || !Array.isArray(response.report.declarations)
        || !response.report.limits) throw new Error("La respuesta no coincide con el expediente fijado.");
      if (!ruleCandidateReportMatchesSelection(response.report, selectedMemberAssignmentMapId))
        throw new Error(selectedMemberAssignmentMapId
          ? "El reporte no quedó fijado al mapa de asignaciones o su evaluación de contexto no coincide."
          : "La consulta sin mapa debe conservar un contrato compatible y, en /5, una evaluación de contexto válida.");
      if (params.extractive === "1" && response.report.id !== params.ruleCandidateReportId)
        throw new Error("El reporte original cambió; no se sustituye por otro reporte ni se presenta una lectura equivalente.");
      latest = response;
      latestMemberAssignmentMapId = selectedMemberAssignmentMapId;
      loadButton.textContent = "Actualizar reporte";
      renderRuleCandidateReport(output, response, params, revision, signal, (keys) =>
        prepareSelected(keys, response, generation));
      status.textContent = response.report.complete
        ? `Reporte ${response.report.id} completo; ${response.report.candidates.length} candidatos y ${response.report.declarations.length} declaraciones visibles en el contrato.`
        : `Reporte ${response.report.id} parcial; no se permite preparar una hipótesis.`;
    } catch (error) {
      if (signal.aborted || generation !== displayGeneration) return;
      latest = null;
      output.replaceChildren(element("p", error?.message || "No se pudo consultar el reporte.", "alert"));
      status.textContent = "No se publicó ni preparó ninguna hipótesis.";
      loadButton.textContent = "Volver a consultar";
    } finally {
      if (generation === displayGeneration) {
        busy = false;
        if (!signal.aborted) loadButton.disabled = false;
      }
    }
  }

  async function loadAssignmentCatalog() {
    if (assignmentBusy || signal.aborted || !managedSource || !snapshotCurrent) return;
    assignmentBusy = true;
    assignmentOutput.replaceChildren();
    mapsButton.disabled = true;
    mapsButton.textContent = "Consultando mapas…";
    assignmentStatus.textContent = "Leyendo mapas fijados a la revisión, perfil y generación actuales.";
    const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(revision.id)
      + "/exploration/member-assignments", params);
    try {
      if (!endpoint) throw new Error("Faltan las revisiones fijadas para consultar mapas.");
      const catalog = await api(endpoint, { signal });
      if (signal.aborted) return;
      if (!catalog || catalog.snapshotId !== revision.id || !Array.isArray(catalog.controlMaps)
        || !Array.isArray(catalog.memberAssignmentMaps) || typeof catalog.canPrepare !== "boolean")
        throw new Error("El catálogo no coincide con la revisión seleccionada.");
      assignmentCatalog = catalog;
      mapsButton.textContent = "Actualizar mapas";
      assignmentStatus.textContent = catalog.blockReason || (catalog.canPrepare
        ? "Revisión y perfil actuales. La extracción requiere preparar y luego ejecutar por separado."
        : "Solo lectura: los mapas se pueden consultar, pero no preparar ni ejecutar.");
      assignmentOutput.append(element("p",
        `Límites por unidad/mapa: ${catalog.limits?.maxStatements ?? memberAssignmentDefaults.maxStatements} sentencias, ${catalog.limits?.maxAssignments ?? memberAssignmentDefaults.maxAssignments} asignaciones por unidad y ${catalog.limits?.maxMapAssignments ?? memberAssignmentDefaults.maxMapAssignments} por mapa.`,
        "compact muted"));

      const controls = element("details", null, "code-discovery-inputs");
      controls.append(element("summary", `Mapas de control vigentes (${catalog.controlMaps.length})`));
      for (const map of catalog.controlMaps) {
        const row = element("article", null, "code-rule-candidate-card");
        row.append(element("p", `Mapa ${map.id} · ${map.nodes ?? 0} nodos · ${map.edges ?? 0} aristas`, "compact"));
        const prepare = codeButton("Preparar extracción", () => void prepareAssignmentMap(map, prepare), !catalog.canPrepare);
        prepare.dataset.controlMapId = map.id;
        row.append(prepare);
        controls.append(row);
      }
      if (!catalog.controlMaps.length) controls.append(element("p", "No hay mapas de control actuales para esta revisión.", "compact muted"));
      assignmentOutput.append(controls);

      const members = element("details", null, "code-discovery-inputs");
      members.append(element("summary", `Mapas de asignaciones actuales (${catalog.memberAssignmentMaps.length})`));
      const legacy = codeButton("Usar candidatos /2 sin mapa de asignaciones", () => selectMemberAssignmentMap(null), false);
      members.append(legacy);
      for (const map of catalog.memberAssignmentMaps) {
        const row = element("article", null, "code-rule-candidate-card");
        row.append(element("p", `Mapa ${map.id} · control ${map.controlMapId} · ${map.assignments} asignaciones · ${map.skipped} omitidas`, "compact"));
        const choose = codeButton("Usar este mapa para candidatos /3", () => selectMemberAssignmentMap(map.id), false);
        choose.dataset.memberAssignmentMapId = map.id;
        row.append(choose);
        members.append(row);
      }
      if (!catalog.memberAssignmentMaps.length)
        members.append(element("p", "Todavía no hay mapas de asignaciones para la revisión actual.", "compact muted"));
      assignmentOutput.append(members);
    } catch (error) {
      if (signal.aborted) return;
      assignmentCatalog = null;
      assignmentStatus.textContent = "No se confirmó la lectura; no se preparó ni ejecutó ninguna extracción.";
      assignmentOutput.append(element("p", error?.message || "No se pudieron consultar los mapas.", "alert"));
    } finally {
      if (!signal.aborted) {
        assignmentBusy = false;
        mapsButton.disabled = false;
        if (mapsButton.textContent === "Consultando mapas…") mapsButton.textContent = "Volver a consultar mapas";
      }
    }
  }

  function selectMemberAssignmentMap(mapId) {
    if (signal.aborted || busy || assignmentBusy) return;
    selectedMemberAssignmentMapId = mapId;
    latestMemberAssignmentMapId = null;
    latest = null;
    output.replaceChildren();
    loadButton.textContent = mapId ? "Consultar candidatos /3 con mapa" : "Consultar candidatos /2 sin mapa";
    loadButton.disabled = !managedSource || !current;
    status.textContent = mapId
      ? `Mapa de asignaciones fijado explícitamente: ${mapId}. La consulta usará la versión /3.`
      : "Sin mapa de asignaciones; la consulta conserva el contrato /2.";
  }

  async function prepareAssignmentMap(controlMap, button) {
    if (assignmentBusy || signal.aborted || !assignmentCatalog?.canPrepare
      || !assignmentCatalog.controlMaps.some(item => item.id === controlMap.id)) return;
    assignmentBusy = true;
    button.disabled = true;
    button.textContent = "Preparando…";
    assignmentStatus.textContent = `Preparando análisis para el mapa de control exacto ${controlMap.id}. Nada se ejecutará hasta una acción separada.`;
    try {
      const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(revision.id)
        + "/exploration/member-assignments/prepare", params, { configuration: params.configuration });
      if (!endpoint || !Number.isSafeInteger(Number(params.configuration)) || Number(params.configuration) < 1)
        throw new Error("Falta la revisión de configuración actual de la fuente.");
      const plan = await api(endpoint, { method: "POST", signal, headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ controlMapId: controlMap.id, limits: memberAssignmentDefaults }) });
      if (signal.aborted) return;
      if (!plan || plan.controlMapId !== controlMap.id || typeof plan.mapTaskId !== "string"
        || !Array.isArray(plan.unitTaskIds)) throw new Error("El plan no coincide con el mapa de control seleccionado.");
      assignmentStatus.textContent = `Plan ${plan.mapTaskId} pendiente; ${plan.unitTaskIds.length} unidades. No se ejecutó la extracción.`;
      button.textContent = "Extracción preparada";
      const run = codeButton("Ejecutar extracción ahora", () => void runAssignmentMap(controlMap, plan, run), false);
      run.dataset.controlMapId = controlMap.id;
      assignmentOutput.append(run);
    } catch (error) {
      if (signal.aborted) return;
      button.disabled = true;
      button.textContent = "Preparación incierta";
      assignmentStatus.textContent = "Respuesta de preparación no confirmada; no se reintentó. Actualiza mapas antes de decidir otra vez.";
      assignmentOutput.append(element("p", error?.message || "No se confirmó el plan.", "alert"));
    } finally {
      if (!signal.aborted) assignmentBusy = false;
    }
  }

  async function runAssignmentMap(controlMap, plan, button) {
    if (assignmentBusy || signal.aborted || !assignmentCatalog?.canRun
      || plan?.controlMapId !== controlMap.id || button.disabled) return;
    assignmentBusy = true;
    button.disabled = true;
    button.textContent = "Ejecutando extracción…";
    assignmentStatus.textContent = `Extracción iniciada explícitamente con mapa ${controlMap.id}; la respuesta queda ligada a esta solicitud y se cancela al salir.`;
    try {
      const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(revision.id)
        + "/exploration/member-assignments/run", params, { configuration: params.configuration });
      if (!endpoint || !Number.isSafeInteger(Number(params.configuration)) || Number(params.configuration) < 1)
        throw new Error("Falta la revisión de configuración actual de la fuente.");
      const report = await api(endpoint, { method: "POST", signal, headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ controlMapId: controlMap.id, maxTasks: 100, owner: "member-assignment-web",
          leaseSeconds: 300, limits: memberAssignmentDefaults }) });
      if (signal.aborted) return;
      if (!report || report.plan?.controlMapId !== controlMap.id || typeof report.mapState !== "string"
        || !Array.isArray(report.results)) throw new Error("El resultado no coincide con el mapa de control ejecutado.");
      assignmentStatus.textContent = `Estado ${report.mapState} · procesadas ${report.processed} · restantes ${report.remainingUnits} · cancelado ${report.cancelled} · agotó presupuesto ${report.budgetExhausted}.`;
      assignmentOutput.append(element("p", report.scopeStatement || "Extracción lexical; no evalúa valor ni efecto.", "compact muted"));
      button.textContent = "Extracción completada";
      const refresh = codeButton("Actualizar mapas para elegir la cita /3", () => void loadAssignmentCatalog(), false);
      assignmentOutput.append(refresh);
    } catch (error) {
      if (signal.aborted) return;
      button.disabled = true;
      button.textContent = "Resultado incierto";
      assignmentStatus.textContent = "No se confirmó la respuesta; no se reenvió la extracción. Actualiza el catálogo antes de decidir.";
      assignmentOutput.append(element("p", error?.message || "No se confirmó la ejecución.", "alert"));
    } finally {
      if (!signal.aborted) assignmentBusy = false;
    }
  }

  async function prepareSelected(keys, response, generation) {
    if (busy || assignmentBusy || signal.aborted || generation !== displayGeneration || latest !== response) return;
    if (!response.canPrepare || response.report.complete !== true || keys.length < 1) return;
    busy = true;
    const selectedKeys = [...keys];
    const button = output.querySelector("#rule-candidates-prepare");
    const checkboxes = [...output.querySelectorAll("input[data-rule-candidate-key]")];
    if (button) { button.disabled = true; button.textContent = "Preparando plan…"; }
    for (const checkbox of checkboxes) checkbox.disabled = true;
    status.textContent = "Comparando reportId, mapa explícito, selección, revisión y perfil antes de preparar el plan.";
    const endpoint = codeApiUrl(base + "/prepare", params, { configuration: params.configuration });
    try {
      if (!endpoint || !Number.isSafeInteger(Number(params.configuration)) || Number(params.configuration) < 1)
        throw new Error("Falta la revisión de configuración actual de la fuente.");
      const plan = await api(endpoint, {
        method: "POST",
        signal,
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ reportId: response.report.id, selectedKeys, limits: response.report.limits,
          ...(latestMemberAssignmentMapId ? { memberAssignmentMapId: latestMemberAssignmentMapId } : {}) })
      });
      if (signal.aborted || generation !== displayGeneration || latest !== response) return;
      if (!plan || typeof plan.id !== "string" || typeof plan.taskId !== "string"
        || plan.exploreResultId !== result.id) throw new Error("El recibo no coincide con el recorrido seleccionado.");
      status.textContent = latestMemberAssignmentMapId
        ? `Plan de hipótesis preparado con mapa ${latestMemberAssignmentMapId}. Quedó pendiente; no se ejecutó ni se aprobó.`
        : "Plan de hipótesis preparado. Quedó pendiente; no se ejecutó ni se aprobó.";
      output.append(ruleCandidateReceipt(plan, selectedKeys, response.report.id, latestMemberAssignmentMapId));
      if (button) { button.disabled = true; button.textContent = "Plan preparado"; }
    } catch (error) {
      if (signal.aborted || generation !== displayGeneration) return;
      status.textContent = "Respuesta no confirmada; no se reenvió la solicitud. Vuelve a consultar el reporte antes de decidir si preparas otra vez.";
      output.append(element("p", error?.message || "No fue posible confirmar el resultado.", "alert"));
      if (button) { button.disabled = true; button.textContent = "Reporte pendiente de actualizar"; }
      loadButton.textContent = "Volver a consultar reporte";
    } finally {
      if (!signal.aborted && generation === displayGeneration) {
        busy = false;
        if (button && button.textContent === "Preparando plan…") button.disabled = false;
        for (const checkbox of checkboxes) if (!output.contains(button)) checkbox.disabled = false;
      }
    }
  }
}

function renderRuleCandidateReport(output, response, params, revision, signal, prepare) {
  const report = response.report;
  if (params.extractive === "1") output.append(element("h3", "Lectura estructural, no regla validada"));
  const summary = element("div", null, "code-rule-candidate-summary");
  summary.append(element("p", `Reporte ${report.id} · ${report.version} · snapshot ${report.snapshotId} · perfil ${report.profileId} · generación ${report.generation}`, "compact muted"));
  if (typeof renderProjectedCandidatePanel === "function") renderProjectedCandidatePanel(summary, report, params, revision, signal);
  if (typeof renderOwnMemberPanel === "function") renderOwnMemberPanel(summary, report, params, revision, signal);
  const examinedLabel = report.memberAssignmentMapId ? "Acciones examinadas" : "Enlaces examinados";
  summary.append(element("p", `Estado: ${report.complete ? "completo" : "parcial"}. ${examinedLabel} ${report.examinedBindings}; restantes ${report.remainingBindings}.`, report.complete ? "compact" : "badge warning"));
  if (report.scopeStatement) summary.append(element("p", report.scopeStatement, "compact"));
  appendRuleList(summary, "Motivos de detención", report.stopReasons, "Sin motivos declarados.");
  appendRuleList(summary, "Advertencias", report.warnings, "Sin advertencias declaradas.");
  if (report.openQuestionIds?.length) appendRuleList(summary, "Preguntas abiertas", report.openQuestionIds, "");
  if (report.skipped?.length) {
    const skipped = element("details", null, "code-discovery-inputs");
    skipped.append(element("summary", `Elementos omitidos (${report.skipped.length})`));
    for (const item of report.skipped.slice(0, 100))
      skipped.append(element("p", `${item.unitPath ?? "Ruta no indicada"} · ${item.reason ?? "motivo no indicado"}`, "compact"));
    if (report.skipped.length > 100) skipped.append(element("p", `Vista limitada a 100 de ${report.skipped.length} omisiones.`, "badge warning"));
    summary.append(skipped);
  }
  output.append(summary);

  // Structural reading is a first-class path, not a reward for running a model
  // and waiting for an abstention. Keep the exact persisted report pinned.
  if (params.extractive !== "1" && report.id && report.snapshotId && report.exploreResultId
    && report.candidates.length && isManagedExploration(params) && params.configuration) {
    const read = element("a", "Lectura estructural sin modelo", "button secondary");
    read.id = "rule-candidates-extractive-launch";
    const readParams = { source: params.source, configuration: params.configuration,
      revision: report.snapshotId, explorationResult: report.exploreResultId,
      ruleCandidateReportId: report.id, memberAssignmentMapId: report.memberAssignmentMapId,
      extractive: "1" };
    read.href = "#codigo?" + new URLSearchParams(Object.entries(readParams).filter(([, value]) => value != null));
    summary.append(read, element("p", "Abre directamente condiciones, acciones y citas. No genera texto ni requiere un modelo; conserva los desconocidos del análisis.", "compact muted"));
  }
  if (params.extractive === "1") {
    const cited = fact => (fact?.citations ?? []).some(citation => typeof citation.text === "string" && citation.text.length > 0);
    const conditions = report.candidates.filter(candidate => cited(candidate.condition)).length;
    const actions = report.candidates.filter(candidate => cited(candidate.action)).length;
    const unknown = report.candidates.filter(candidate => candidate.warnings?.includes("CONTROL_CONTEXT_UNKNOWN")).length;
    const textuallyMapped = report.candidates.filter(candidate => candidate.controlAssessment?.localConditionState === "TextuallyMapped").length;
    summary.append(element("p", `${conditions} de ${report.candidates.length} candidatos con condición textual citable; ${actions} con acción citable. ${unknown} conservan contexto de control desconocido.`, "compact"),
      element("p", `${textuallyMapped} tienen una asociación local de guardas y sentencia verificada en el análisis /5. Esta certeza es textual; no resuelve perfil/preprocesado ni efectividad runtime.`, "compact"),
      element("p", "Estos conteos describen citas disponibles, no precisión, reglas validadas ni ejecución. El contexto efectivo y la ejecución siguen siendo desconocidos cuando el perfil o el preprocesado no están confirmados.", "compact muted"));
    const download = codeButton("Descargar fichas estructurales JSON", () => {
      if (signal.aborted) return;
      const dossier = buildRuleExtractiveDossier(report);
      const url = URL.createObjectURL(new Blob([JSON.stringify(dossier, null, 2)], { type: "application/json;charset=utf-8" }));
      const link = document.createElement("a");
      link.href = url;
      link.download = "fichas-estructurales.json";
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    }, false);
    const exportStatus = element("p", "El expediente verificable incluye también declaraciones, omisiones y referencias de esquema.", "compact muted");
    exportStatus.setAttribute("aria-live", "polite");
    const verifiedExport = codeButton("Exportar expediente verificado en origen", async () => {
      if (signal.aborted || verifiedExport.disabled) return;
      verifiedExport.disabled = true;
      exportStatus.textContent = "Releyendo citas y comprobando revisión, perfil y reporte exactos…";
      try {
        const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(report.snapshotId) + "/exploration/"
          + encodeURIComponent(report.exploreResultId) + "/rule-candidates/export", params,
          { ...report.limits, expectedReportId: report.id, ...(report.memberAssignmentMapId ? { memberAssignmentMapId: report.memberAssignmentMapId } : {}) });
        if (!endpoint) throw new Error("Faltan las revisiones fijadas para exportar.");
        const packet = await api(endpoint, { signal });
        if (signal.aborted) return;
        if (packet?.format !== "abl-structural-evidence-package/1" || packet.report?.id !== report.id
          || packet.report?.snapshotId !== report.snapshotId || packet.report?.exploreResultId !== report.exploreResultId)
          throw new Error("La exportación no corresponde al reporte fijado.");
        const url = URL.createObjectURL(new Blob([JSON.stringify(packet, null, 2)], { type: "application/json;charset=utf-8" }));
        const link = document.createElement("a"); link.href = url; link.download = "expediente-estructural.json"; link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        exportStatus.textContent = packet.readComplete === true ? "Expediente descargado; lectura completa, sin validación semántica."
          : "Expediente parcial descargado; conserva los motivos de parada y límites. No acredita lectura completa.";
      } catch (error) {
        if (!signal.aborted) exportStatus.textContent = error?.message || "No se pudo verificar el expediente; no se descargó.";
      } finally { if (!signal.aborted) verifiedExport.disabled = false; }
    }, false);
    verifiedExport.id = "rule-candidates-verified-export";
    summary.append(verifiedExport, exportStatus);
    download.id = "rule-candidates-extractive-download";
    summary.append(download, element("p", "Exporta todas las fichas de este reporte, incluso las no visibles por paginación. No ejecuta ni publica hipótesis.", "compact muted"));
  }

  if (response.canPrepare === true && report.complete === true && isManagedExploration(params)
    && params.explorationResult && params.configuration && report.id && report.snapshotId) {
    const launch = element("a", "Abrir síntesis ABL", "button secondary");
    launch.id = "code-abl-synthesis-launch";
    launch.href = codeRoute({
      source: params.source,
      configuration: params.configuration,
      revision: report.snapshotId,
      explorationResult: params.explorationResult,
      ruleCandidateReportId: report.id,
      memberAssignmentMapId: report.memberAssignmentMapId ?? params.memberAssignmentMapId,
      synthesis: "1"
    });
    summary.append(launch, element("p", "La generación local es opcional y requiere una variante preregistrada compatible. Su salida no se acepta automáticamente.", "compact muted"));
  }

  // v4/v5 persist finalizations separately; older reports retain the read-only role projection.
  const finallyIds = new Set(Array.isArray(response.finallyEvidenceIds)
    ? response.finallyEvidenceIds.filter(id => typeof id === "string") : []);
  const focusKeys = params.extractive === "1" ? ruleCandidateFocusKeys(params.ruleCandidateKeys) : [];
  const focused = focusKeys.length ? report.candidates.filter(candidate => focusKeys.includes(candidate.key)) : [];
  const candidateList = element("div", null, "code-discovery-results");
  if (focusKeys.length) {
    candidateList.append(element("h3", `Candidato de la síntesis abstenida (${focused.length})`),
      element("p", "Se muestra primero el candidato que recibió la síntesis. Es su lectura estructural citada, no una regla validada ni una propuesta del modelo.", "compact"));
    for (const key of focusKeys.filter(key => !focused.some(candidate => candidate.key === key)))
      candidateList.append(element("p", `La clave ${key} no está en este reporte; no se sustituye por otro candidato.`, "badge warning"));
    for (const candidate of focused) candidateList.append(renderRuleCandidateCard(candidate, params, revision, signal, finallyIds, true, report));
  }
  const rest = report.candidates.filter(candidate => !focused.includes(candidate));
  const restHost = focused.length ? element("details", null, "code-discovery-inputs") : candidateList;
  restHost.append(element(focused.length ? "summary" : "h3", focused.length
    ? `Otros candidatos del mismo reporte (${rest.length})` : `Candidatos (${report.candidates.length})`));
  const search = element("input"); search.id = "rule-candidates-search"; search.type = "search"; search.maxLength = 300;
  search.setAttribute("aria-label", "Buscar en candidatos: identificadores, rutas y evidencia literal");
  const searchLabel = element("label", "Buscar identificador, ruta o texto del expediente"); searchLabel.setAttribute("for", search.id);
  const progress = element("p", "", "compact muted"); progress.setAttribute("aria-live", "polite");
  const cardsHost = element("div", null, "code-discovery-results");
  const cards = new Map();
  const searchable = rest.map(candidate => ({ candidate, text: JSON.stringify(candidate).toLocaleLowerCase("es") }));
  let matches = rest, shown = 0;
  function showMatches(reset) {
    if (signal.aborted) return;
    if (reset) { shown = 0; for (const card of cards.values()) card.hidden = true; }
    const next = matches.slice(shown, shown + ruleCandidateDisplayLimit);
    for (const candidate of next) {
      let card = cards.get(candidate.key);
      if (!card) { card = renderRuleCandidateCard(candidate, params, revision, signal, finallyIds, !focused.length, report); cards.set(candidate.key, card); cardsHost.append(card); }
      card.hidden = false;
    }
    shown += next.length;
    progress.textContent = `Mostrando ${shown} de ${matches.length} coincidencias; ${rest.length} candidatos en este grupo. El filtro no cambia el expediente ni descarta selecciones ocultas.`;
    more.disabled = shown >= matches.length;
  }
  const more = codeButton("Mostrar siguientes candidatos", () => { showMatches(false); bindSelection(); }, false);
  more.id = "rule-candidates-show-more";
  search.addEventListener("input", () => {
    if (signal.aborted) return;
    const query = search.value.trim().slice(0, 300).toLocaleLowerCase("es");
    matches = searchable.filter(item => !query || item.text.includes(query)).map(item => item.candidate);
    showMatches(true); bindSelection(); updateSelection();
  });
  restHost.append(searchLabel, search, progress, cardsHost, more);
  showMatches(true);
  if (restHost !== candidateList) candidateList.append(restHost);
  output.append(candidateList);

  const declarations = element("details", null, "code-discovery-inputs");
  let declarationsShown = 0;
  declarations.append(element("summary", `Declaraciones citables no evaluadas (${report.declarations.length})`));
  declarations.append(element("p", "Se muestran como texto literal del esquema. No se ejecutan ni se interpretan como condición validada.", "compact muted"));
  function showDeclarations() {
    if (signal.aborted) return;
    const next = report.declarations.slice(declarationsShown, declarationsShown + ruleDeclarationDisplayLimit);
    for (const item of next) {
    const row = element("article", null, "code-rule-candidate-card");
    row.append(element("strong", `${item.kind} · ${item.ownerId} · ${item.state}`),
      element("p", item.text, "code-rule-declaration-text"),
      element("p", `${item.unitPath} · bytes ${item.byteOffset}+${item.byteLength} · SHA-256 ${item.sourceSha256} · rango ${item.rangeSha256 || "sin huella adjunta"}`, "compact muted"),
      element("p", `Advertencia: ${item.warning}${item.candidateKey ? ` · candidato ${item.candidateKey}` : " · sin asociación inequívoca"}`, "compact"));
    row.append(ruleCandidateEvidenceButton(item.evidenceId, revision, params, signal, "Verificar declaración en el original"));
    declarationRows.append(row);
    }
    declarationsShown += next.length;
    declarationProgress.textContent = `${declarationsShown} de ${report.declarations.length} declaraciones citables.`;
    declarationMore.disabled = declarationsShown >= report.declarations.length;
  }
  const declarationRows = element("div");
  const declarationProgress = element("p", "", "compact muted"); declarationProgress.setAttribute("aria-live", "polite");
  const declarationMore = codeButton("Mostrar siguientes declaraciones", showDeclarations, false);
  declarationMore.id = "rule-declarations-show-more";
  declarations.append(declarationRows, declarationProgress, declarationMore); showDeclarations();
  output.append(declarations);

  const selection = element("div", null, "code-rule-candidate-toolbar");
  const selectedCount = element("span", "0 seleccionados", "compact muted");
  const prepareButton = codeButton("Preparar hipótesis", async () => {
    const keys = [...output.querySelectorAll("input[data-rule-candidate-key]:checked")]
      .map(input => input.value).filter(Boolean);
    if (keys.length === 0 || keys.length > 100 || signal.aborted || response.canPrepare !== true || report.complete !== true) return;
    await prepare(keys);
  }, true);
  prepareButton.id = "rule-candidates-prepare";
  prepareButton.disabled = true;
  if (response.blockReason) selection.append(element("p", response.blockReason, "badge warning"));
  if (!report.complete) selection.append(element("p", "Un reporte parcial no puede crear un plan.", "badge warning"));
  if (finallyIds.size > 0 && !["rule-candidates/4", "rule-candidates/5"].includes(report.version))
    selection.append(element("p", "Algunos candidatos citan bloques FINALLY dentro de «Excepciones» del contrato persistido. Al preparar una hipótesis ese hecho se conserva tal cual: revísalo como finalización del bloque, no como manejo ni captura de excepción.", "badge warning"));
  selection.append(selectedCount, prepareButton);
  function updateSelection() {
    const count = output.querySelectorAll("input[data-rule-candidate-key]:checked").length;
    selectedCount.textContent = `${count} seleccionados (incluye ocultos por el filtro); máximo 100 por plan.`;
    prepareButton.disabled = response.canPrepare !== true || report.complete !== true || count === 0 || count > 100;
  }
  const clearSelection = codeButton("Limpiar selección", () => {
    if (signal.aborted) return;
    for (const input of output.querySelectorAll("input[data-rule-candidate-key]:checked")) input.checked = false;
    updateSelection();
  }, false); clearSelection.id = "rule-candidates-clear-selection"; selection.append(clearSelection);
  const selectionBound = new WeakSet();
  function bindSelection() {
    for (const checkbox of output.querySelectorAll("input[data-rule-candidate-key]")) {
      if (selectionBound.has(checkbox)) continue;
      selectionBound.add(checkbox);
      checkbox.addEventListener("change", () => {
        if (signal.aborted) return;
        updateSelection();
      });
    }
  }
  bindSelection();
  output.append(selection);
}

function isRuleControlAssessment(assessment, report) {
  if (!assessment || assessment.version !== "rule-control-assessment/1"
    || typeof report?.controlMapId !== "string" || assessment.controlMapId !== report.controlMapId
    || typeof assessment.unitResultId !== "string"
    || (assessment.selectedNodeId !== null && typeof assessment.selectedNodeId !== "string")
    || !["TextuallyMapped", "Unknown"].includes(assessment.localConditionState)
    || typeof assessment.globalContextUnknown !== "boolean" || typeof assessment.sourceComplete !== "boolean"
    || assessment.runtimeVerified !== false
    || !Array.isArray(assessment.missingProfileFields) || !assessment.missingProfileFields.every(value => typeof value === "string")
    || !Array.isArray(assessment.globalReasons) || !assessment.globalReasons.every(value => typeof value === "string")
    || !Array.isArray(assessment.localReasons) || !assessment.localReasons.every(value => typeof value === "string")
    || !Array.isArray(assessment.guardLinks) || !assessment.guardLinks.every(link => !!link
      && typeof link.ifNodeId === "string" && typeof link.branchNodeId === "string"
      && ["Then", "Else"].includes(link.branch) && typeof link.scopeId === "string"
      && typeof link.guardEvidenceId === "string" && typeof link.statementEvidenceId === "string")) return false;
  const mappedGuardChain = assessment.guardLinks.length > 0;
  const declaredPredicate = assessment.globalContextUnknown === false && assessment.sourceComplete === true
    && typeof assessment.selectedNodeId === "string" && assessment.localReasons.includes("DECLARED_CONTEXT_CONDITION_CITATIONS")
    && assessment.guardLinks.length === 0;
  return assessment.localConditionState !== "TextuallyMapped" || mappedGuardChain || declaredPredicate;
}

function ruleCandidateReportMatchesSelection(report, selectedMemberAssignmentMapId = null) {
  if (!report || !Array.isArray(report.candidates)) return false;
  if (selectedMemberAssignmentMapId) {
    if (!["rule-candidates/3", "rule-candidates/4", "rule-candidates/5"].includes(report.version)
      || report.memberAssignmentMapId !== selectedMemberAssignmentMapId) return false;
  } else if (!["rule-candidates/2", "rule-candidates/4", "rule-candidates/5"].includes(report.version)
    || report.memberAssignmentMapId) return false;
  return report.version !== "rule-candidates/5"
    || report.candidates.every(candidate => isRuleControlAssessment(candidate.controlAssessment, report));
}

function buildRuleExtractiveDossier(report) {
  const fact = value => ({ state: value?.state ?? "Desconocido", summary: value?.summary ?? null,
    citations: value?.citations ?? [], hasLiteralCitation: (value?.citations ?? []).some(c => typeof c.text === "string" && c.text.length > 0) });
  return {
    format: "abl-structural-dossier/1", interpretation: "StructuralExtractionNotValidatedRule",
    generatedByModel: false, semanticValidation: false, runtimeExecutionVerified: false,
    origin: { reportId: report.id, reportVersion: report.version, snapshotId: report.snapshotId,
      profileId: report.profileId, generation: report.generation, exploreResultId: report.exploreResultId,
      memberAssignmentMapId: report.memberAssignmentMapId ?? null },
    coverage: { reportComplete: report.complete === true, candidateCount: report.candidates.length,
      examinedBindings: report.examinedBindings, remainingBindings: report.remainingBindings,
      stopReasons: report.stopReasons ?? [], warnings: report.warnings ?? [] },
    candidates: report.candidates.map(candidate => ({ key: candidate.key, unitPath: candidate.unitPath,
      state: candidate.state, condition: fact(candidate.condition), action: fact(candidate.action),
      ...(candidate.controlAssessment ? { controlAssessment: candidate.controlAssessment } : {}),
      guards: candidate.guards ?? [], alternatives: (candidate.alternatives ?? []).map(fact),
      exceptions: (candidate.exceptions ?? []).map(fact), finalizations: (candidate.finalizations ?? []).map(fact),
      scope: fact(candidate.scope), validity: fact(candidate.validity), warnings: candidate.warnings ?? [] })),
    historicalRoleWarning: !["rule-candidates/4", "rule-candidates/5"].includes(report.version)
      ? "Historical report preserved without reinterpretation; FINALLY may be classified under exceptions. Consult its citations." : null
  };
}

function renderRuleCandidateCard(candidate, params, revision, signal, finallyIds = new Set(), focus = true, report = null) {
  const row = element("article", null, "code-rule-candidate-card");
  const label = element("label", null, "code-rule-candidate-check");
  const check = element("input");
  check.type = "checkbox";
  check.value = candidate.key;
  check.dataset.ruleCandidateKey = "";
  check.setAttribute("aria-label", `Seleccionar candidato ${candidate.key}`);
  label.append(check, element("span", `${candidate.key} · ${candidate.unitPath} · ${candidate.state}`, ""));
  row.append(label, element("p", "Interpretación técnica candidata; no equivale a regla aprobada ni a ejecución observada.", "compact muted"));

  if (candidate.controlAssessment) appendRuleControlAssessment(row, candidate.controlAssessment, report, revision, params, signal);
  if (report) appendRuleControlAudit(row, candidate, report, params, revision, signal);
  appendRuleFact(row, "Condición textual", candidate.condition, params, revision, signal, focus);
  appendRuleFact(row, "Acción candidata", candidate.action, params, revision, signal, focus);
  appendRuleFacts(row, "Alternativas", candidate.alternatives, params, revision, signal);
  const isFinally = fact => (fact?.citations?.length ?? 0) > 0
    && fact.citations.every(citation => finallyIds.has(citation?.evidenceId));
  const exceptions = candidate.exceptions ?? [];
  appendRuleFacts(row, "Excepciones", exceptions.filter(fact => !isFinally(fact)), params, revision, signal);
  const finals = Array.isArray(candidate.finalizations) ? candidate.finalizations : exceptions.filter(isFinally);
  const declaredFinals = finals.filter(fact => fact?.state === "Extraido" && (fact?.citations?.length ?? 0) > 0);
  if (declaredFinals.length) appendFinallyFacts(row, declaredFinals, params, revision, signal);
  const unknownFinals = finals.filter(fact => !declaredFinals.includes(fact));
  if (unknownFinals.length) appendRuleFacts(row, "Finalización no determinada", unknownFinals, params, revision, signal);
  appendRuleFact(row, "Ámbito", candidate.scope, params, revision, signal);
  appendRuleFact(row, "Vigencia", candidate.validity, params, revision, signal);

  const guards = element("details", null, "code-discovery-inputs");
  guards.append(element("summary", `Guardas textuales (${candidate.guards?.length ?? 0})`));
  for (const guard of candidate.guards ?? []) {
    const branch = element("p", `Rama ${guard.branch ?? "desconocida"} · nodo IF ${guard.ifNodeId ?? "no identificado"}; no se evalúa la condición.`, "compact");
    if (guard.evidenceId) branch.append(" ", ruleCandidateEvidenceButton(guard.evidenceId, revision, params, signal, "Abrir cita de la guarda"));
    guards.append(branch);
  }
  if (!(candidate.guards?.length)) guards.append(element("p", "No se adjuntaron guardas; no se infiere que no existan.", "compact muted"));
  row.append(guards);

  const nominal = element("details", null, "code-discovery-inputs");
  nominal.append(element("summary", `Candidatos nominales del .df (${candidate.nominalSchemaCandidates?.length ?? 0})`));
  nominal.append(element("p", "Los nombres coincidentes son citas de esquema, no efecto, vínculo de ejecución ni escritura confirmada.", "compact muted"));
  for (const item of candidate.nominalSchemaCandidates ?? []) {
    const block = element("div", null, "code-rule-candidate-citation");
    block.append(element("strong", `${item.kind} · ${item.name} · objeto ${item.schemaObjectId}`));
    appendRuleCitation(block, item.citation, revision, params, signal);
    nominal.append(block);
  }
  row.append(nominal);
  if (candidate.memberAssignment) {
    const assignment = candidate.memberAssignment;
    const details = element("details", null, "code-discovery-inputs");
    details.append(element("summary", "Asignación a miembro: evidencia lexical, no efecto confirmado"),
      element("p", `Receptor opaco ${assignment.receiver ?? "desconocido"} · miembro ${assignment.member ?? "desconocido"} · ASSIGN explícito ${assignment.explicitAssign === true ? "sí" : "no"}.`, "compact"),
      element("p", "El valor RHS no se interpreta; no se infiere dispatch, escritura observada, transacción ni regla de negocio.", "compact muted"));
    for (const [label, citation] of [["Sentencia", assignment.statement], ["LHS", assignment.lhs],
      ["Operador", assignment.operator], ["RHS", assignment.rhs]]) {
      const evidence = element("div", null, "code-rule-candidate-citation");
      evidence.append(element("strong", label));
      appendRuleCitation(evidence, citation, revision, params, signal);
      details.append(evidence);
    }
    row.append(details);
  }
  appendRuleList(row, "Advertencias del candidato", candidate.warnings, "Sin advertencias declaradas.");
  return row;
}

function appendRuleControlAssessment(row, assessment, report, revision, params, signal) {
  const panel = element("details", null, "code-discovery-inputs code-control-assessment");
  panel.append(element("summary", "Asociación textual local y contexto efectivo"));
  if (!isRuleControlAssessment(assessment, report)) {
    panel.append(element("p", "La evaluación de control no coincide con el mapa del reporte; se conserva el candidato sin reinterpretarlo.", "badge warning"));
    row.append(panel);
    return;
  }
  const declaredPredicate = assessment.localConditionState === "TextuallyMapped" && assessment.guardLinks.length === 0;
  const localText = assessment.localConditionState === "TextuallyMapped"
    ? declaredPredicate
      ? "Predicado textual citado en un contexto declarado y ubicado; no se evalúa y no representa una guarda IF asociada."
      : `Asociación textual verificada: ${assessment.guardLinks.length} guarda(s) enlazada(s) con la sentencia.`
    : "Asociación textual local desconocida; no se infiere ausencia de guarda.";
  panel.append(element("p", localText, assessment.localConditionState === "TextuallyMapped" ? "badge" : "badge warning"));
  panel.append(element("p", `Contexto efectivo: ${assessment.globalContextUnknown ? "desconocido" : "sin desconocido global registrado"}. Fuente ${assessment.sourceComplete ? "completa" : "parcial"}. Runtime verificado: no.`, "compact"));
  panel.append(element("p", `Mapa ${assessment.controlMapId} · unidad ${assessment.unitResultId} · nodo ${assessment.selectedNodeId ?? "sin nodo seleccionado"}.`, "compact muted"));
  appendRuleList(panel, "Campos de perfil no confirmados", assessment.missingProfileFields, "Ninguno registrado.");
  appendRuleList(panel, "Causas globales", assessment.globalReasons, "Ninguna registrada.");
  appendRuleList(panel, "Causas locales", assessment.localReasons, "Ninguna registrada.");
  for (const link of assessment.guardLinks) {
    const item = element("div", null, "code-rule-candidate-citation");
    item.append(element("p", `Rama textual ${link.branch} · IF ${link.ifNodeId} · bloque ${link.branchNodeId} · alcance ${link.scopeId}. No evalúa la condición ni prueba ejecución.`, "compact"),
      ruleCandidateEvidenceButton(link.guardEvidenceId, revision, params, signal, "Abrir evidencia de guarda"),
      ruleCandidateEvidenceButton(link.statementEvidenceId, revision, params, signal, "Abrir evidencia de sentencia"));
    panel.append(item);
  }
  row.append(panel);
}

function appendRuleFacts(container, title, facts, params, revision, signal) {
  const details = element("details", null, "code-discovery-inputs");
  details.append(element("summary", `${title} (${facts?.length ?? 0})`));
  for (const fact of facts ?? []) appendRuleFact(details, title, fact, params, revision, signal);
  if (!(facts?.length)) details.append(element("p", "No se adjuntaron detalles; no se interpreta como ausencia.", "compact muted"));
  container.append(details);
}

function appendRuleFact(container, title, fact, params, revision, signal, focus = true) {
  const state = fact?.state || "Desconocido";
  const block = element("details", null, "code-discovery-inputs");
  block.open = params.extractive === "1" && focus && (title === "Condición textual" || title === "Acción candidata");
  block.append(element("summary", `${title}: ${state}`));
  block.append(element("p", fact?.summary || "Sin descripción atribuida; permanece desconocido.", state === "Desconocido" ? "badge warning" : "compact"));
  const citations = fact?.citations ?? [];
  for (const citation of citations) appendRuleCitation(block, citation, revision, params, signal);
  if (!citations.length) block.append(element("p", "Sin cita adjunta; no se completa por inferencia.", "compact muted"));
  container.append(block);
}

function appendFinallyFacts(container, facts, params, revision, signal) {
  const details = element("details", null, "code-discovery-inputs");
  details.append(element("summary", `Bloques FINALLY (${facts.length}): finalización, no manejo de excepción`));
  for (const fact of facts) {
    const block = element("div", null, "code-rule-candidate-citation");
    block.append(element("p", "Bloque FINALLY declarado: delimita la finalización del bloque envolvente. No maneja ni captura excepciones y no prueba orden ni efectos de limpieza.", "badge warning"),
      element("p", `Texto conservado del reporte persistido: ${fact?.summary || "sin descripción"}`, "compact muted"));
    for (const citation of fact?.citations ?? []) appendRuleCitation(block, citation, revision, params, signal);
    details.append(block);
  }
  container.append(details);
}

function ruleCandidateFocusKeys(value) {
  if (typeof value !== "string" || value.length > 2048) return [];
  return [...new Set(value.split(",").map(key => key.trim()).filter(key => /^rc_[0-9a-f]{24}$/.test(key)))].slice(0, 24);
}

function appendRuleCitation(container, citation, revision, params, signal) {
  const block = element("div", null, "code-rule-candidate-citation");
  block.append(element("p", `${citation?.unitPath ?? "Ruta no indicada"} · bytes ${citation?.byteOffset ?? "?"}+${citation?.byteLength ?? "?"} · SHA ${citation?.sourceSha256 ?? "no disponible"} · rango ${citation?.rangeSha256 || "no disponible"}`, "compact muted"));
  if (typeof citation?.text === "string") block.append(element("blockquote", citation.text));
  else block.append(element("p", "El texto literal no está disponible; no se reconstruyó.", "badge warning"));
  if (citation?.evidenceId) block.append(ruleCandidateEvidenceButton(citation.evidenceId, revision, params, signal, "Verificar rango en el original"));
  container.append(block);
}

function ruleCandidateEvidenceButton(evidenceId, revision, params, signal, label) {
  return codeButton(label, () => {
    if (!signal.aborted && typeof evidenceId === "string")
      void codeOpenEvidence({ resultId: revision.id, id: evidenceId }, params, signal);
  }, false);
}

function appendRuleList(container, title, values, emptyText) {
  if (!values?.length) {
    if (emptyText) container.append(element("p", `${title}: ${emptyText}`, "compact muted"));
    return;
  }
  const details = element("details", null, "code-discovery-inputs");
  details.append(element("summary", `${title} (${values.length})`));
  for (const value of values.slice(0, 100)) details.append(element("p", String(value), "compact"));
  if (values.length > 100) details.append(element("p", `Vista limitada a 100 de ${values.length}.`, "badge warning"));
  container.append(details);
}

function ruleCandidateReceipt(plan, keys, reportId, memberAssignmentMapId = null) {
  const receipt = element("section", null, "code-rule-candidate-receipt");
  receipt.append(element("h3", "Plan pendiente creado"),
    element("p", `Plan ${plan.id} · tarea ${plan.taskId} · recorrido ${plan.exploreResultId}`, "compact"),
    element("p", `Reporte CAS ${reportId} · claves seleccionadas: ${keys.join(", ")}`, "compact"),
    ...(memberAssignmentMapId ? [element("p", `Mapa de asignaciones fijado: ${memberAssignmentMapId}`, "compact")] : []),
    element("p", "Preparar no ejecuta el análisis, no acepta el contenido y no registra una decisión Supported/Rejected.", "compact muted"));
  return receipt;
}


function appendRuleControlAudit(row, candidate, report, params, revision, signal) {
  const panel = element("details", null, "code-discovery-inputs");
  panel.append(element("summary", "Auditar contexto y próximos pasos"));
  const result = element("div");
  result.setAttribute("aria-live", "polite");
  let issueOffset = 0, request = 0;
  const previous = codeButton("Causas anteriores", () => { issueOffset = Math.max(0, issueOffset - 50); void load(); }, true);
  const next = codeButton("Causas siguientes", () => { issueOffset += 50; void load(); }, true);
  const read = codeButton("Consultar causas del contexto", () => { issueOffset = 0; void load(); }, false);
  async function load() {
    if (signal.aborted) return;
    const serial = ++request;
    read.disabled = previous.disabled = next.disabled = true;
    result.replaceChildren(element("p", "Consultando el reporte y mapa fijados; no se ejecuta ni modifica el análisis.", "compact muted"));
    try {
      const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(report.snapshotId) + "/exploration/"
        + encodeURIComponent(report.exploreResultId) + "/rule-candidates/context-audit", params,
        { ...report.limits, expectedReportId: report.id, candidateKey: candidate.key, offset: issueOffset, take: 50,
          ...(report.memberAssignmentMapId ? { memberAssignmentMapId: report.memberAssignmentMapId } : {}) });
      if (!endpoint) throw new Error("No se pudo fijar la revisión de la consulta.");
      const response = await api(endpoint, { signal });
      if (signal.aborted || serial !== request) return;
      const audit = response?.audit;
      if (response?.reportId !== report.id || response?.candidateKey !== candidate.key
        || audit?.version !== "abl-control-audit/1" || audit.mapId !== report.controlMapId
        || audit.snapshotId !== report.snapshotId || audit.profileId !== report.profileId
        || audit.generation !== report.generation || audit.unitPath !== candidate.unitPath
        || audit.offset !== issueOffset || !Array.isArray(audit.issues) || audit.issues.length > 50)
        throw new Error("La auditoría no corresponde al candidato y alcance seleccionados.");
      result.replaceChildren(element("p", `Análisis de unidad ${audit.sourceComplete ? "completo" : "parcial"}; contexto ${audit.contextUnknown ? "desconocido" : "textual acotado"}. Ejecución no verificada.`, "badge warning"),
        element("p", audit.scopeStatement, "compact muted"),
        element("p", `${audit.totalIssues} observaciones; página desde ${audit.offset}. No son reglas aceptadas.`, "compact"));
      for (const issue of audit.issues) {
        const item = element("section", null, "code-discovery-inputs");
        item.append(element("h4", issue.code), element("p", `${issue.scope}: ${issue.detail}`, "compact"),
          element("p", "Siguiente paso: " + issue.action, "compact"));
        if (typeof issue.evidenceId === "string") item.append(ruleCandidateEvidenceButton(issue.evidenceId, revision, params, signal, "Ver ubicación original de la causa"));
        result.append(item);
      }
      previous.disabled = issueOffset <= 0; next.disabled = audit.hasMore !== true;
    } catch (error) {
      if (!signal.aborted && serial === request) result.replaceChildren(element("p", error?.message || "No se pudo auditar el contexto.", "alert"));
    } finally { if (!signal.aborted && serial === request) read.disabled = false; }
  }
  panel.append(read, previous, next, result); row.append(panel);
}
