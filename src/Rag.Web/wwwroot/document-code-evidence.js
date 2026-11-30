"use strict";

let documentCodeEvidenceGeneration = 0;

function clearDocumentCodeEvidence() {
  documentCodeEvidenceGeneration++;
}

function documentCodeEvidenceNavigate(params, changes = {}) {
  const next = new URLSearchParams(params);
  for (const [name, value] of Object.entries(changes)) {
    if (value === null || value === undefined) next.delete(name);
    else next.set(name, String(value));
  }
  location.hash = "#codigo" + (next.size ? "?" + next : "");
}

function documentCodeEvidenceActions(evidenceId, params, configuration) {
  const actions = element("div", null, "code-actions compact");
  const open = codeButton("Ver evidencia", () => codeOpenEvidence(
    { resultId: params.revision, id: evidenceId }, params));
  const compareParams = { ...params, cotejo: "1", codeEvidence: evidenceId };
  if (configuration !== null && configuration !== undefined && configuration !== "")
    compareParams.configuration = String(configuration);
  const compare = element("a", "Cotejar con cita documental", "button");
  compare.href = codeRoute(compareParams);
  actions.append(open, compare);
  return actions;
}

function documentCodeEvidenceAppendDetails(host, pairs) {
  const detail = element("dl");
  for (const [label, value] of pairs) {
    detail.append(element("dt", label), element("dd", value === null || value === undefined || value === "" ? "Sin dato" : String(value)));
  }
  host.append(detail);
}

function documentCodeEvidenceStateText(value) {
  return value === true ? "Sí" : value === false ? "No" : value === null || value === undefined ? "Desconocido" : String(value);
}

function documentCodeEvidenceLocation(location) {
  const csvLocator = window.documentCsvEvidence?.locatorOf(location);
  if (csvLocator) return window.documentCsvEvidence.format(csvLocator, location);
  const docxLocator = window.documentDocxEvidence?.locatorOf(location);
  if (docxLocator) return window.documentDocxEvidence.format(docxLocator);
  if (Number.isInteger(location?.pdfPage)) return "Página PDF " + location.pdfPage;
  if (Number.isInteger(location?.page)) return "Página " + location.page;
  if (Number.isInteger(location?.byteOffset))
    return "Byte " + location.byteOffset + " · " + (location.byteLength ?? 0) + " bytes";
  return "Sin localizador físico";
}

function documentCodeEvidenceStatus(host, message, tone = "") {
  const status = element("p", message, tone ? "alert " + tone : "compact");
  status.setAttribute("role", "status");
  host.append(status);
  return status;
}

function documentCodeEvidenceReturnLink(params) {
  const next = new URLSearchParams(params);
  for (const name of ["cotejo", "codeEvidence", "documentResult", "documentTerm", "documentOffset", "documentKey", "documentCitation"])
    next.delete(name);
  const link = element("a", "Volver a la evidencia de código", "button");
  link.href = "#codigo" + (next.size ? "?" + next : "");
  return link;
}

function documentCodeEvidenceKnowledgeLink(resultId, key) {
  const query = new URLSearchParams({ result: resultId, vista: "ficha", key });
  const link = element("a", "Abrir ficha documental", "button");
  link.href = "#conocimiento?" + query;
  return link;
}

function documentCodeEvidenceOriginMatches(source, expectedConfiguration, origin,
  expectedSourceRevision = null, expectedProfileRevision = null) {
  const repository = /^repo:([^:]+):([^:]+)$/.exec(source ?? "");
  const upload = /^upload:([^:]+):([^:]+)$/.exec(source ?? "");
  let expected;
  if (repository) {
    expected = { kind: "repository", source: repository[1], uploadRevision: null,
      repositorySnapshot: repository[2], configuration: Number(expectedConfiguration) };
  } else if (upload) {
    expected = { kind: "upload", source: upload[1], uploadRevision: upload[2],
      repositorySnapshot: null, configuration: Number(expectedConfiguration) };
  } else if (source) {
    const number = expectedConfiguration === null || expectedConfiguration === undefined || expectedConfiguration === ""
      ? null : Number(expectedConfiguration);
    expected = { kind: "managed", source, uploadRevision: null, repositorySnapshot: null,
      configuration: Number.isSafeInteger(number) && number > 0 ? number : null };
  } else {
    expected = { kind: "local", source: null, uploadRevision: null,
      repositorySnapshot: null, configuration: null };
  }
  if ((repository || upload) && (!Number.isSafeInteger(expected.configuration) || expected.configuration < 1))
    return false;
  const sameNullable = (actual, wanted) => wanted === null ? actual === null || actual === undefined : actual === wanted;
  return origin?.kind === expected.kind && sameNullable(origin.source, expected.source)
    && sameNullable(origin.uploadRevision, expected.uploadRevision)
    && sameNullable(origin.repositorySnapshot, expected.repositorySnapshot)
    && sameNullable(origin.configuration, expected.configuration)
    && (!repository || (origin.sourceRevision === Number(expectedSourceRevision)
      && origin.profileRevision === Number(expectedProfileRevision)));
}

