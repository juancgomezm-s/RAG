"use strict";

let codePage;
let codeOperation;
const codeScope = "Análisis estático textual. Los destinos son candidatos del inventario; las referencias y ciclos no acreditan comportamiento de OpenEdge.";

function clearCodePage() {
  if (codePage) {
    codePage.abort();
    codePage = null;
  }
  window.codeEvaluations?.clear();
  window.codeAblSynthesis?.clear();
  byId("code-exploration-grid").hidden = false;
  byId("code-evaluations-host").hidden = true;
  byId("code-abl-synthesis-host").hidden = true;
  clearDocumentCodeEvidence();
  state.evidenceRequest?.abort();
  byId("code-body").replaceChildren();
  byId("code-evidence-body").textContent = "Abre una referencia para verificar su rango en el original.";
  byId("code-evidence-title").textContent = "Evidencia de código";
}

function codeRoute(params) {
  const query = new URLSearchParams();
  for (const [name, value] of Object.entries(params)) if (value !== undefined && value !== null && value !== "") query.set(name, value);
  return "#codigo" + (query.size ? "?" + query : "");
}

function codeApi(source) {
  const repository = /^repo:([^:]+):([^:]+)$/.exec(source ?? "");
  if (repository) return "/api/repository-code/" + encodeURIComponent(repository[1]) + "/snapshots/"
    + encodeURIComponent(repository[2]) + "/code";
  const upload = /^upload:([^:]+):([^:]+)$/.exec(source ?? "");
  if (upload) return "/api/code-uploads/" + encodeURIComponent(upload[1]) + "/revisions/"
    + encodeURIComponent(upload[2]) + "/code";
  return source ? "/api/managed-code/" + encodeURIComponent(source) : "/api/code";
}

function codeMutation(path, source, configuration) {
  return codeApi(source) + "/" + path + (configuration != null ? "?configuration=" + encodeURIComponent(configuration) : "");
}

function codeApiUrl(path, params, queryValues = {}) {
  const query = new URLSearchParams(queryValues);
  if (/^repo:([^:]+):([^:]+)$/.test(params?.source ?? "")) {
    const sourceRevision = Number(params.sourceRevision);
    const profileRevision = Number(params.profileRevision);
    if (!Number.isSafeInteger(sourceRevision) || sourceRevision < 1
      || !Number.isSafeInteger(profileRevision) || profileRevision < 1) return null;
    query.set("sourceRevision", String(sourceRevision));
    query.set("profileRevision", String(profileRevision));
  }
  const suffix = query.size ? "?" + query : "";
  return codeApi(params?.source) + path + suffix;
}

function codeRepositoryMutation(path, source, catalog) {
  if (!/^repo:([^:]+):([^:]+)$/.test(source ?? "")) return null;
  return codeApiUrl("/" + path, { source, sourceRevision: catalog?.sourceRevision,
    profileRevision: catalog?.profileRevision });
}

function codeRepositoryProfileCurrent(catalog, revision, source) {
  const repository = /^repo:([^:]+):([^:]+)$/.exec(source ?? "");
  const sourceRevision = Number(catalog?.sourceRevision);
  const profileRevision = Number(catalog?.profileRevision);
  return !!repository
    && catalog?.profileConfigured === true
    && Number.isSafeInteger(sourceRevision) && sourceRevision > 0
    && Number.isSafeInteger(profileRevision) && profileRevision > 0
    && revision?.sourceRevision === sourceRevision
    && revision?.profileRevision === profileRevision
    && revision?.repositorySnapshotId === repository[2]
    && (catalog?.repositorySnapshotId === undefined || catalog.repositorySnapshotId === repository[2])
    && revision?.profileMatchesConfigured === true
    && catalog?.profileMatchesConfigured === true
    && revision?.analysisCurrent === true
    && catalog?.analysisCurrent === true
    && !!catalog?.profileId && revision?.profileId === catalog.profileId;
}

function codeRepositoryRefreshAction(area, params, signal) {
  const repository = /^repo:([^:]+):([^:]+)$/.exec(params?.source ?? "");
  if (!repository) return;
  const button = codeButton("Comprobar acceso y actualizar revisiones", async () => {
    if (signal.aborted) return;
    button.disabled = true;
    button.textContent = "Consultando el catálogo actual.";
    try {
      const catalog = await api("/api/repository-code", { signal });
      if (signal.aborted) return;
      const source = (catalog.sources ?? []).find(item => item.id === repository[1]);
      if (!source || source.active !== true) {
        throw new Error("El origen no está activo. No se reactivará ni se recuperará el snapshot desde este enlace.");
      }
      const history = await api("/api/repository-code/" + encodeURIComponent(repository[1]) + "/history", { signal });
      if (signal.aborted) return;
      const outerSnapshot = (history.snapshots ?? []).find(item => item.id === repository[2]);
      if (!outerSnapshot || outerSnapshot.usable !== true) {
        throw new Error("El snapshot exterior ya no es utilizable bajo el origen vigente. No se cambiarán las revisiones fijadas.");
      }
      const sourceRevision = Number(source.sourceRevision ?? source.configurationRevision);
      const profileRevision = Number(source.profileRevision);
      if (!Number.isSafeInteger(sourceRevision) || sourceRevision < 1
        || !Number.isSafeInteger(profileRevision) || profileRevision < 1) {
        throw new Error("El catálogo no devolvió revisiones actuales verificables para este repositorio.");
      }
      const next = { ...params, sourceRevision: String(sourceRevision), profileRevision: String(profileRevision) };
      if (Object.prototype.hasOwnProperty.call(next, "configuration")) next.configuration = String(sourceRevision);
      location.hash = codeRoute(next);
    } catch (error) {
      if (!signal.aborted) {
        button.disabled = false;
        button.textContent = "Comprobar acceso y actualizar revisiones";
        const message = element("p", error.message, "alert");
        area.append(message);
      }
    }
  }, true);
  button.title = "Comprueba que el origen y snapshot exterior siguen vigentes. Si lo están, cambia solo las revisiones de expectativa y conserva los IDs interiores seleccionados.";
  area.append(documentMaintenanceActions(button));
}

async function codeOpenEvidence(citation, params, pageSignal = null) {
  state.evidenceRequest?.abort();
  const request = new AbortController();
  state.evidenceRequest = request;
  if (pageSignal) pageSignal.addEventListener("abort", () => request.abort(), { once: true });
  const box = byId("code-evidence-body");
  box.textContent = "Verificando el original.";
  byId("code-evidence-title").focus();
  const endpoint = citation.queryCaptureId && ["source","debug","trace","statistics-source"].includes(citation.queryKind)
    ? codeApiUrl("/revisions/" + encodeURIComponent(citation.resultId) + "/query-observations/" + encodeURIComponent(citation.queryCaptureId) + "/evidence/" + encodeURIComponent(citation.queryKind), params, {generation:citation.generation,expectedCaptureKey:citation.queryCaptureKey})
    : codeApiUrl("/evidence/" + encodeURIComponent(citation.resultId) + "/" + encodeURIComponent(citation.id), params);
  if (!endpoint) {
    box.replaceChildren(element("p", "Faltan las revisiones fijadas para verificar esta evidencia de repositorio.", "alert"));
    return;
  }
  try {
    const evidence = await api(endpoint, { signal: request.signal });
    if (state.evidenceRequest !== request || request.signal.aborted) return;
    const detail = element("dl");
    const pairs = [
      ["Fuente", evidence.sourceId], ["Revisión", evidence.snapshotId.slice(0, 12)],
      ["Ubicación", evidence.page ? "Página " + evidence.page :
        (Number.isInteger(evidence.startLine) && Number.isInteger(evidence.endLine) ?
          (evidence.startLine === evidence.endLine ? "Línea " + evidence.startLine : "Líneas " + evidence.startLine + "–" + evidence.endLine) + " · " : "") +
        "Byte " + evidence.byteOffset + " · " + evidence.byteLength + " bytes"]
    ];
    if (evidence.profileId !== undefined) pairs.push([citation.queryCaptureId ? "Perfil de inventario asociado" : "Huella del perfil productor", evidence.profileId]);
    if (citation.queryCaptureId) pairs.push(["Perfil nativo efectivo", evidence.queryNativeProfileState === "Simulated" ? "SIMULADO; no acredita ejecución nativa." : evidence.queryNativeProfileState === "CapturedForSession" ? "Capturado en esta sesión · " + evidence.queryNativeProfileId : "No capturado; la huella corresponde al inventario asociado."]);
    if (evidence.configuredProfileId !== undefined) pairs.push(["Huella del perfil configurado", evidence.configuredProfileId]);
    if (evidence.repositoryProfileId !== undefined) pairs.push(["Huella del perfil del contexto de análisis", evidence.repositoryProfileId]);
    if (evidence.sourceRevision !== undefined) pairs.push(["Revisión de origen productora", evidence.sourceRevision]);
    if (evidence.profileRevision !== undefined) pairs.push(["Revisión de perfil productora", evidence.profileRevision]);
    if (evidence.profileMatchesConfigured !== undefined) pairs.push(["Coincide con el perfil vigente", evidence.profileMatchesConfigured]);
    if (evidence.analysisCurrent !== undefined) pairs.push(["Inventario actual para el perfil", evidence.analysisCurrent]);
    if (evidence.staleReason) pairs.push(["Motivo de obsolescencia", evidence.staleReason]);
    if (/^repo:([^:]+):([^:]+)$/.test(params?.source ?? "")) {
      pairs.push(["Snapshot de repositorio", params.source.split(":")[2]],
        ["Revisión de origen consultada", params.sourceRevision],
        ["Revisión de perfil consultada", params.profileRevision]);
    }
    for (const [key, value] of pairs) detail.append(element("dt", key), element("dd", value));
    box.replaceChildren(element("h3", evidence.unitPath), badge(evidence.displayRedacted ? "Vista redactada · hash original conservado" : "Original verificado", "good"), detail);
    if (evidence.displaySha256) box.append(element("p", "SHA-256 de la vista redactada " + evidence.displaySha256, "compact"));
    if (evidence.rangeSha256) box.append(element("p", "SHA-256 del rango " + evidence.rangeSha256, "compact"));
    if (evidence.storedObsolete === true) box.append(element("p", "El localizador físico histórico se verificó al abrir."));
    if (/^repo:([^:]+):([^:]+)$/.test(params?.source ?? "")
      && (evidence.stale === true || evidence.profileMatchesConfigured === false || evidence.analysisCurrent === false || !!evidence.staleReason))
      box.append(element("p", "La evidencia conserva el perfil productor del DTO. La consulta usó la expectativa vigente indicada; no implica que este análisis sea el actual.", "badge warning"));
    box.append(element("div", evidence.text ?? "El rango se verificó. La codificación impide mostrarlo como texto.", "excerpt"));
    if (evidence.link) {
      const link = element("a", evidence.page ? "Abrir PDF en la página " + evidence.page + " (nueva pestaña)" : "Abrir texto original (nueva pestaña)", "button");
      link.href = evidence.link;
      link.target = "_blank";
      link.rel = "noopener noreferrer";
      const action = element("p");
      action.append(link);
      box.append(action);
    }
  } catch (error) {
    if (error.name !== "AbortError" && state.evidenceRequest === request && !request.signal.aborted)
      box.replaceChildren(element("p", error.message, "alert"));
  }
}