function documentCodeEvidenceOriginalButton(label, citation, quote, endpoint) {
  const button = element("button", label, "secondary");
  button.type = "button";
  button.addEventListener("click", () => {
    void openEvidence(citation, quote, "code-evidence", endpoint);
  });
  return button;
}

function documentCodeEvidencePairEndpoint(context, selected) {
  const query = new URLSearchParams({
    result: selected.resultId, key: selected.key, citation: selected.citationId
  });
  const repository = /^repo:([^:]+):([^:]+)$/.test(context.source ?? "");
  if (!repository && context.configurationToSend !== null && context.configurationToSend !== undefined && context.configurationToSend !== "")
    query.set("configuration", String(context.configurationToSend));
  if (repository) {
    const sourceRevision = Number(context.sourceRevision);
    const profileRevision = Number(context.profileRevision);
    if (!Number.isSafeInteger(sourceRevision) || sourceRevision < 1
      || !Number.isSafeInteger(profileRevision) || profileRevision < 1)
      throw new Error("El cotejo de repositorio requiere las revisiones exactas de origen y perfil.");
    query.set("sourceRevision", String(sourceRevision));
    query.set("profileRevision", String(profileRevision));
  }
  return codeApi(context.source) + "/evidence/" + encodeURIComponent(context.snapshotId)
    + "/" + encodeURIComponent(context.codeEvidenceId) + "/document?" + query;
}

async function documentCodeEvidenceOpenCode(selected, context) {
  state.evidenceRequest?.abort();
  const request = new AbortController();
  state.evidenceRequest = request;
  const box = byId("code-evidence-body");
  box.textContent = "Reverificando el cotejo con el mismo origen, snapshot, configuración y cita…";
  byId("code-evidence-title").focus();
  try {
    const pair = await api(documentCodeEvidencePairEndpoint(context, selected), { signal: request.signal });
    if (request.signal.aborted) return;
    const code = pair?.code;
    const document = pair?.document;
    if (pair?.selection !== "ExplicitlySelected" || pair?.persistentAssociation !== false
      || pair?.verification?.mode !== "PointInTime" || pair?.verification?.code !== "Verified"
      || pair?.verification?.document !== "Verified" || pair?.verification?.atomic !== false
      || document?.resultId !== selected.resultId || document?.key !== selected.key
      || document?.citationId !== selected.citationId || code?.snapshotId !== context.snapshotId
      || code?.evidenceId !== context.codeEvidenceId || code?.evidence?.id !== context.codeEvidenceId
      || code?.evidence?.snapshotId !== context.snapshotId
      || !documentCodeEvidenceOriginMatches(context.source, context.expectedConfiguration, code?.origin,
        context.sourceRevision, context.profileRevision)) {
      box.replaceChildren(element("p", "La respuesta no confirma la misma selección ni el origen/configuración fijados. No se abrió otra evidencia.", "alert"));
      return;
    }
    const evidence = code.evidence;
    const detail = element("dl");
    const rows = [
      ["Origen", code.origin.kind], ["Fuente", code.origin.source],
      ["Revisión de carga", code.origin.uploadRevision], ["Snapshot de repositorio", code.origin.repositorySnapshot],
      ["Configuración de origen", code.origin.configuration],
      ["Revisión de origen esperada por el servidor", code.origin.sourceRevision],
      ["Revisión de perfil esperada por el servidor", code.origin.profileRevision],
      ["Revisión de origen productora", (code.sourceRevision ?? code.evidence.sourceRevision)],
      ["Revisión de perfil productora", (code.profileRevision ?? code.evidence.profileRevision)],
      ["Huella del perfil productor", (code.profileId ?? code.evidence.profileId)],
      ["Huella del perfil configurado", (code.configuredProfileId ?? code.evidence.configuredProfileId)],
      ["Huella del perfil de contexto del análisis", code.evidence.repositoryProfileId],
      ["Coincide con el perfil vigente", (code.profileMatchesConfigured ?? code.evidence.profileMatchesConfigured)],
      ["Inventario actual para el perfil", (code.analysisCurrent ?? code.evidence.analysisCurrent)], ["Motivo de obsolescencia", (code.staleReason ?? code.evidence.staleReason)],
      ["Snapshot de análisis", code.snapshotId], ["ID de evidencia", code.evidenceId], ["Ruta / unidad", evidence.unitPath],
      ["Localizador físico", documentCodeEvidenceLocation(evidence)], ["SHA-256 del original", evidence.sourceSha256],
      ["SHA-256 del rango", evidence.rangeSha256], ["Obsoleta", documentCodeEvidenceStateText(evidence.obsolete)],
      ["Localizador físico histórico", documentCodeEvidenceStateText(evidence.storedObsolete)],
      ["Análisis histórico / stale", documentCodeEvidenceStateText(evidence.stale)]
    ];
    for (const [label, value] of rows)
      detail.append(element("dt", label), element("dd", value === null || value === undefined || value === "" ? "Sin dato" : String(value)));
    const content = element("div", evidence.text ?? "El rango se verificó, pero no se pudo mostrar como texto.", "excerpt");
    const repositoryProfileStale = /^repo:([^:]+):([^:]+)$/.test(context.source ?? "")
      && (code.evidence.stale === true || (code.profileMatchesConfigured ?? code.evidence.profileMatchesConfigured) === false
        || (code.analysisCurrent ?? code.evidence.analysisCurrent) === false || !!(code.staleReason ?? code.evidence.staleReason));
    box.replaceChildren(element("h3", evidence.unitPath ?? "Evidencia de código"),
      badge(evidence.storedObsolete === true ? "Rango físico verificado · localizador histórico" : "Rango físico verificado", evidence.storedObsolete === true ? "warning" : "good"),
      element("p", "El cotejo completo se volvió a verificar con los mismos IDs y la configuración fijada; la lectura sigue siendo puntual y no atómica.", "muted compact"),
      detail, content);
    if (repositoryProfileStale) box.append(element("p", "Esta evidencia conserva el perfil productor histórico del DTO. La consulta usó la expectativa vigente indicada arriba; no implica que este análisis sea el actual.", "badge warning"));
    if (Array.isArray(pair.warnings) && pair.warnings.length) {
      const list = element("ul");
      for (const warning of pair.warnings) list.append(element("li", warning));
      box.append(list);
    }
  } catch (error) {
    if (!request.signal.aborted)
      box.replaceChildren(element("p", "No se pudo revalidar el origen/configuración fijados antes de abrir la evidencia: " + error.message, "alert"));
  }
}

function documentCodeEvidenceRenderPair(host, pair, selected, context) {
  const document = pair?.document;
  const code = pair?.code;
  const verification = pair?.verification;
  if (pair?.selection !== "ExplicitlySelected" || pair?.persistentAssociation !== false) {
    documentCodeEvidenceStatus(host, "La respuesta no confirma un cotejo explícito no guardado. No se presentará como una relación entre los extremos.", "error");
    return;
  }
  if (verification?.mode !== "PointInTime" || verification.document !== "Verified" || verification.code !== "Verified" || verification.atomic !== false) {
    documentCodeEvidenceStatus(host, "La respuesta no confirma la verificación puntual separada de ambos extremos. No se presentará como un cotejo verificado.", "error");
    return;
  }
  if (!document || !code || document.resultId !== selected.resultId || document.key !== selected.key
    || document.citationId !== selected.citationId || code.snapshotId !== context.snapshotId
    || code.evidenceId !== context.codeEvidenceId || code.evidence?.id !== context.codeEvidenceId
    || code.evidence?.snapshotId !== context.snapshotId
    || document.evidence?.resultId !== document.quote?.corpusResultId
    || document.evidence?.id !== document.quote?.evidenceId
    || !document.quote?.corpusResultId || !document.quote?.evidenceId
    || !document.evidence?.resultId || !document.evidence?.id
    || document.evidence?.snapshotId !== document.quote?.snapshotId
    || document.evidence?.sourceId !== document.quote?.sourceId
    || document.evidence?.unitPath !== document.quote?.unitPath
    || document.current !== true) {
    documentCodeEvidenceStatus(host, "Los identificadores de la respuesta no coinciden con los fijados en esta URL. No se sustituyó ningún extremo.", "error");
    return;
  }
  if (!documentCodeEvidenceOriginMatches(context.source, context.expectedConfiguration, code.origin,
    context.sourceRevision, context.profileRevision)) {
    documentCodeEvidenceStatus(host, "El origen, revisión externa o configuración devuelta no coincide con la referencia completa fijada en la URL. No se mostrará como el mismo origen.", "error");
    return;
  }
  if (code.origin.kind === "repository" && code.evidence.repositorySnapshotId != null
    && (code.evidence.repositorySnapshotId !== code.origin.repositorySnapshot
      || code.evidence.repositorySourceId !== code.origin.source
      || code.evidence.sourceRevision !== code.origin.sourceRevision)) {
    documentCodeEvidenceStatus(host, "La evidencia pertenece a otra revisión exterior u origen. No se presentará como un cotejo verificado.", "error");
    return;
  }
  if (typeof document.quote.text !== "string" || typeof document.evidence.text !== "string"
    || !Number.isInteger(document.quote.startUtf16) || !Number.isInteger(document.quote.lengthUtf16)
    || document.quote.startUtf16 < 0 || document.quote.lengthUtf16 <= 0
    || document.quote.startUtf16 + document.quote.lengthUtf16 > document.evidence.text.length
    || document.quote.lengthUtf16 !== document.quote.text.length
    || document.evidence.text.slice(document.quote.startUtf16, document.quote.startUtf16 + document.quote.lengthUtf16) !== document.quote.text) {
    documentCodeEvidenceStatus(host, "El texto de la cita no coincide con su rango UTF-16 dentro del original documental verificado. No se presentará como un cotejo íntegro.", "error");
    return;
  }

  const summary = element("section", null, "panel review-card");
  summary.append(element("h3", "Cotejo elegido por el usuario; no guardado"),
    badge("Documento verificado", "good"), badge("Código verificado", "good"),
    badge("Verificación puntual", "warning"),
    element("p", "Cada original se verificó por separado. Las lecturas no son atómicas ni continuas. La selección no afirma equivalencia, soporte, contradicción, dependencia, causalidad ni aceptación.", "muted compact"));
  summary.append(documentCodeEvidenceReturnLink(context.params), documentCodeEvidenceKnowledgeLink(document.resultId, document.key));
  host.append(summary);

  const documentCard = element("section", null, "panel review-card");
  documentCard.append(element("h3", "Cita de conocimiento documental"),
    badge(document.current === true ? "Expediente vigente al cotejar" : document.current === false ? "Expediente histórico" : "Vigencia desconocida",
      document.current === true ? "good" : "warning"));
  documentCodeEvidenceAppendDetails(documentCard, [
    ["ID del expediente", document.resultId], ["Clave exacta del concepto", document.key],
    ["ID del uso de cita", document.citationId], ["ID del concepto", document.conceptId],
    ["Campo", document.fieldKind], ["Contexto de origen", document.contextResultId],
    ["Hash SHA-256 del modelo", document.modelSha256], ["Contexto parcial", document.limitedContext === true ? "Sí" : document.limitedContext === false ? "No" : "Desconocido"],
    ["Campos desconocidos", document.unknownFields], ["Campos sin cita", document.uncitedFields],
    ["Alcance declarado", document.scopeStatement]
  ]);
  const quote = document.quote ?? {};
  documentCard.append(element("h4", "Cita registrada"), element("blockquote", quote.text ?? "La propuesta no incluye texto de cita."));
  documentCodeEvidenceAppendDetails(documentCard, [
    ["ID de cita original", quote.citationId], ["ID de evidencia documental", quote.evidenceId],
    ["Fuente documental", quote.sourceId], ["Snapshot documental", quote.snapshotId],
    ["Ruta dentro de la fuente", quote.unitPath], ["Recurso / segmento", [quote.resourceId, quote.segmentId].filter(Boolean).join(" / ")],
    ["Perfil / generación", [quote.profileId, quote.generation].filter(value => value !== null && value !== undefined).join(" / ")],
    ["Hash SHA-256 del original", quote.sourceSha256], ["Hash SHA-256 de la cita", quote.sha256],
    ["Posición UTF-16 de la cita", quote.startUtf16], ["Longitud UTF-16 de la cita", quote.lengthUtf16],
    ["Localizador de cita", documentCodeEvidenceLocation(quote.location)]
  ]);
  documentCard.append(element("h4", "Texto del original documental verificado"),
    element("div", document.evidence?.text ?? "El rango se verificó, pero no se pudo mostrar como texto.", "excerpt"));
  documentCodeEvidenceAppendDetails(documentCard, [
    ["Localizador físico verificado", documentCodeEvidenceLocation(document.evidence)],
    ["Ruta física / unidad", document.evidence?.unitPath], ["Snapshot físico", document.evidence?.snapshotId],
    ["ID de evidencia física", document.evidence?.id], ["Fuente física", document.evidence?.sourceId]
  ]);
  documentCard.append(documentCodeEvidenceOriginalButton("Abrir evidencia documental verificada", {
    resultId: quote.corpusResultId, id: quote.evidenceId
  }, quote.text, "/api/evidence"));
  host.append(documentCard);

  const codeCard = element("section", null, "panel review-card");
  const repositoryProfileStale = /^repo:([^:]+):([^:]+)$/.test(context.source ?? "")
    && (code.evidence.stale === true || (code.profileMatchesConfigured ?? code.evidence.profileMatchesConfigured) === false || (code.analysisCurrent ?? code.evidence.analysisCurrent) === false || !!(code.staleReason ?? code.evidence.staleReason));
  codeCard.append(element("h3", "Evidencia de código"),
    badge(code.evidence.storedObsolete === true ? "Localizador físico histórico" : "Obsolescencia física no marcada", code.evidence.storedObsolete === true ? "warning" : ""));
  if (repositoryProfileStale) codeCard.append(element("p", "Esta evidencia conserva el perfil productor histórico del DTO. La consulta se hizo con la expectativa vigente indicada arriba; no implica que este análisis sea el actual.", "badge warning"));
  const origin = code.origin ?? {};
  documentCodeEvidenceAppendDetails(codeCard, [
    ["Tipo de origen", origin.kind], ["Fuente externa fijada", origin.source],
    ["Revisión de carga", origin.uploadRevision], ["Snapshot de repositorio", origin.repositorySnapshot],
    ["Configuración de origen", origin.configuration],
    ["Revisión de origen esperada por el servidor", origin.sourceRevision],
    ["Revisión de perfil esperada por el servidor", origin.profileRevision],
    ["Revisión de origen productora", (code.sourceRevision ?? code.evidence.sourceRevision)], ["Revisión de perfil productora", (code.profileRevision ?? code.evidence.profileRevision)],
    ["Huella del perfil productor", (code.profileId ?? code.evidence.profileId)],
    ["Huella del perfil configurado", (code.configuredProfileId ?? code.evidence.configuredProfileId)],
    ["Huella del perfil de contexto del análisis", code.evidence.repositoryProfileId],
    ["Coincide con el perfil vigente", (code.profileMatchesConfigured ?? code.evidence.profileMatchesConfigured)],
    ["Inventario actual para el perfil", (code.analysisCurrent ?? code.evidence.analysisCurrent)], ["Motivo de obsolescencia", (code.staleReason ?? code.evidence.staleReason)],
    ["Snapshot de análisis", code.snapshotId], ["ID de evidencia de código", code.evidenceId], ["Fuente registrada", code.evidence.sourceId],
    ["Ruta / unidad", code.evidence.unitPath],
    ["Rango físico", documentCodeEvidenceLocation(code.evidence)],
    ["Hash SHA-256 del original", code.evidence.sourceSha256], ["Hash SHA-256 del rango", code.evidence.rangeSha256],
    ["Obsoleta", documentCodeEvidenceStateText(code.evidence.obsolete)],
    ["Localizador físico histórico", documentCodeEvidenceStateText(code.evidence.storedObsolete)],
    ["Análisis histórico / stale", documentCodeEvidenceStateText(code.evidence.stale)]
  ]);
  codeCard.append(element("h4", "Texto del rango de código verificado"),
    element("div", code.evidence.text ?? "El rango se verificó, pero no se pudo mostrar como texto.", "excerpt"));
  const openCode = element("button", "Abrir evidencia de código verificada", "secondary");
  openCode.type = "button";
  openCode.addEventListener("click", () => { void documentCodeEvidenceOpenCode(selected, context); });
  codeCard.append(openCode);
  host.append(codeCard);

  const citationWindow = document.citationWindow ?? {};
  const limits = element("section", null, "panel");
  limits.append(element("h3", "Ventana y límites del cotejo"));
  documentCodeEvidenceAppendDetails(limits, [
    ["Offset del resolver", citationWindow.offset], ["Límite interno", citationWindow.limit],
    ["Citas encontradas", citationWindow.total], ["Citas devueltas", citationWindow.returned],
    ["Hay más citas", documentCodeEvidenceStateText(citationWindow.hasMore)],
    ["Ventana completa", documentCodeEvidenceStateText(citationWindow.complete)]
  ]);
  limits.append(element("p", "La ventana de citas del selector y el límite interno del cotejo son distintos. Una ventana incompleta no representa todas las citas del expediente.", "muted compact"));
  if (Array.isArray(pair.warnings) && pair.warnings.length) {
    const warningList = element("ul");
    for (const warning of pair.warnings) warningList.append(element("li", warning));
    limits.append(element("h4", "Avisos del servidor"), warningList);
  }
  host.append(limits);
}