function codeProfileStatus(...sources) {
  const details = {};
  for (const source of sources) {
    if (!source || typeof source !== "object") continue;
    for (const [key, value] of Object.entries(source)) if (value !== undefined && value !== null) details[key] = value;
  }
  const reason = details.staleReason;
  const profileMismatch = details.profileMatchesConfigured === false
    || (details.profileId && details.configuredProfileId && details.profileId !== details.configuredProfileId)
    || reason === "profile-changed" || reason === "profile-revision-changed";
  const profileUnconfirmed = details.profileConfigured === false || reason === "profile-unconfirmed";
  const historical = details.current === false || reason === "historical-snapshot";
  let message = null;
  if (profileMismatch) message = "El perfil configurado cambió. Los resultados y citas anteriores se conservan como históricos; el nuevo perfil requiere inventario y análisis explícitos.";
  else if (profileUnconfirmed) message = "El perfil de análisis no está confirmado. La codificación debe elegirse explícitamente antes de preparar un inventario.";
  else if (historical) message = "Esta revisión de inventario es histórica. Se conserva para consulta y no representa el último inventario.";
  else if (reason) message = "No se pudo confirmar la vigencia del perfil. Este resultado se conserva para consulta histórica.";
  return { profileMismatch, profileUnconfirmed, historical, message };
}

function codeResultStatusLabel(current, profileStatus) {
  if (profileStatus.profileMismatch) return "Resultado histórico · perfil distinto";
  if (profileStatus.profileUnconfirmed) return "Resultado con perfil no confirmado";
  if (profileStatus.historical || current === false) return "Resultado histórico";
  return current ? "Resultado del último inventario" : "Estado del resultado no confirmado";
}

function codeResultStatusTone(current, profileStatus) {
  return profileStatus.profileMismatch || profileStatus.profileUnconfirmed || profileStatus.historical || current === false
    ? "warning" : "good";
}

function codeMapStatusLabel(current, profileStatus) {
  if (profileStatus.profileMismatch) return "Mapa histórico · perfil distinto";
  if (profileStatus.profileUnconfirmed) return "Mapa con perfil no confirmado";
  if (profileStatus.historical || current === false) return "Mapa histórico";
  return current ? "Mapa asociado al último inventario" : "Mapa no vigente en esta revisión";
}

function codeTable(headers, rows, empty) {
  if (!rows.length) return element("p", empty, "compact");
  const wrap = element("div", null, "code-table");
  const table = element("table");
  const head = element("thead");
  const header = element("tr");
  for (const label of headers) {
    const cell = element("th", label);
    cell.scope = "col";
    header.append(cell);
  }
  head.append(header);
  const body = element("tbody");
  for (const row of rows) {
    const line = element("tr");
    for (const value of row) {
      const cell = element("td");
      if (value instanceof Node) cell.append(value);
      else cell.textContent = value ?? "—";
      line.append(cell);
    }
    body.append(line);
  }
  table.append(head, body);
  wrap.append(table);
  return wrap;
}

function codeField(label, value, multiline = false) {
  const group = element("label", label);
  const input = element(multiline ? "textarea" : "input");
  input.value = value ?? "";
  if (multiline) input.rows = 2;
  group.append(input);
  return { group, input };
}

function codeButton(label, onClick, writes = false) {
  const button = element("button", label, "secondary");
  button.type = "button";
  if (writes) {
    button.dataset.codeWrite = "";
    button.disabled = !!codeOperation;
  }
  button.addEventListener("click", onClick);
  return button;
}

function codeLink(label, params) {
  const link = element("a", label);
  link.href = codeRoute(params);
  return link;
}

function codeReviewQueueLink(params) {
  const link = element("a", "Volver a la cola", "button secondary");
  link.href = codeReviewQueueRoute(params.queueView, params.queueSource, params.queueType, params.queueCursor);
  return link;
}

function codePages(params, field, page, size, total) {
  const actions = element("div", null, "code-actions compact");
  if (page > 0) actions.append(codeLink("Página anterior", { ...params, [field]: page - 1 }));
  if ((page + 1) * size < total) actions.append(codeLink("Página siguiente", { ...params, [field]: page + 1 }));
  return actions;
}

function cancelCodeOperation() {
  codeOperation?.abort();
}

async function renderMaintenanceInventory(area, catalog, source, signal, reload) {
  if (catalog.availability !== "Ready") {
    area.append(element("p", source?.startsWith("repo:")
      ? "El snapshot local de esta fuente no está disponible."
      : "La carpeta de esta fuente no está disponible.", "alert"));
    return;
  }
  if (catalog.analysisReadOnly === true) {
    area.append(element("p", "La copia de análisis está montada en solo lectura. Puedes consultar su inventario y evidencias.", "badge warning"));
    if (catalog.latest) area.append(codeLink("Consultar inventario y evidencias", {
      source, revision: catalog.latest, configuration: catalog.configuration?.number
    }));
    return;
  }
  const section = element("section", null, "maintenance-task");
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const stop = codeButton("Detener operación", cancelCodeOperation);
  stop.hidden = !codeOperation;
  area.append(section, documentMaintenanceActions(stop), feedback);
  const run = async (path, input, start, describe, requestUrl = null) => {
    if (codeOperation) return;
    const operation = new AbortController();
    codeOperation = operation;
    stop.hidden = false;
    feedback.textContent = start;
    const controls = [...section.querySelectorAll("[data-code-write]:not(:disabled)")];
    for (const control of controls) control.disabled = true;
    let message;
    try {
      const configuration = source?.startsWith("upload:")
        ? catalog.configuration?.configurationRevision ?? catalog.configuration?.number
        : catalog.configuration?.number;
      const mutationUrl = requestUrl ?? (source?.startsWith("repo:")
        ? codeRepositoryMutation(path, source, catalog)
        : codeMutation(path, source, configuration));
      if (!mutationUrl) throw new Error("No se recibieron revisiones de origen y perfil válidas para esta operación.");
      const result = await api(mutationUrl, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(input), signal: operation.signal
      });
      message = describe(result);
    } catch (error) {
      message = error.name === "AbortError" ? "Solicitud interrumpida. Revisa el estado recargado para ver el avance guardado." : error.message;
    } finally {
      codeOperation = null;
      stop.hidden = true;
      for (const control of controls) control.disabled = false;
      if (!signal.aborted) reload(message);
    }
  };
  const repositorySource = /^repo:([^:]+):([^:]+)$/.exec(source ?? "");
  if (repositorySource) section.append(codeRepositoryInventory(catalog, source, repositorySource[1], repositorySource[2],
    signal, run, section, stop, feedback));
  let revision;
  const readLatest = repositorySource ? catalog.readLatest : catalog.latest;
  if (readLatest) {
    const endpoint = codeApiUrl("/revisions/" + encodeURIComponent(readLatest),
      { source, sourceRevision: catalog.sourceRevision, profileRevision: catalog.profileRevision });
    if (!endpoint) throw new Error("No se recibieron revisiones vigentes de origen y perfil para abrir el inventario.");
    revision = await api(endpoint, { signal });
    if (signal.aborted) return;
  }
  if (!source?.startsWith("repo:")) {
    if (source?.startsWith("upload:")) {
      const profileConfiguration = catalog.configuration;
      if (profileConfiguration?.configurationRevision != null
        && (catalog.profileConfigured === true || profileConfiguration.analysisProfileExplicit === true))
        section.append(codeManagedInventory(catalog, { source }, signal, run));
      else section.append(element("p", "El perfil de la carga no está disponible. Actualiza la ficha antes de preparar el inventario.", "alert"));
    } else {
      section.append(catalog.configuration ? codeManagedInventory(catalog, { source }, signal, run) : codeProfile(catalog, revision, run));
    }
  }
  if (!revision) return;
  const upload = source?.startsWith("upload:");
  const repository = source?.startsWith("repo:");
  const profileConfigured = repository ? catalog.profileConfigured === true
    : !upload || catalog.profileConfigured === true || catalog.configuration?.analysisProfileExplicit === true;
  const configuredProfileId = catalog.profileId ?? catalog.configuration?.profileId ?? null;
  const revisionProfileId = revision.profileId ?? null;
  const profileCurrent = repository
    ? codeRepositoryProfileCurrent(catalog, revision, source)
    : profileConfigured && revision.profileMatchesConfigured !== false
      && catalog.profileMatchesConfigured !== false
      && !(revisionProfileId && configuredProfileId && revisionProfileId !== configuredProfileId);
  const revisionCurrent = revision.current === true && revision.id === catalog.latest
    && revision.generation === catalog.generation;
  const staleReason = codeProfileStatus(catalog, revision).message
    ?? (!profileConfigured ? "El perfil de análisis de esta carga no está configurado con una codificación confirmada."
      : "El inventario no coincide con el perfil configurado. Actualiza el inventario y ejecuta el análisis de forma explícita.");
  const tasks = documentMaintenancePanel(profileCurrent ? "Análisis de esta revisión" : "Inventario pendiente de actualizar",
    profileCurrent ? "El estado se refleja en las tareas y resultados de esta revisión. El análisis requiere una acción explícita." : staleReason);
  tasks.append(element("p", "Revisión " + revision.id.slice(0, 12) + " · " + revision.totalEntries + " archivos", "muted compact"));
  if (!profileCurrent) tasks.append(element("p", staleReason, "badge warning"));
  else {
    const taskCounts = new Map();
    for (const task of revision.tasks ?? []) {
      const currentState = task.effectiveState ?? task.state ?? "Desconocido";
      taskCounts.set(currentState, (taskCounts.get(currentState) ?? 0) + 1);
    }
    if (taskCounts.size) tasks.append(element("p", "Estado de tareas: " + [...taskCounts]
      .map(([state, count]) => `${statusLabel[state] ?? state}: ${count}`).join(" · "), "compact"));
    else tasks.append(element("p", "Esta revisión no informa tareas de análisis.", "muted compact"));
  }
  if (revisionCurrent && profileCurrent) tasks.append(codeExecutionControls(revision, run));
  const retryable = (revision.tasks ?? []).filter(task => task.canRetry);
  if (revisionCurrent && profileCurrent && retryable.length) tasks.append(codeTable(["Unidad / tarea", "Estado", "Acción"], retryable.map(task => [
    [task.unitPath, task.kind].filter(Boolean).join(" · "), statusLabel[task.effectiveState] ?? task.effectiveState,
    codeButton(task.attempts >= task.maxAttempts ? "Habilitar un intento adicional" : "Habilitar reintento", () =>
      void run("retry", { snapshotId: revision.id, generation: revision.generation, taskId: task.id,
        expectedAttempt: task.attempts, addAttempt: task.attempts >= task.maxAttempts }, "Preparando reintento…",
      () => "Reintento pendiente. Analiza otro lote para ejecutarlo."), true)
  ]), ""));
  tasks.append(codeLink("Consultar inventario y evidencias", { source, revision: revision.id,
    sourceRevision: catalog.sourceRevision, profileRevision: catalog.profileRevision }));
  section.append(tasks);
}

function codeRepositoryInventory(catalog, source, repositoryId, repositorySnapshotId, signal, run,
  section, stop, feedback) {
  const panel = documentMaintenancePanel("Inventario local del snapshot",
    "Prepara y revisa el inventario de los bytes ya guardados. Esta operación no vuelve a sincronizar ni contacta al proveedor; aplicar el inventario tampoco ejecuta el análisis estático.");
  const sourceRevision = Number(catalog.sourceRevision);
  const profileRevision = Number(catalog.profileRevision);
  const profileConfigured = catalog.profileConfigured === true;
  const profileId = catalog.profileConfigured === true ? catalog.profileId ?? null : null;
  const unknowns = catalog.unknowns;
  panel.append(element("p", "Snapshot " + repositorySnapshotId + " · commit " + (catalog.commit ?? "desconocido"), "compact"),
    element("p", "Revisión de origen " + (Number.isSafeInteger(sourceRevision) ? sourceRevision : "desconocida")
      + " · revisión de perfil " + (Number.isSafeInteger(profileRevision) ? profileRevision : "desconocida"), "compact"),
    element("p", "Perfil " + (catalog.profileConfigured === true ? catalog.profile?.name ?? "confirmado" : "desconocido")
      + " · huella " + (profileId ?? "no confirmada"), "compact"));
  if (Array.isArray(unknowns) && unknowns.length)
    panel.append(element("p", "Datos del perfil sin declarar: " + unknowns.join(", ") + ".", "muted compact"));
  else if (!Array.isArray(unknowns))
    panel.append(element("p", "Datos del perfil sin declarar: no confirmados por el catálogo.", "muted compact"));
  const currentStatus = codeProfileStatus(catalog);
  if (currentStatus.message) panel.append(element("p", currentStatus.message, "badge warning"));
  if (!profileConfigured) {
    const link = element("a", "Configurar perfil", "button secondary");
    link.href = "#mantenimientos?" + new URLSearchParams({ tipo: "repositorios", repo: repositoryId, vista: "perfil" });
    panel.append(element("p", "Declara y confirma un perfil antes de crear el inventario.", "badge warning"),
      documentMaintenanceActions(link));
    return panel;
  }
  if (!Number.isSafeInteger(sourceRevision) || sourceRevision < 1
    || !Number.isSafeInteger(profileRevision) || profileRevision < 1) {
    panel.append(element("p", "No se recibieron revisiones válidas del origen y del perfil. Actualiza el catálogo antes de continuar.", "alert"));
    return panel;
  }
  const output = element("div", null, "review-results");
  const preview = codeButton("Previsualizar inventario local", async () => {
    if (codeOperation || signal.aborted) return;
    const url = codeRepositoryMutation("inventory/preview", source, catalog);
    if (!url) {
      output.replaceChildren(element("p", "No se recibieron las revisiones fijadas para este snapshot.", "alert"));
      return;
    }
    const controller = new AbortController();
    codeOperation = controller;
    signal.addEventListener("abort", () => controller.abort(), { once: true });
    stop.hidden = false;
    const controls = [...section.querySelectorAll("[data-code-write]:not(:disabled)")];
    for (const control of controls) control.disabled = true;
    feedback.textContent = "Enumerando localmente los bytes del snapshot fijado.";
    output.replaceChildren(element("p", "Leyendo el árbol local y comprobando el manifiesto.", "muted compact"));
    try {
      const request = {
        expectedSnapshotId: catalog.latest ?? null,
        expectedGeneration: catalog.generation ?? null,
        profile: null
      };
      const result = await api(url, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(request), signal: controller.signal
      });
      if (signal.aborted || controller.signal.aborted) return;
      if (result.repositorySnapshotId !== repositorySnapshotId
        || result.sourceRevision !== sourceRevision || result.profileRevision !== profileRevision
        || result.profileId !== profileId || result.analysisSnapshotId !== result.previewId
        || typeof result.previewId !== "string" || !/^[0-9a-f]{64}$/.test(result.previewId)) {
        output.replaceChildren(element("p", "La vista previa no coincide con el snapshot, perfil o revisiones seleccionados. No la apliques; actualiza la ficha.", "alert"));
        return;
      }
      const changes = Array.isArray(result.changes) ? result.changes : [];
      const issues = Array.isArray(result.issues) ? result.issues : [];
      output.replaceChildren(element("p", String(result.total ?? changes.length) + " cambios. Huella del perfil " + result.profileId + "."),
        element("p", result.isPartial ? "Inventario parcial. Revisa las incidencias antes de aplicar." : "Árbol local enumerado."),
        codeTable(["Ruta", "Cambio"], changes.map(change => [change.path, change.kind]), "Sin diferencias de archivos."));
      if (issues.length) output.append(codeTable(["Ruta", "Incidencia"], issues.map(issue => [issue.path, issue.reason]), ""));
      if ((result.total ?? changes.length) > changes.length)
        output.append(element("p", "Vista previa de " + changes.length + " de " + result.total + " cambios."));
      const applyUrl = codeRepositoryMutation("inventory", source, catalog);
      if (!applyUrl) {
        output.append(element("p", "Faltan revisiones para confirmar. Actualiza el catálogo antes de aplicar.", "alert"));
        return;
      }
      const apply = codeButton("Aplicar inventario revisado", () => {
        const input = {
          expectedSnapshotId: catalog.latest ?? null,
          expectedGeneration: catalog.generation ?? null,
          profile: null,
          previewId: result.previewId
        };
        void run("inventory", input, "Comprobando y aplicando el inventario local.", applied =>
          applied.alreadyKnown
            ? "El inventario local vigente ya coincide. El análisis estático sigue siendo una acción separada."
            : applied.isPartial
              ? "Inventario local parcial guardado. Revisa las incidencias; el análisis sigue separado."
              : "Inventario local guardado. El análisis estático sigue siendo una acción separada.", applyUrl);
      }, true);
      controls.push(apply);
      output.append(apply);
      feedback.textContent = "Revisa los cambios, las incidencias y la huella antes de confirmar.";
    } catch (error) {
      if (!signal.aborted) output.replaceChildren(element("p", controller.signal.aborted
        ? "Vista previa interrumpida. No se aplicó el inventario."
        : error.message, controller.signal.aborted ? "muted compact" : "alert"));
    } finally {
      if (codeOperation === controller) codeOperation = null;
      stop.hidden = true;
      if (!signal.aborted) for (const control of controls) control.disabled = false;
    }
  }, true);
  panel.append(documentMaintenanceActions(preview), output);
  return panel;
}