async function loadDocumentCodeEvidence(container, params, context, signal) {
  const generation = ++documentCodeEvidenceGeneration;
  const current = () => !signal.aborted && generation === documentCodeEvidenceGeneration;
  const panel = element("section", null, "panel");
  panel.append(element("h2", "Cotejo con conocimiento documental"),
    badge("Solo lectura"), badge("Cotejo elegido por el usuario; no guardado"),
    element("p", "Fija primero un expediente, busca su concepto en el diccionario y elige una cita visible. El cotejo conserva exactamente la fuente, el snapshot de código y la evidencia desde la que abriste esta vista.", "muted compact"),
    element("p", "La verificación es puntual y separada para cada original. La ventana de selección puede ser incompleta; eso no equivale a todas las citas.", "warning compact"));
  const pinned = element("section", null, "panel");
  pinned.append(element("h3", "Extremo de código fijado"));
  documentCodeEvidenceAppendDetails(pinned, [
    ["Origen", context.sourceDescription ?? (context.source ? "Fuente " + context.source : "Código local autorizado")],
    ["Source externo", context.source], ["Configuración enviada al endpoint", context.configurationToSend],
    ["Configuración devuelta por el catálogo fijado", context.expectedConfiguration],
    ["Expectativa de revisión de origen actual", context.sourceRevision],
    ["Expectativa de revisión de perfil actual", context.profileRevision],
    ["Snapshot de análisis", context.snapshotId], ["ID de evidencia", context.codeEvidenceId]
  ]);
  panel.append(pinned);
  const output = element("div", null, "review-results");
  panel.append(output);
  container.append(panel);

  if (!context.snapshotId || !context.codeEvidenceId) {
    documentCodeEvidenceStatus(output, "El enlace de cotejo debe incluir una revisión de código y un identificador de evidencia. No se usó la revisión más reciente como reemplazo.", "error");
    return;
  }

  let catalog;
  try {
    catalog = await api("/api/document-knowledge", { signal });
  } catch (error) {
    if (current() && error.name !== "AbortError") documentCodeEvidenceStatus(output, "No se pudo consultar el catálogo documental: " + error.message, "error");
    return;
  }
  if (!current()) return;
  if (!catalog.enabled) {
    documentCodeEvidenceStatus(output, "El conocimiento documental no está disponible en este espacio. No se inició una consulta de cotejo.", "warning");
    return;
  }

  const records = Array.isArray(catalog.results) ? catalog.results : [];
  const currentRecords = records.filter(record => record?.current === true && record.id);
  const resultWasExplicit = params.has("documentResult");
  const requestedResult = params.get("documentResult");
  const selectedRecord = resultWasExplicit ? currentRecords.find(record => record.id === requestedResult) : null;
  const recordPicker = element("label", "Expediente documental vigente");
  const recordSelect = element("select");
  recordSelect.required = true;
  recordSelect.append(option("", "Elige un expediente"));
  for (const record of records) {
    const label = `${record.key ?? record.id} · ${record.current === true ? "vigente" : "histórico"}${record.limited ? " · parcial" : ""} · ${record.id}`;
    const entry = option(record.id, label);
    entry.disabled = record.current !== true;
    recordSelect.append(entry);
  }
  recordSelect.value = selectedRecord?.id ?? "";
  recordSelect.addEventListener("change", () => {
    documentCodeEvidenceNavigate(params, {
      documentResult: recordSelect.value,
      documentTerm: null, documentOffset: null, documentKey: null, documentCitation: null
    });
  });
  recordPicker.append(recordSelect);
  output.append(recordPicker);
  if (!records.length) {
    documentCodeEvidenceStatus(output, "No hay expedientes documentales disponibles para cotejar.", "warning");
    return;
  }
  if (!currentRecords.length) {
    documentCodeEvidenceStatus(output, "El catálogo no contiene expedientes vigentes aptos para iniciar este cotejo.", "warning");
    return;
  }
  if (resultWasExplicit && !selectedRecord) {
    const explicitlyRequested = records.find(record => record?.id === requestedResult);
    const reason = explicitlyRequested ? "El expediente fijado es histórico y no se reemplazó." : "El ID de expediente fijado no aparece en el catálogo y no se reemplazó.";
    documentCodeEvidenceStatus(output, reason, "error");
    return;
  }
  if (params.has("documentResult") && !requestedResult) {
    documentCodeEvidenceStatus(output, "El parámetro documentResult está presente pero vacío. Elige explícitamente un expediente; no se usará otro por defecto.", "error");
    return;
  }
  if (!selectedRecord) {
    documentCodeEvidenceStatus(output, "Elige un expediente vigente para continuar.");
    return;
  }

  const conceptPanel = element("section", null, "panel");
  conceptPanel.append(element("h3", "Elegir concepto documental"),
    element("p", "Busca por nombre o alias del diccionario. Cada opción conserva su clave exacta; los alias ambiguos se muestran como opciones separadas.", "muted compact"));
  const searchForm = element("form", null, "judgment-form");
  const termInput = element("input");
  termInput.type = "search";
  termInput.maxLength = 160;
  termInput.value = params.get("documentTerm") ?? "";
  termInput.placeholder = "Nombre o alias del concepto";
  const termLabel = element("label", "Buscar concepto o alias");
  termLabel.append(termInput);
  const searchButton = element("button", "Buscar conceptos", "secondary");
  searchButton.type = "submit";
  searchForm.append(termLabel, searchButton);
  searchForm.addEventListener("submit", event => {
    event.preventDefault();
    documentCodeEvidenceNavigate(params, {
      documentTerm: termInput.value.trim(), documentOffset: "0", documentKey: null, documentCitation: null
    });
  });
  conceptPanel.append(searchForm);
  output.append(conceptPanel);

  const rawOffset = params.get("documentOffset");
  const dictionaryOffset = rawOffset === null ? 0 : Number(rawOffset);
  if (!Number.isInteger(dictionaryOffset) || dictionaryOffset < 0 || dictionaryOffset > 1000000) {
    documentCodeEvidenceStatus(conceptPanel, "El offset del diccionario fijado no es válido. No se sustituyó por la primera página.", "error");
    return;
  }
  const dictionaryQuery = new URLSearchParams({ offset: String(dictionaryOffset) });
  if (termInput.value.trim()) dictionaryQuery.set("q", termInput.value.trim());
  const dictionaryPending = documentCodeEvidenceStatus(conceptPanel, "Consultando opciones del diccionario…", "muted");
  let dictionary;
  try {
    dictionary = await api(`/api/document-knowledge/${encodeURIComponent(selectedRecord.id)}/dictionary?${dictionaryQuery}`, { signal });
  } catch (error) {
    if (current() && error.name !== "AbortError") {
      dictionaryPending.remove();
      documentCodeEvidenceStatus(conceptPanel, "No se pudo consultar el diccionario: " + error.message, "error");
    }
    return;
  }
  if (!current()) return;
  dictionaryPending.remove();
  if (dictionary?.header?.resultId && dictionary.header.resultId !== selectedRecord.id) {
    documentCodeEvidenceStatus(conceptPanel, "El diccionario devolvió otro ID de expediente. No se usó como reemplazo.", "error");
    return;
  }
  const dictionaryItems = Array.isArray(dictionary.items) ? dictionary.items : [];
  documentCodeEvidenceStatus(conceptPanel,
    `Ventana del diccionario: ${dictionaryItems.length} de ${dictionary.total ?? dictionaryItems.length} coincidencias · offset ${dictionary.offset ?? dictionaryOffset} · ${dictionary.hasMore ? "hay más opciones" : "sin más opciones reportadas"}.`,
    dictionary.hasMore ? "warning" : "muted");
  const grouped = new Map();
  for (const item of dictionaryItems) {
    if (!item?.key) continue;
    const group = grouped.get(item.key) ?? { key: item.key, terms: [], kinds: [], ambiguous: false };
    if (item.term && !group.terms.includes(item.term)) group.terms.push(item.term);
    if (item.kind && !group.kinds.includes(item.kind)) group.kinds.push(item.kind);
    group.ambiguous ||= item.ambiguous === true;
    grouped.set(item.key, group);
  }
  for (const item of grouped.values()) {
    const card = element("article", null, "panel");
    card.append(element("h4", item.terms.join(" · ") || item.key),
      element("p", `${item.kinds.map(kind => kind === "Alias" ? "Alias" : "Nombre de concepto").join(" · ") || "Concepto"} · clave exacta: ${item.key}`, "compact"));
    if (item.ambiguous) card.append(badge("Coincidencia ambigua · revisa la clave exacta", "warning"));
    const choose = element("button", "Elegir este concepto", "secondary");
    choose.type = "button";
    choose.addEventListener("click", () => documentCodeEvidenceNavigate(params, {
      documentKey: item.key, documentCitation: null
    }));
    card.append(choose);
    conceptPanel.append(card);
  }
  if (!dictionaryItems.length) documentCodeEvidenceStatus(conceptPanel, "No hay nombres o alias en esta ventana. Puedes cambiar la búsqueda o consultar las páginas siguientes.", "compact");
  const paging = element("div", null, "code-actions compact");
  if (dictionaryOffset > 0) {
    const previous = element("a", "Página anterior del diccionario", "button");
    previous.href = (() => { const next = new URLSearchParams(params); next.set("documentOffset", String(Math.max(0, dictionaryOffset - 20))); return "#codigo?" + next; })();
    paging.append(previous);
  }
  if (dictionary.hasMore) {
    const nextLink = element("a", "Página siguiente del diccionario", "button");
    nextLink.href = (() => { const next = new URLSearchParams(params); next.set("documentOffset", String(dictionaryOffset + 20)); return "#codigo?" + next; })();
    paging.append(nextLink);
  }
  if (paging.childElementCount) conceptPanel.append(paging);

  const keyWasExplicit = params.has("documentKey");
  const selectedKey = params.get("documentKey");
  if (keyWasExplicit && !selectedKey) {
    documentCodeEvidenceStatus(conceptPanel, "El parámetro documentKey está presente pero vacío. Elige un concepto del diccionario; no se inferirá otro.", "error");
    return;
  }
  if (!selectedKey) {
    documentCodeEvidenceStatus(conceptPanel, "Elige un concepto del diccionario para ver sus citas registradas.");
    return;
  }

  const citationPanel = element("section", null, "panel");
  citationPanel.append(element("h3", "Elegir cita registrada"), element("p", "La selección se fija por el ID de uso de cita del catálogo, no por texto ni por ID de evidencia.", "muted compact"));
  const citationPending = documentCodeEvidenceStatus(citationPanel, "Consultando la ficha del concepto y su ventana de citas…", "muted");
  output.append(citationPanel);
  const selectedQuery = new URLSearchParams({ key: selectedKey });
  let conceptCard, citations;
  try {
    [conceptCard, citations] = await Promise.all([
      api(`/api/document-knowledge/${encodeURIComponent(selectedRecord.id)}/card?${selectedQuery}`, { signal }),
      api(`/api/document-knowledge/${encodeURIComponent(selectedRecord.id)}/citations?${selectedQuery}`, { signal })
    ]);
  } catch (error) {
    if (current() && error.name !== "AbortError") {
      citationPending.remove();
      documentCodeEvidenceStatus(citationPanel, "No se pudo cargar la ficha exacta o su ventana de citas: " + error.message, "error");
    }
    return;
  }
  if (!current()) return;
  citationPending.remove();
  if (conceptCard?.header?.resultId !== selectedRecord.id || conceptCard?.concept?.key !== selectedKey
    || conceptCard?.header?.current !== true || citations?.header?.resultId !== selectedRecord.id
    || citations?.header?.current !== true) {
    documentCodeEvidenceStatus(citationPanel, "La ficha o las citas no confirman el mismo expediente vigente y la clave exacta. No se eligió otra propuesta.", "error");
    return;
  }
  citationPanel.append(element("h4", conceptCard.concept.concept ?? selectedKey),
    element("p", `Clave exacta: ${selectedKey}${conceptCard.header.limitedContext ? " · contexto parcial" : ""}`, "compact"));
  const citationItems = Array.isArray(citations.items) ? citations.items.filter(item => item?.key === selectedKey && item.id) : [];
  const visibleCount = citations.items?.length ?? 0;
  const citationWindowDescription = `Ventana visible de citas: ${visibleCount} de ${citations.total ?? visibleCount} · límite ${citations.limit ?? 20} · offset ${citations.offset ?? 0} · ${citations.hasMore ? "hay más citas fuera de esta ventana; no equivale al catálogo completo" : "el servidor no indica más citas para esta consulta"}.`;
  documentCodeEvidenceStatus(citationPanel, citationWindowDescription, citations.hasMore ? "warning" : "muted");
  for (const item of citationItems) {
    const card = element("article", null, "panel");
    card.append(element("h4", `${item.fieldKind ?? "Campo desconocido"} · ${item.key}`),
      element("p", "ID de uso de cita: " + item.id, "compact"),
      element("blockquote", item.quote?.text ?? "La cita no contiene texto disponible."),
      element("p", item.evidence?.unitPath ?? item.quote?.unitPath ?? "Ubicación no disponible", "compact"));
    const choose = element("button", "Fijar esta cita para cotejo", "secondary");
    choose.type = "button";
    choose.addEventListener("click", () => documentCodeEvidenceNavigate(params, { documentCitation: item.id }));
    card.append(choose);
    citationPanel.append(card);
  }
  if (!citationItems.length) documentCodeEvidenceStatus(citationPanel, "No hay citas del concepto en esta ventana. La lista limitada no demuestra que no existan más.", citations.hasMore ? "warning" : "compact");

  const citationWasExplicit = params.has("documentCitation");
  const selectedCitation = params.get("documentCitation");
  if (citationWasExplicit && !selectedCitation) {
    documentCodeEvidenceStatus(citationPanel, "El parámetro documentCitation está presente pero vacío. Elige una cita visible; no se usará otra.", "error");
    return;
  }
  if (!selectedCitation) {
    documentCodeEvidenceStatus(citationPanel, "Fija una cita de la ventana visible para iniciar el cotejo.");
    return;
  }
  if (!citationItems.some(item => item.id === selectedCitation)) {
    documentCodeEvidenceStatus(citationPanel, "La cita fijada no aparece en la ventana visible de 20. Se intentará resolver únicamente ese ID; no se sustituirá por otra cita.", "warning");
  }

  const compare = element("section", null, "panel");
  compare.append(element("h3", "Verificación física de ambos extremos"),
    element("p", "Resolviendo los identificadores fijados. No se consultará una revisión posterior ni se guardará una asociación.", "muted compact"));
  output.append(compare);
  const comparePending = documentCodeEvidenceStatus(compare, "Verificando los originales documentales y de código…", "muted");
  try {
    const selected = { resultId: selectedRecord.id, key: selectedKey, citationId: selectedCitation };
    const pair = await api(documentCodeEvidencePairEndpoint({
      source: context.source, configurationToSend: context.configurationToSend,
      expectedConfiguration: context.expectedConfiguration,
      sourceRevision: context.sourceRevision, profileRevision: context.profileRevision,
      snapshotId: context.snapshotId, codeEvidenceId: context.codeEvidenceId
    }, selected), { signal });
    if (!current()) return;
    comparePending.remove();
    documentCodeEvidenceRenderPair(compare, pair, selected, { source: context.source,
      configurationToSend: context.configurationToSend, expectedConfiguration: context.expectedConfiguration,
      sourceRevision: context.sourceRevision, profileRevision: context.profileRevision,
      snapshotId: context.snapshotId, codeEvidenceId: context.codeEvidenceId, params });
  } catch (error) {
    if (current() && error.name !== "AbortError") {
      comparePending.remove();
      documentCodeEvidenceStatus(compare,
        "No se pudo verificar el cotejo fijado: " + error.message + ". No se sustituyeron el expediente, concepto, cita o evidencia de código.", "error");
    }
  }
}