function codeManagedInventory(catalog, params, signal, run) {
  const form = element("section", null, "judgment-form code-profile maint-group");
  const config = catalog.configuration;
  const input = { expectedSnapshotId: catalog.latest, expectedGeneration: catalog.generation };
  const upload = params.source?.startsWith("upload:");
  const configurationRevision = upload ? config.configurationRevision ?? config.number : config.number;
  const output = element("div", null, "review-results");
  const preview = codeButton("Previsualizar inventario", async () => {
    preview.disabled = true;
    output.textContent = "Leyendo el inventario propuesto…";
    try {
      const request = upload ? { ...input, profile: null } : input;
      const result = await api(codeMutation("inventory/preview", params.source, configurationRevision), {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(request), signal
      });
      if (signal.aborted) return;
      output.replaceChildren(element("p", `${result.total} cambios. Perfil ${result.profileChanged ? "distinto" : "coincidente"}.`),
        element("p", result.isPartial ? "Inventario parcial. Revisa las incidencias antes de aplicar." : "Inventario enumerado."),
        codeTable(["Ruta", "Cambio"], result.changes.map(change => [change.path, change.kind]), "Sin diferencias de archivos."));
      if (result.issues.length) output.append(codeTable(["Ruta", "Incidencia"], result.issues.map(issue => [issue.path, issue.reason]), ""));
      if (result.total > result.changes.length) output.append(element("p", `Vista previa de ${result.changes.length} de ${result.total} cambios.`));
      output.append(codeButton("Aplicar inventario revisado", () => void run("inventory", { ...(upload ? { ...input, profile: null } : input), previewId: result.previewId },
        "Comprobando y aplicando el inventario…", applied => applied.alreadyKnown
          ? "El inventario vigente ya coincide." : "Inventario revisado guardado."), true));
    } catch (error) { if (!signal.aborted) output.textContent = error.message; }
    finally { preview.disabled = !!codeOperation; }
  }, true);
  form.append(element("h3", "Actualizar inventario"),
    element("p", upload
      ? `Configuración de perfil ${configurationRevision} · Perfil ${catalog.profile?.name ?? config.profile?.name ?? "No confirmado"}. Esta acción no ejecuta el análisis.`
      : `Configuración ${config.number} · Perfil ${config.profile.name}`), preview, output);
  return form;
}

function codeProfile(catalog, revision, run) {
  const form = element("form", null, "judgment-form code-profile maint-fields");
  const profile = revision?.profile ?? {};
  const name = codeField("Nombre del perfil", profile.name);
  name.input.required = true;
  name.input.maxLength = 120;
  const language = codeField("Versión ABL declarada", profile.languageVersion);
  const encoding = codeField("Codificación declarada", profile.encodingName);
  encoding.input.placeholder = "utf-8, utf-16le, utf-16be o ascii";
  const schema = codeField("Versión de esquema declarada", profile.schemaVersion);
  const paths = codeField("PROPATH relativo, una ruta por línea", profile.proPath?.join("\n"), true);
  paths.input.placeholder = ".";
  const defines = codeField("Defines como objeto JSON", profile.defines ? JSON.stringify(profile.defines) : "", true);
  defines.input.placeholder = "{}";
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const submit = element("button", "Inventariar carpeta", "secondary");
  submit.type = "submit";
  submit.dataset.codeWrite = "";
  submit.disabled = !!codeOperation;
  form.append(element("h3", "Perfil de inventario"),
    element("p", "Los campos en blanco se conservan como desconocidos. PROPATH se interpreta dentro de la carpeta autorizada.", "compact"),
    name.group, language.group, encoding.group, schema.group, paths.group, defines.group, submit, feedback);
  form.addEventListener("submit", event => {
    event.preventDefault();
    if (codeOperation) return;
    feedback.textContent = "";
    const optional = input => input.value.trim() || null;
    let variables = null;
    if (optional(defines.input)) {
      try { variables = JSON.parse(defines.input.value); }
      catch { feedback.textContent = "Defines requiere un objeto JSON válido."; return; }
      if (!variables || Array.isArray(variables) || typeof variables !== "object" ||
          Object.values(variables).some(value => typeof value !== "string")) {
        feedback.textContent = "Cada define requiere un nombre y un valor de texto.";
        return;
      }
    }
    const proPath = optional(paths.input)?.split(/\r?\n/).map(path => path.trim().replaceAll("\\", "/")).filter(Boolean) ?? null;
    void run("inventory", { expectedSnapshotId: catalog.latest, expectedGeneration: catalog.generation,
      profile: { name: name.input.value.trim(), languageVersion: optional(language.input), encodingName: optional(encoding.input),
        schemaVersion: optional(schema.input), proPath, defines: variables,
        ...(profile.includePathComparison == null ? {} : { includePathComparison: profile.includePathComparison }) } }, "Inventariando la carpeta autorizada…", result => result.alreadyKnown
      ? "La carpeta y el perfil coinciden con la revisión vigente."
      : result.isPartial ? "Se guardó un inventario parcial. Consulta las incidencias." : "Inventario guardado.");
  });
  return form;
}

function codeRevisionControls(catalog, current, params) {
  const panel = element("section", null, "panel code-actions");
  const selector = evaluationPicker("Revisión de código", "Elige una revisión");
  for (const item of catalog.revisions) selector.select.append(option(item.id,
    `${item.name} · ${date(item.capturedUtc)} · ${item.id.slice(0, 12)}${item.id === catalog.latest ? " · último inventario" : ""}`));
  selector.select.value = current.id;
  selector.select.addEventListener("change", () => { location.hash = codeRoute({ source: params.source,
    configuration: params.configuration, sourceRevision: params.sourceRevision,
    profileRevision: params.profileRevision, revision: selector.select.value }); });
  const before = evaluationPicker("Comparar con revisión anterior", "Sin comparación");
  for (const item of catalog.revisions.filter(item => item.id !== current.id)) before.select.append(option(item.id,
    `${item.name} · ${date(item.capturedUtc)} · ${item.id.slice(0, 12)}`));
  before.select.value = params.before ?? "";
  before.select.addEventListener("change", () => {
    location.hash = codeRoute({ ...params, before: before.select.value, diffPage: null });
  });
  panel.append(selector.group, before.group);
  return panel;
}

function codeExecutionControls(revision, run) {
  const batch = codeField("Tareas por lote (1 a 25)", 10);
  batch.input.type = "number";
  batch.input.min = 1;
  batch.input.max = 25;
  const actions = element("form", null, "code-actions maintenance-actions");
  const submit = element("button", "Analizar lote ABL", "secondary");
  submit.type = "submit";
  submit.dataset.codeWrite = "";
  submit.disabled = !!codeOperation;
  const symbolsRun = codeButton("Analizar símbolos y llamadas", () => {
    if (actions.reportValidity()) launch("symbols/run", "Analizando símbolos y llamadas…");
  }, true);
  actions.append(batch.group, submit, symbolsRun);
  actions.addEventListener("submit", event => {
    event.preventDefault();
    launch("run", "Analizando el lote ABL…");
  });
  function launch(path, start) {
    void run(path, { snapshotId: revision.id, generation: revision.generation, maxTasks: Number(batch.input.value) }, start, result => {
      const map = result.graphState ?? result.mapState;
      return `Tareas procesadas: ${result.processed}. Unidades pendientes en la etapa final: ${result.remainingUnits}. Mapa: ${statusLabel[map] ?? map}.`;
    });
  }
  return actions;
}

function codeRevisionView(revision, params, page) {
  const panel = element("section", null, "panel review-card");
  const profileStatus = codeProfileStatus(revision);
  const inventoryLabel = profileStatus.profileMismatch ? "Inventario histórico · perfil distinto"
    : profileStatus.profileUnconfirmed ? "Inventario con perfil no confirmado"
      : profileStatus.historical || revision.current === false ? "Inventario histórico"
        : revision.current === true ? "Último inventario" : "Vigencia no confirmada";
  const inventoryTone = profileStatus.profileMismatch || profileStatus.profileUnconfirmed
    || profileStatus.historical || revision.current === false ? "warning" : "good";
  panel.append(element("h2", "Inventario y tareas"),
    badge(inventoryLabel, inventoryTone),
    badge(revision.isPartial ? "Inventario parcial" : "Inventario enumerado"),
    element("p", "Revisión " + revision.id + " · Activación " + revision.generation + " · Perfil " + revision.profile.name, "compact"),
    element("p", "Huella del perfil " + revision.profileId + " · Extensiones " + revision.extensions.join(", "), "compact"));
  if (revision.sourceRevision !== undefined || revision.profileRevision !== undefined)
    panel.append(element("p", "Revisión de origen " + (revision.sourceRevision ?? "desconocida")
      + " · revisión de perfil " + (revision.profileRevision ?? "desconocida")
      + " · snapshot exterior " + (revision.repositorySnapshotId ?? "desconocido"), "muted compact"));
  if (profileStatus.message) panel.append(element("p", profileStatus.message, "badge warning"));
  else if (revision.profileMatchesConfigured === true) panel.append(element("p", "El perfil coincide con este inventario. La ejecución del análisis se refleja por tareas y resultados, no por la huella del perfil.", "muted compact"));
  const unknowns = revision.unknowns ?? revision.unknown ?? [];
  if (unknowns.length) panel.append(element("p", "Datos de perfil sin declarar: " + unknowns.join(", ") + ".", "compact"));
  if (revision.totalIssues) panel.append(element("p", `Incidencias de enumeración: ${revision.totalIssues}.`),
    codeTable(["Ruta", "Motivo"], revision.issues.map(issue => [issue.path, issue.reason]), ""));
  panel.append(element("h3", "Etapas de análisis"),
    codeTable(["Etapa", "Tareas por estado", "Mapa"], revision.phases.map(phase => [
      phase.name, phase.total ? Object.entries(phase.states).map(([key, count]) => `${statusLabel[key] ?? key}: ${count}`).join(" · ")
        : "Pendiente de preparar", phase.mapState ? statusLabel[phase.mapState] ?? phase.mapState : "Pendiente de preparar"
    ]), ""));
  if (revision.graph) {
    const graph = revision.graph;
    panel.append(element("p", `${codeMapStatusLabel(graph.current, profileStatus)}: ${graph.nodes} unidades, ${graph.edges} referencias y ${graph.cycles} ciclos textuales.`, "compact"));
  } else panel.append(element("p", "Mapa pendiente de publicación.", "compact"));
  panel.append(codeLink("Explorar símbolos y llamadas", { source: params.source, revision: revision.id, symbols: 1,
    configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Comparar expedientes", { source: params.source, revision: revision.id,
    comparisons: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Inspeccionar configuración .pf", { source: params.source, revision: revision.id,
    parameterFiles: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Revisar manejo de errores", { source: params.source, revision: revision.id,
    errorFlow: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Buscar candidatos entre expedientes", { source: params.source, revision: revision.id,
    candidateSearch: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Buscar contenido", { source: params.source, revision: revision.id,
    textSearch: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Construir includes", { source: params.source, revision: revision.id,
    includesProfile: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Mantener esquemas .df", { source: params.source, revision: revision.id,
    schemas: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Expedientes de candidatos de ingesta", { source: params.source, revision: revision.id,
    ingestionDossiers: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params) || /^repo:/.test(params.source ?? "")) panel.append(codeLink("Explorar linaje de datos", { source: params.source, revision: revision.id,
    lineage: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  if (isManagedExploration(params)) panel.append(codeLink("Preguntar por un item de menú", { source: params.source, revision: revision.id,
    menuBusiness: 1, configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));

  const search = element("form", null, "code-actions");
  const filter = codeField("Buscar ruta en esta revisión", params.filter);
  filter.input.maxLength = 120;
  const button = element("button", "Filtrar rutas", "secondary");
  button.type = "submit";
  search.append(filter.group, button);
  search.addEventListener("submit", event => {
    event.preventDefault();
    location.hash = codeRoute({ ...params, filter: filter.input.value.trim(), page: null, unit: null, unitPage: null });
  });
  panel.append(search, element("h3", `Inventario (${revision.totalEntries})`),
    codeTable(["Unidad", "Estado", "Bytes", "Detalle"], revision.entries.map(entry => [
      entry.analyzable ? codeLink(entry.path, { ...params, unit: entry.path, unitPage: null }) : entry.path,
      entry.state, entry.bytes, entry.reason ?? (entry.analyzable ? "Abrir análisis y evidencia" : "Solo inventario")
    ]), "No hay unidades para este filtro."),
    element("h3", `Tareas (${revision.totalTasks})`),
    codeTable(["Unidad / tarea", "Estado", "Intentos", "Motivo y resultado"], revision.tasks.map(task => [
      [task.unitPath, task.kind].filter(Boolean).join(" · "), statusLabel[task.effectiveState] ?? task.effectiveState,
      `${task.attempts}/${task.maxAttempts}`, [task.result ?? task.reason, ...task.blockers,
        task.leaseUntilUtc ? "Arrendamiento hasta " + date(task.leaseUntilUtc) : null].filter(Boolean).join(" · ")
    ]), "Las tareas de análisis se crean al iniciar un lote."),
    codePages(params, "page", page, revision.pageSize, Math.max(revision.totalEntries, revision.totalTasks)));
  return panel;
}

function codeUnitView(unit, params, page, revision) {
  const panel = element("section", null, "panel review-card");
  const profileStatus = codeProfileStatus(unit, revision);
  panel.append(element("h2", unit.path), codeLink("Volver al inventario", { ...params, unit: null, unitPage: null }),
    element("p"), codeLink("Explorar símbolos de esta unidad", { source: params.source, revision: params.revision, symbols: 1, symQ: unit.path,
      configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));
  if (profileStatus.message) panel.append(element("p", profileStatus.message, "badge warning"));
  if (!unit.resultId) {
    panel.append(element("p", "La unidad todavía carece de un resultado en esta activación."));
    return panel;
  }
  panel.append(badge(codeResultStatusLabel(unit.current, profileStatus), codeResultStatusTone(unit.current, profileStatus)),
    badge(unit.complete ? "Extracción textual terminada" : "Extracción parcial"),
    element("p", `Intento ${unit.attempt} · Codificación ${unit.encoding ?? "sin determinar"} · Tokens ${unit.tokens}.`, "compact"),
    element("h3", `Referencias (${unit.totalReferences})`),
    codeTable(["Tipo", "Referencia / destino", "Enlace", "Evidencia"], unit.references.map(ref => [
      ref.kind, ref.to ?? ref.target, [ref.binding ?? "Mapa pendiente", ref.contextDependent ? "Depende del contexto" : null].filter(Boolean).join(" · "),
      documentCodeEvidenceActions(ref.evidenceId, params, params.configuration)
    ]), "La extracción no registró referencias en esta página."),
    element("h3", `Diagnósticos (${unit.totalDiagnostics})`),
    codeTable(["Código", "Detalle"], unit.diagnostics.map(item => [item.code, item.message]), "Sin diagnósticos en esta página."),
    codePages(params, "unitPage", page, unit.pageSize, Math.max(unit.totalReferences, unit.totalDiagnostics)));
  return panel;
}

function symbolKind(kind) {
  return ({ Main: "Unidad", Procedure: "Procedimiento", Function: "Función", FunctionForward: "Función FORWARD",
    Parameter: "Parámetro", Variable: "Variable", Buffer: "Buffer" })[kind] ?? kind;
}

function symbolLink(symbol, params) {
  return codeLink(symbol.kind === "Main" ? symbol.name : `${symbol.name} · ${symbol.unit}`,
    { ...params, symbols: 1, symbol: symbol.id, relationPage: null, unit: null, unitPage: null });
}

function symbolEvidence(id, params, label = "Ver evidencia") {
  const actions = documentCodeEvidenceActions(id, params, params.configuration);
  const open = actions.firstElementChild;
  if (open) open.textContent = label;
  return actions;
}

function relationLabel(kind) {
  const labels = {
    Contains: "Contiene", Declares: "Declara", ExternalCandidate: "Llamada externa candidata",
    "Call:UniqueLocalDefinition": "Llamada con coincidencia local", "Call:External": "Llamada externa sin enlace",
    "Call:Ambiguous": "Llamada ambigua", "Call:Unresolved": "Llamada sin resolver",
    "Call:ContextDependent": "Llamada dependiente del contexto", "Call:Dynamic": "Llamada dinámica"
  };
  return labels[kind] ?? kind;
}

function symbolRelations(rows, params, empty) {
  return codeTable(["Origen", "Relación", "Destino", "Evidencia"], rows.map(row => {
    const links = element("div", null, "code-actions");
    links.append(symbolEvidence(row.evidenceId, params));
    if (row.contract) links.append(element("span",
      `Contrato RUN acotado: ${row.contract.status} · cantidad ${row.contract.count}`, "compact"),
      symbolEvidence(row.contract.evidenceId, params, "Ver evidencia del contrato"));
    return [
      row.from ? symbolLink(row.from, params) : row.unknownScope ? "Ámbito desconocido" : "Origen fuera de la vista",
      relationLabel(row.kind),
      row.to ? symbolLink(row.to, params) : row.hiddenDestination ? "Candidato sin lectura disponible" : row.targetName ?? "Desconocido",
      links
    ];
  }), empty);
}

function codeSymbolView(detail, params, page, profileRevision) {
  const { symbol } = detail;
  const profileStatus = codeProfileStatus(profileRevision);
  const card = element("section", null, "panel review-card");
  card.append(element("h2", symbol.name), badge(symbolKind(symbol.kind)),
    badge(codeResultStatusLabel(symbol.current, profileStatus), codeResultStatusTone(symbol.current, profileStatus)),
    badge(symbol.complete ? "Extracción estructural terminada" : "Extracción parcial"),
    element("p", `Unidad ${symbol.unit} · Activación ${detail.generation}.`, "compact"),
    codeLink("Abrir unidad del inventario", { source: params.source, revision: params.revision, unit: symbol.unit,
      configuration: params.configuration, sourceRevision: params.sourceRevision, profileRevision: params.profileRevision }));
  if (profileStatus.message) card.append(element("p", profileStatus.message, "badge warning"));
  const evidence = element("div", null, "code-actions");
  if (detail.evidenceId) evidence.append(symbolEvidence(detail.evidenceId, params, "Ver evidencia de la declaración"));
  if (detail.bodyEvidenceId) evidence.append(symbolEvidence(detail.bodyEvidenceId, params, "Ver rango del cuerpo"));
  card.append(evidence);
  if (detail.routine) card.append(element("p",
    `${detail.routine.isDefinition ? "Definición" : "Declaración"} · ${detail.routine.closed ? "cierre textual reconocido" : "cierre pendiente"}${detail.routine.returnType ? " · retorno " + detail.routine.returnType : ""}.`));
  if (detail.declaration) card.append(element("p", [
    detail.declaration.typeName ?? "Tipo sin determinar", detail.declaration.direction, detail.declaration.targetName,
    detail.declaration.detailsComplete ? "Detalles textuales completos" : "Detalles parciales"
  ].filter(Boolean).join(" · ")));
  card.append(element("h3", `Salientes (${detail.outgoingCount})`),
    symbolRelations(detail.outgoing, params, "Sin relaciones salientes en esta página."),
    element("h3", detail.incomingCount === null ? "Entrantes pendientes del mapa" : `Entrantes (${detail.incomingCount})`));
  if (detail.incomingCount === null) card.append(element("p", "El mapa de esta activación todavía no está disponible para explorar relaciones entrantes."));
  else card.append(symbolRelations(detail.incoming, params, "Sin relaciones entrantes en esta página."));
  if (detail.cycles.length) {
    const list = element("ul");
    for (const group of detail.cycles) {
      const item = element("li");
      for (const member of group) item.append(symbolLink(member, params), " ");
      list.append(item);
    }
    card.append(element("h3", "Ciclos de coincidencias locales"), list);
  }
  if (detail.diagnostics.length) card.append(element("h3", "Diagnósticos de la unidad"),
    codeTable(["Código", "Detalle"], detail.diagnostics.map(item => [item.code, item.message]), ""));
  card.append(codePages(params, "relationPage", page, detail.pageSize, Math.max(detail.outgoingCount, detail.incomingCount ?? 0)));
  return card;
}

async function showCodeSymbols(container, root, params, signal, profileRevision) {
  const page = Number(params.symbolPage ?? 0);
  const resultsUrl = codeApiUrl(root + "/symbols", params, { page, q: params.symQ ?? "" });
  if (!resultsUrl) throw new Error("No se recibieron revisiones vigentes para consultar símbolos.");
  const results = await api(resultsUrl, { signal });
  if (signal.aborted) return;
  const profileStatus = codeProfileStatus(profileRevision);
  const mapStatus = results.canFollowMap ? codeMapStatusLabel(results.current, profileStatus)
    : "Mapa pendiente u obsoleto. Se muestran las extracciones disponibles por unidad.";
  const card = element("section", null, "panel review-card");
  const search = element("form", null, "code-actions");
  const field = codeField("Buscar símbolo o unidad", params.symQ);
  field.input.maxLength = 120;
  const submit = element("button", "Buscar símbolos", "secondary");
  submit.type = "submit";
  search.append(field.group, submit);
  search.addEventListener("submit", event => {
    event.preventDefault();
    location.hash = codeRoute({ ...params, symbols: 1, symQ: field.input.value.trim(), symbol: null, symbolPage: null, relationPage: null });
  });
  card.append(element("h2", "Símbolos y llamadas"), search,
    element("p", mapStatus, "compact"),
    element("p", `Resultados: ${results.total}.`, "compact"),
    codeTable(["Símbolo", "Tipo", "Unidad", "Estado"], results.symbols.map(item => [
      symbolLink(item, params), symbolKind(item.kind), item.unit,
      `${codeResultStatusLabel(item.current, profileStatus)} · ${item.complete ? "Extracción terminada" : "Parcial"}`
    ]), "No se encontraron símbolos disponibles para esta búsqueda."),
    codePages(params, "symbolPage", page, results.pageSize, results.total));
  if (profileStatus.message) card.append(element("p", profileStatus.message, "badge warning"));
  container.append(card);
  if (params.symbol) {
    const relationPage = Number(params.relationPage ?? 0);
    const detailUrl = codeApiUrl(root + "/symbols/" + encodeURIComponent(params.symbol), params, { page: relationPage });
    if (!detailUrl) throw new Error("No se recibieron revisiones vigentes para consultar el símbolo.");
    const detail = await api(detailUrl, { signal });
    if (!signal.aborted) container.append(codeSymbolView(detail, params, relationPage, profileRevision));
    if (!signal.aborted && results.current && results.canFollowMap) showCodeSymbolDependencies(container,params,{id:params.revision,generation:results.generation},signal,params.symbol);
  }
}

async function loadCode(route = navigationRoute().params) {
  clearCodePage();
  const controller = new AbortController();
  codePage = controller;
  const { signal } = controller;
  const area = byId("code-body");
  const status = byId("code-status");
  const cotejoRoute = route.has("cotejo");
  const routeSource = route.get("source");
  if (route.getAll("synthesis").length > 1 || (route.has("synthesis") && route.get("synthesis") !== "1")) {
    status.textContent = "La subvista de síntesis requiere una única selección synthesis=1. Corrige el enlace sin sustituir la revisión.";
    return;
  }
  if (route.getAll("synthesis").length && route.getAll("evaluations").length) {
    status.textContent = "El enlace no puede abrir a la vez síntesis y evaluación. Elige una subvista explícita.";
    return;
  }
  const synthesisView = route.get("synthesis") === "1";
  if (synthesisView) {
    const duplicate = ["source", "configuration", "revision", "explorationResult", "ruleCandidateReportId", "memberAssignmentMapId"]
      .find(name => route.getAll(name).length > 1);
    if (duplicate) {
      status.textContent = "El enlace de síntesis repite " + duplicate + ". Corrige la URL; no se elegirá una revisión o reporte.";
      return;
    }
  }
  if (route.getAll("evaluations").length > 1 || (route.has("evaluations") && route.get("evaluations") !== "1")) {
    status.textContent = "La subvista de evaluación requiere una única selección evaluations=1. Corrige el enlace sin sustituir la revisión.";
    return;
  }
  const evaluationView = route.get("evaluations") === "1";
  if (route.has("queueView")) area.append(documentMaintenanceActions(codeReviewQueueLink(Object.fromEntries(route))));
  const repositoryRoute = /^repo:([^:]+):([^:]+)$/.test(routeSource ?? "");
  if (repositoryRoute) {
    const duplicate = ["sourceRevision", "profileRevision", "configuration"].find(name => route.getAll(name).length > 1);
    if (duplicate) {
      status.textContent = "El enlace de repositorio repite " + duplicate + ". Corrige la URL; no se elegirá una revisión.";
      return;
    }
    const requestedSourceRevision = Number(route.get("sourceRevision"));
    const requestedProfileRevision = Number(route.get("profileRevision"));
    if (!route.has("sourceRevision") || !route.has("profileRevision")
      || !Number.isSafeInteger(requestedSourceRevision) || requestedSourceRevision < 1
      || !Number.isSafeInteger(requestedProfileRevision) || requestedProfileRevision < 1) {
      status.textContent = "El enlace del snapshot no fija sourceRevision y profileRevision válidas. No se sustituirán revisiones ausentes automáticamente.";
      codeRepositoryRefreshAction(area, Object.fromEntries(route.entries()), signal);
      return;
    }
    if (route.has("configuration") && route.get("configuration") !== route.get("sourceRevision")) {
      status.textContent = "configuration no coincide con sourceRevision en este enlace. No se sustituirá ninguna revisión automáticamente.";
      codeRepositoryRefreshAction(area, Object.fromEntries(route.entries()), signal);
      return;
    }
  }
  status.textContent = "Leyendo la fuente de código…";
  try {
    if (cotejoRoute) {
      const fixedParameters = ["cotejo", "source", "configuration", "sourceRevision", "profileRevision", "revision", "codeEvidence", "documentResult", "documentTerm", "documentOffset", "documentKey", "documentCitation"];
      const duplicated = fixedParameters.find(name => route.getAll(name).length > 1);
      if (duplicated) {
        status.textContent = "El enlace de cotejo repite el parámetro " + duplicated + ". Corrige la URL; no se resolverá ninguna selección.";
        return;
      }
      if (route.get("cotejo") !== "1") {
        status.textContent = "El valor del parámetro cotejo no es válido. Vuelve a abrirlo desde una evidencia de código.";
        return;
      }
      if (!route.has("revision") || !route.get("revision")) {
        status.textContent = "El enlace de cotejo no fija un snapshot de análisis. No se usará la revisión más reciente como reemplazo.";
        return;
      }
      if (!route.has("codeEvidence") || !route.get("codeEvidence")) {
        status.textContent = "El enlace de cotejo no fija una evidencia de código. No se elegirá otra evidencia automáticamente.";
        return;
      }
      if (route.has("source") && !route.get("source")) {
        status.textContent = "El parámetro source del enlace está vacío. Corrige la fuente fijada; no se usará código local como reemplazo.";
        return;
      }
      if (route.has("configuration") && !route.get("configuration")) {
        status.textContent = "El parámetro configuration del enlace está vacío. Corrige la configuración fijada; no se usará otra automáticamente.";
        return;
      }
      const sourceValue = route.get("source");
      if (sourceValue?.startsWith("upload:") && !/^upload:([^:]+):([^:]+)$/.test(sourceValue)) {
        status.textContent = "La referencia de carga fijada en source es inválida. No se interpretará como una fuente gestionada.";
        return;
      }
      if (sourceValue?.startsWith("repo:") && !/^repo:([^:]+):([^:]+)$/.test(sourceValue)) {
        status.textContent = "La referencia de repositorio fijada en source es inválida. No se interpretará como una fuente gestionada.";
        return;
      }
      const uploadSource = /^upload:([^:]+):([^:]+)$/.test(sourceValue ?? "");
      const repositorySource = /^repo:([^:]+):([^:]+)$/.test(sourceValue ?? "");
      const managedSource = Boolean(sourceValue) && !uploadSource && !repositorySource;
      if (route.has("configuration") && !managedSource && !uploadSource && !repositorySource) {
        status.textContent = "configuration solo aplica a una fuente gestionada, carga o snapshot de repositorio fijado en source. Corrige la URL; no se ignorará el parámetro.";
        return;
      }
      if (repositorySource && route.has("configuration")
        && route.get("configuration") !== route.get("sourceRevision")) {
        status.textContent = "configuration no coincide con sourceRevision en este enlace de repositorio. Corrige la URL; no se sustituirá ninguna revisión.";
        return;
      }
      if (managedSource && !route.has("configuration")) {
        status.textContent = "El enlace no fija la configuración de la fuente gestionada. Vuelve a iniciarlo desde la evidencia seleccionada.";
        return;
      }
    }
    const { evidence, ...params } = Object.fromEntries(route.entries());
    if ((route.has("reviewTargetType") || route.has("reviewTargetId"))
      && (!isManagedExploration(params) || !params.revision || !params.explorationResult || !params.reviewTargetId
        || !["candidate", "openQuestion"].includes(params.reviewTargetType))) {
      status.textContent = "El enlace debe fijar la fuente, la revisión, el análisis y el elemento exactos.";
      return;
    }
    const repository = /^repo:([^:]+):([^:]+)$/.exec(params.source ?? "");
    const requestedSourceRevision = repository ? Number(params.sourceRevision) : null;
    const requestedProfileRevision = repository ? Number(params.profileRevision) : null;
    if (repository && (!Number.isSafeInteger(requestedSourceRevision) || requestedSourceRevision < 1
      || !Number.isSafeInteger(requestedProfileRevision) || requestedProfileRevision < 1)) {
      status.textContent = "El enlace del snapshot no fija sourceRevision y profileRevision válidas. No se sustituirán revisiones ausentes automáticamente.";
      codeRepositoryRefreshAction(area, Object.fromEntries(route.entries()), signal);
      return;
    }
    const upload = /^upload:([^:]+):([^:]+)$/.exec(params.source ?? "");
    const catalogUrl = codeApiUrl("", params);
    if (!catalogUrl) {
      status.textContent = "No se recibieron revisiones vigentes para consultar este snapshot.";
      return;
    }
    const catalog = await api(catalogUrl, { signal });
    if (signal.aborted) return;
    if (repository && (catalog.sourceRevision !== requestedSourceRevision
      || catalog.profileRevision !== requestedProfileRevision)) {
      status.textContent = "Las revisiones fijadas no coinciden con el catálogo actual. El enlace queda histórico; actualiza las revisiones de expectativa solo mediante la acción explícita.";
      codeRepositoryRefreshAction(area, params, signal);
      return;
    }
    const availability = {
      NotConfigured: "Autoriza una carpeta local de código al iniciar la aplicación con --code-root.",
      Missing: "La carpeta de código configurada no está disponible.",
      Denied: "La cuenta local carece de permiso de lectura para esta carpeta.",
      Unavailable: "La carpeta no se puede enumerar con seguridad."
    };
    if (catalog.availability !== "Ready") {
      status.textContent = repository ? (availability[catalog.availability] ?? "El snapshot fijado no está disponible.")
        : availability[catalog.availability] ?? "La fuente de código no está disponible.";
      return;
    }
    const managedSource = Boolean(params.source) && !upload && !repository;
    const effectiveUploadConfiguration = upload
      ? catalog.configuration?.configurationRevision ?? catalog.configuration?.number ?? null : null;
    if (managedSource && !route.has("configuration") && catalog.configuration?.number !== null && catalog.configuration?.number !== undefined)
      params.configuration = String(catalog.configuration.number);
    if (upload && !route.has("configuration") && effectiveUploadConfiguration != null)
      params.configuration = String(effectiveUploadConfiguration);
    const configurationToSend = managedSource
      ? (route.has("configuration") ? route.get("configuration") : params.configuration ?? null)
      : upload
        ? (route.has("configuration") ? route.get("configuration") : params.configuration ?? null)
      : null;
    const expectedConfiguration = managedSource
      ? Number(configurationToSend)
      : upload ? Number(configurationToSend)
        : repository ? requestedSourceRevision : null;
    const uploadConfigurationIsStale = upload && route.has("configuration")
      && (!Number.isSafeInteger(expectedConfiguration) || expectedConfiguration < 1
        || effectiveUploadConfiguration == null || expectedConfiguration !== Number(effectiveUploadConfiguration));
    if (cotejoRoute && managedSource && (!Number.isSafeInteger(expectedConfiguration) || expectedConfiguration < 1)) {
      status.textContent = "La configuración de la fuente gestionada no es válida. No se iniciará el cotejo.";
      return;
    }
    if (cotejoRoute && managedSource && catalog.configuration?.number !== null
      && catalog.configuration?.number !== undefined && catalog.configuration.number !== expectedConfiguration) {
      status.textContent = "La configuración fijada no coincide con la que devuelve el catálogo actual. No se sustituyó la configuración ni se inició el cotejo.";
      return;
    }
    if (cotejoRoute && upload && uploadConfigurationIsStale) {
      status.textContent = "La configuración fijada para esta carga no coincide con la configuración actual. No se sustituyó ni se inició el cotejo.";
      return;
    }
    if (cotejoRoute && (upload || repository)
      && (!Number.isSafeInteger(expectedConfiguration) || expectedConfiguration < 1)) {
      status.textContent = "El catálogo de la carga o del snapshot de repositorio no devolvió una configuración verificable. No se inventará una.";
      return;
    }
    if (cotejoRoute && repository && (!route.has("sourceRevision") || !route.has("profileRevision"))) {
      status.textContent = "El cotejo no fija sourceRevision y profileRevision para el snapshot. Vuelve a iniciarlo desde la evidencia elegida.";
      return;
    }
    const source = element("section", null, "panel code-source");
    source.append(element("h2", repository ? "Snapshot de repositorio" : upload ? "Revisión de código cargada" : "Carpeta autorizada"),
      element("p", repository ? (catalog.repositoryUrl ?? catalog.url ?? "Repositorio fijado a un commit") : catalog.folder),
      element("p", codeScope, "compact"));
    if (uploadConfigurationIsStale) source.append(element("p",
      "La URL fija una configuración anterior o inválida. Se conserva la consulta histórica; los enlaces de evidencia comprobarán esa configuración y no se sustituirá silenciosamente.", "badge warning"));
    if (repository) {
      source.append(element("p", "Snapshot local: " + repository[2]
        + " · commit " + (catalog.commit ?? "desconocido"), "compact"),
      element("p", "Origen: " + repositoryProviderName(catalog.provider), "muted compact"),
      element("p", "Revisión de origen " + (catalog.sourceRevision ?? "desconocida")
        + " · perfil " + (catalog.profileRevision ?? "desconocida"), "compact"),
      element("p", "Huella del perfil: " + (catalog.profileConfigured === true ? catalog.profileId ?? "No confirmada" : "No confirmada")
        + " · " + (catalog.profileConfigured === true ? catalog.profile?.name ?? "Perfil confirmado" : "Perfil desconocido"), "compact"));
      const unknowns = catalog.unknowns;
      if (Array.isArray(unknowns) && unknowns.length) source.append(element("p", "Datos del perfil sin declarar: " + unknowns.join(", ") + ".", "muted compact"));
      else if (!Array.isArray(unknowns)) source.append(element("p", "Datos del perfil sin declarar: no confirmados por el catálogo.", "muted compact"));
      const profileStatus = codeProfileStatus(catalog);
      if (profileStatus.message) source.append(element("p", profileStatus.message, "badge warning"));
      source.append(element("p", "El análisis ABL disponible es estático y textual; no valida el comportamiento general del lenguaje ni acredita OpenEdge/AVM.", "muted compact"));
    }
    area.append(source);
    params.revision ??= repository ? catalog.readLatest : catalog.latest;
    if (repository) {
      params.sourceRevision = String(requestedSourceRevision);
      params.profileRevision = String(requestedProfileRevision);
    }
    if (!params.revision) {
      status.textContent = repository ? "Este snapshot aún no tiene un inventario disponible."
        : "Todavía no hay inventario.";
      return;
    }
    const page = Number(params.page ?? 0);
    const root = "/revisions/" + encodeURIComponent(params.revision);
    const revisionUrl = codeApiUrl(root, params, { page, filter: params.filter ?? "" });
    if (!revisionUrl) throw new Error("No se recibieron revisiones vigentes para abrir el inventario.");
    const revision = await api(revisionUrl, { signal });
    if (signal.aborted) return;
    if (cotejoRoute && revision.id !== route.get("revision")) {
      status.textContent = "La respuesta no coincide con el snapshot de análisis fijado. No se sustituirá por otra revisión.";
      return;
    }
    if (params.reviewTargetId || params.sourceHistory === "1") {
      status.textContent = "";
      await loadCodeDiscovery(area, params, revision, signal);
      return;
    }
    if (evaluationView) {
      const host = byId("code-evaluations-host");
      const grid = byId("code-exploration-grid");
      if (!managedSource || !Number.isSafeInteger(expectedConfiguration) || expectedConfiguration < 1) {
        status.textContent = "La evaluación F2 requiere una fuente de código gestionada y su configuración fijada. No se usará una fuente local, carga o repositorio como sustituto.";
        return;
      }
      if (!window.codeEvaluations || !host || !grid) {
        status.textContent = "La subvista de evaluación no está disponible en esta versión.";
        return;
      }
      const backParams = {
        source: params.source,
        configuration: String(expectedConfiguration),
        revision: revision.id
      };
      grid.hidden = true;
      const rendered = window.codeEvaluations.render(host, {
        source: params.source,
        snapshotId: revision.id,
        profileId: revision.profileId,
        generation: revision.generation,
        configuration: expectedConfiguration,
        historical: revision.current !== true,
        basePath: codeApi(params.source),
        signal,
        onBack: () => { location.hash = codeRoute(backParams); }
      });
      if (!rendered) {
        grid.hidden = false;
        status.textContent = "No hay una combinación verificable de fuente, snapshot, perfil, generación y configuración para esta evaluación.";
      } else status.textContent = "";
      return;
    }
    if (synthesisView) {
      const host = byId("code-abl-synthesis-host");
      const grid = byId("code-exploration-grid");
      const reportId = route.get("ruleCandidateReportId");
      if (!managedSource || !Number.isSafeInteger(expectedConfiguration) || expectedConfiguration < 1
        || !route.has("configuration") || !route.has("revision") || revision.id !== route.get("revision")
        || revision.current !== true
        || (catalog.configuration?.number != null && catalog.configuration.number !== expectedConfiguration)
        || !params.explorationResult || !reportId) {
        status.textContent = "La síntesis requiere una fuente gestionada, configuración, snapshot, exploración y reporte exactos. No se elegirán sustitutos.";
        return;
      }
      if (!window.codeAblSynthesis || !host || !grid) {
        status.textContent = "La subvista de síntesis ABL no está disponible en esta versión.";
        return;
      }
      const backParams = {
        source: params.source,
        configuration: String(expectedConfiguration),
        revision: revision.id,
        explorationResult: params.explorationResult,
        ruleCandidateReportId: reportId,
        memberAssignmentMapId: params.memberAssignmentMapId
      };
      grid.hidden = true;
      host.hidden = false;
      const rendered = window.codeAblSynthesis.render(host, {
        source: params.source,
        snapshotId: revision.id,
        profileId: revision.profileId,
        generation: revision.generation,
        configuration: expectedConfiguration,
        exploreResultId: params.explorationResult,
        ruleCandidateReportId: reportId,
        memberAssignmentMapId: params.memberAssignmentMapId ?? null,
        basePath: codeApi(params.source),
        signal,
        onBack: () => { location.hash = codeRoute(backParams); }
      });
      if (!rendered) {
        host.hidden = true;
        grid.hidden = false;
        status.textContent = "No hay una combinación verificable de fuente, snapshot, exploración y reporte para esta síntesis.";
      } else status.textContent = "";
      return;
    }
    byId("code-exploration-grid").hidden = false;
    area.append(codeRevisionControls(catalog, revision, params));
    if (managedSource && Number.isSafeInteger(expectedConfiguration) && expectedConfiguration > 0 && window.codeEvaluations) {
      const evaluationLink = element("a", "Abrir evaluación F2", "button secondary");
      evaluationLink.id = "code-evaluations-launch";
      evaluationLink.href = codeRoute({ source: params.source, configuration: String(expectedConfiguration),
        revision: revision.id, evaluations: "1" });
      area.append(evaluationLink);
    }
    if (cotejoRoute) byId("code-evidence-title").textContent = "Evidencia seleccionada";
    if (!route.has("revision")) window.history.replaceState(window.history.state, "", codeRoute(params));
    const extra = element("div", null, "review-results");
    area.append(extra, codeRevisionView(revision, params, page));
    void loadCodeDiscovery(extra, params, revision, signal);
    if (params.before) {
      const diffPage = Number(params.diffPage ?? 0);
      const diffUrl = codeApiUrl("/diff", params, { before: params.before, after: revision.id, page: diffPage });
      if (!diffUrl) throw new Error("No se recibieron revisiones vigentes para comparar inventarios.");
      const diff = await api(diffUrl, { signal });
      const card = element("section", null, "panel review-card");
      card.append(element("h2", "Diferencias entre revisiones"),
        element("p", `${diff.total} cambios de inventario. Perfil ${diff.profileChanged ? "distinto" : "coincidente"}.`));
      if (diff.aPartial || diff.bPartial) card.append(element("p", "La comparación incluye un inventario parcial."));
      card.append(codeTable(["Ruta", "Cambio"], diff.changes.map(row => [row.path, row.kind]), "Sin diferencias en esta página."),
        codePages(params, "diffPage", diffPage, diff.pageSize, diff.total));
      extra.append(card);
    }
    if (params.unit) {
      const unitPage = Number(params.unitPage ?? 0);
      const unitUrl = codeApiUrl(root + "/unit", params, { path: params.unit, page: unitPage });
      if (!unitUrl) throw new Error("No se recibieron revisiones vigentes para consultar esta unidad.");
      const unit = await api(unitUrl, { signal });
      extra.append(codeUnitView(unit, params, unitPage, revision));
      if (evidence && !signal.aborted) {
        void codeOpenEvidence({ resultId: params.revision, id: evidence }, params, signal);
      }
    }
    if (params.symbols || params.symbol) await showCodeSymbols(extra, root, params, signal, revision);
    if (params.comparisons && !signal.aborted) await showCodePackageComparisons(extra, params, revision, signal);
    if (params.parameterFiles && !signal.aborted) await showCodeParameterFiles(extra, params, revision, signal);
    if (params.errorFlow && !signal.aborted) await showCodeErrorFlow(extra, params, revision, signal);
    if (params.candidateSearch && !signal.aborted) await showCodeCandidateSearch(extra, params, revision, signal);
    if (params.textSearch && !signal.aborted) await showCodeTextSearch(extra, params, revision, signal);
    if (params.includesProfile && !signal.aborted) await showCodeIncludesProfile(extra, params, revision, signal);
    if (params.ingestionDossiers && !signal.aborted) await showCodeIngestionDossiers(extra, params, revision, signal);
    if (params.schemaUses && !signal.aborted) await showCodeSchemaUses(extra, params, revision, signal);
    if (params.schemas && !signal.aborted) await showCodeSchemaMaintenance(extra, params, revision, signal);
    if (params.lineage && !signal.aborted) await showCodeDataLineage(extra, params, revision, signal);
    if (params.menuBusiness && !signal.aborted) await showCodeMenuBusiness(extra, params, revision, signal);
    if (cotejoRoute && !signal.aborted) {
      await loadDocumentCodeEvidence(extra, route, {
        source: params.source,
        configurationToSend: repository ? requestedSourceRevision : configurationToSend,
        expectedConfiguration,
        sourceRevision: repository ? requestedSourceRevision : null,
        profileRevision: repository ? requestedProfileRevision : null,
        snapshotId: revision.id,
        codeEvidenceId: route.get("codeEvidence"),
        sourceDescription: repository ? ((catalog.repositoryUrl ?? catalog.url ?? "Repositorio fijado") + " · commit " + (catalog.commit ?? repository[2]))
          : upload ? ((catalog.name ?? upload[1]) + " · revisión externa " + upload[2])
          : catalog.folder ?? (params.source ? "Fuente gestionada " + params.source : "Código local autorizado")
      }, signal);
    }
    status.textContent = "";
  } catch (error) {
    if (!signal.aborted) {
      status.textContent = error.message;
      const params = Object.fromEntries(route.entries());
      if (/^repo:([^:]+):([^:]+)$/.test(params.source ?? "")) codeRepositoryRefreshAction(area, params, signal);
    }
  }
}
