"use strict";

let documentEvaluationsController;
let documentEvaluationsGeneration = 0;

const documentEvaluationRouteKeys = new Set(["proposal", "protocol", "detail", "offset", "protocolOffset", "historical"]);
const documentEvaluationOutcomes = {
  NotRecorded: "Prevista, aun no registrada", Frozen: "Salida congelada", Failed: "Fallida",
  Cancelled: "Cancelada", NoOutput: "Sin salida", HistoricalNotIncluded: "Run historico omitido (opt-in apagado)"
};

function clearDocumentEvaluations() {
  documentEvaluationsGeneration++;
  documentEvaluationsController?.abort();
  documentEvaluationsController = null;
  const surface = byId("evaluations-surface");
  if (surface) surface.hidden = true;
  const host = byId("evaluations-body");
  if (host) host.replaceChildren();
  const status = byId("evaluations-status");
  if (status) status.textContent = "";
}

function documentEvaluationsCurrent(signal, generation) {
  return !signal.aborted && generation === documentEvaluationsGeneration;
}

function documentEvaluationValue(value, nullLabel = "Desconocido (null registrado)") {
  return value === null || value === undefined || value === "" ? nullLabel : String(value);
}

function documentEvaluationRoute(params) {
  const unknown = [...params.keys()].filter(name => !documentEvaluationRouteKeys.has(name));
  if (unknown.length) return { error: "El enlace incluye parametros desconocidos: " + [...new Set(unknown)].join(", ") + ". No se consultaron mediciones." };
  for (const name of documentEvaluationRouteKeys) if (params.getAll(name).length > 1)
    return { error: "El parametro " + name + " debe aparecer una sola vez. No se consultaron mediciones." };
  const idPattern = /^[0-9a-f]{64}$/;
  const proposal = params.get("proposal");
  if (params.has("proposal") && (!proposal || !idPattern.test(proposal)))
    return { error: "La salida propuesta debe ser un ID hexadecimal de 64 caracteres exacto. No se busco una salida parecida." };
  const protocol = params.get("protocol");
  if (params.has("protocol") && (!protocol || !idPattern.test(protocol)))
    return { error: "El protocolo explicitado no tiene formato de ID exacto. No se selecciono otro." };
  const detail = params.get("detail");
  if (params.has("detail") && (!detail || !idPattern.test(detail)))
    return { error: "El resultado de medicion explicitado no tiene formato de ID exacto. No se selecciono otro." };
  if (detail && !protocol) return { error: "Un resultado de medicion requiere el protocolo exacto en la ruta." };
  const historicalText = params.get("historical") ?? "false";
  if (!["true", "false"].includes(historicalText)) return { error: "La inclusion historica debe ser true o false." };
  const offsetText = params.get("offset") ?? "0";
  if (!/^(0|[1-9]\d*)$/.test(offsetText)) return { error: "El offset debe ser un entero no negativo exacto." };
  const offset = Number(offsetText);
  if (!Number.isSafeInteger(offset) || offset < 0 || offset > 1000000) return { error: "El offset queda fuera de 0 a 1000000." };
  const protocolOffsetText = params.get("protocolOffset") ?? "0";
  if (!/^(0|[1-9]\d*)$/.test(protocolOffsetText)) return { error: "El offset de protocolos debe ser un entero no negativo exacto." };
  const protocolOffset = Number(protocolOffsetText);
  if (!Number.isSafeInteger(protocolOffset) || protocolOffset < 0 || protocolOffset > 1000000) return { error: "El offset de protocolos queda fuera de 0 a 1000000." };
  if (params.has("protocolOffset") && !protocol) return { error: "El offset de protocolos requiere un ID de protocolo explicito." };
  return { proposal, protocol, detail, historical: historicalText === "true", offset, protocolOffset };
}

function documentEvaluationQuery(route, offset = route.offset) {
  const query = new URLSearchParams({ offset: String(offset), historical: String(route.historical) });
  if (route.proposal) query.set("proposal", route.proposal);
  return query;
}

function documentEvaluationRouteLink(label, route, updates = {}) {
  const query = new URLSearchParams();
  const proposal = updates.proposal === undefined ? route.proposal : updates.proposal;
  const protocol = updates.protocol === undefined ? route.protocol : updates.protocol;
  const detail = updates.detail === undefined ? route.detail : updates.detail;
  const offset = updates.offset === undefined ? route.offset : updates.offset;
  const protocolOffset = updates.protocolOffset === undefined ? route.protocolOffset : updates.protocolOffset;
  const historical = updates.historical === undefined ? route.historical : updates.historical;
  if (proposal) query.set("proposal", proposal);
  if (protocol) query.set("protocol", protocol);
  if (detail) query.set("detail", detail);
  if (offset) query.set("offset", String(offset));
  if (protocolOffset) query.set("protocolOffset", String(protocolOffset));
  if (historical) query.set("historical", "true");
  const link = element("a", label, "button");
  link.href = "#evaluaciones-documentales" + (query.size ? "?" + query : "");
  return link;
}

function documentEvaluationCell(value) {
  return element("td", documentEvaluationValue(value));
}

function documentEvaluationTable(headers, rows) {
  const region = element("div", null, "scroll-table");
  region.tabIndex = 0;
  region.setAttribute("role", "region");
  region.setAttribute("aria-label", headers.join(", "));
  const table = element("table");
  const thead = element("thead");
  const header = element("tr");
  for (const value of headers) header.append(element("th", value));
  thead.append(header);
  const tbody = element("tbody");
  for (const row of rows) {
    const tr = element("tr");
    for (const value of row) tr.append(typeof Node !== "undefined" && value instanceof Node ? value : documentEvaluationCell(value));
    tbody.append(tr);
  }
  table.append(thead, tbody);
  region.append(table);
  return region;
}

function documentEvaluationDate(value) {
  if (!value) return "Desconocido";
  const parsed = new Date(value);
  return Number.isNaN(parsed.valueOf()) ? String(value) : date(parsed);
}

function documentEvaluationRenderWarnings(host, warnings) {
  const items = Array.isArray(warnings) ? warnings : [];
  if (!items.length) return;
  const panel = element("section", null, "panel");
  panel.append(element("h3", "Limites declarados"));
  const list = element("ul");
  for (const warning of items) list.append(element("li", typeof warning === "string" ? warning : JSON.stringify(warning)));
  panel.append(list);
  host.append(panel);
}

function documentEvaluationRenderProtocol(protocol, route) {
  const card = element("article", null, "panel");
  const status = protocol.current === true ? "Protocolo vigente" : protocol.current === false ? "Protocolo historico" : "Vigencia desconocida";
  card.append(element("h3", protocol.sampleKey || "Protocolo documental"),
    badge(status, protocol.current === true ? "good" : "warning"),
    element("p", "ID " + documentEvaluationValue(protocol.id) + " · Contexto D40 " + documentEvaluationValue(protocol.contextResultId), "compact"),
    element("p", "Revision registrada " + documentEvaluationValue(protocol.registeredRevision) + " · " + documentEvaluationDate(protocol.createdUtc), "compact"),
    element("p", "SHA-256 de referencia: " + documentEvaluationValue(protocol.referenceSha256), "compact"),
    element("p", "Version de correspondencia: " + documentEvaluationValue(protocol.matchingVersion), "compact"),
    element("p", "Declaracion de visibilidad: " + documentEvaluationValue(protocol.visibilityDeclaration), "compact"));
  const dimensions = protocol.dimensions ?? [];
  if (dimensions.length) card.append(element("h4", "Dimensiones y criterios"), documentEvaluationTable(
    ["Dimension", "Referencias", "Precision minima", "Recall minimo", "Minimo adjudicado"],
    dimensions.map(item => [item.kind, item.referenceCount, item.minimumPrecision, item.minimumRecall, item.minimumAdjudicated])));
  const variants = protocol.variants ?? [];
  if (variants.length) card.append(element("h4", "Variantes previstas"), documentEvaluationTable(
    ["Clave", "Version del sistema", "SHA-256 instrucciones", "Version del modelo"],
    variants.map(item => [item.key, item.systemVersion, item.instructionsSha256, item.modelVersion])));
  const protocolOffset = route.protocol ? route.protocolOffset : route.offset;
  card.append(documentEvaluationRouteLink("Comparar variantes", route, { protocol: protocol.id, detail: null, offset: 0, protocolOffset }));
  return card;
}

function documentEvaluationRenderProtocolList(host, value, route) {
  const page = value.page ?? {};
  const history = value.history ?? {};
  const summary = element("section", null, "panel");
  summary.append(element("h2", "Protocolos documentales registrados"),
    element("p", `Registros mostrados: ${page.returnedItems ?? value.protocols?.length ?? 0} de ${page.totalItems ?? "desconocido"} · offset ${page.offset ?? route.offset} · ${page.complete === true ? "pagina completa" : page.complete === false ? "pagina parcial" : "completitud no informada"}.`, "compact"),
    element("p", history.included
      ? `Opt-in historico activo. Protocolos historicos omitidos en la pagina: ${history.omittedHistoricalProtocols ?? 0}.`
      : `Solo estado actual. Protocolos historicos omitidos: ${history.omittedHistoricalProtocols ?? "no informado"}.`, "muted compact"));
  if (history.omittedHistoricalRuns > 0) summary.append(element("p",
    `Runs historicos exactos omitidos por el opt-in apagado: ${history.omittedHistoricalRuns}.`, "muted compact"));
  if (value.selection?.proposalResultId) summary.append(element("p",
    "Filtro de propuesta exacto: " + value.selection.proposalResultId + " · relacion " + (value.selection.relation ?? "exact-run-proposal-result-id") + ". Solo coincide con Run.ProposalResultId; no se deriva por consulta, nombre o contexto.", "compact"));
  if (value.selection?.omittedHistoricalMatches > 0) summary.append(element("p",
    `Coincidencias historicas exactas omitidas por el opt-in apagado: ${value.selection.omittedHistoricalMatches}.`, "muted compact"));
  host.append(summary);
  const protocols = value.protocols ?? [];
  if (!protocols.length) host.append(element("p", route.proposal && value.selection?.omittedHistoricalMatches > 0
    ? `No hay coincidencias actuales. ${value.selection.omittedHistoricalMatches} coincidencia(s) historica(s) exacta(s) quedaron fuera; activa el opt-in historico si quieres consultarlas.`
    : route.proposal
      ? "No hay protocolos con una salida asociada por igualdad exacta de ProposalResultId. No se buscaron candidatos aproximados."
    : "No hay protocolos documentales visibles con los filtros elegidos.", "panel"));
  else for (const protocol of protocols) host.append(documentEvaluationRenderProtocol(protocol, route));

  const paging = element("nav", null, "code-actions compact");
  paging.setAttribute("aria-label", "Paginas de protocolos documentales");
  const pageOffset = Number.isSafeInteger(page.offset) ? page.offset : route.offset;
  const pageLimit = Number.isSafeInteger(page.limit) ? page.limit : 20;
  if (pageOffset > 0) paging.append(documentEvaluationRouteLink("Pagina anterior", route, { offset: Math.max(0, pageOffset - pageLimit), protocol: null, detail: null, protocolOffset: null }));
  if (page.hasMore) paging.append(documentEvaluationRouteLink("Pagina siguiente", route, { offset: pageOffset + pageLimit, protocol: null, detail: null, protocolOffset: null }));
  if (paging.childElementCount) host.append(paging);
  documentEvaluationRenderWarnings(host, value.warnings);
}

function documentEvaluationRenderFilter(host, route) {
  const form = element("form", null, "judgment-form panel");
  form.append(element("h2", "Filtros de consulta"), element("p", "Lectura de registros existentes. Los filtros no crean ni modifican protocolos, ejecuciones ni asociaciones.", "muted compact"));
  const proposal = element("input");
  proposal.type = "search";
  proposal.maxLength = 64;
  proposal.pattern = "[0-9a-f]{64}";
  proposal.value = route.proposal ?? "";
  const proposalLabel = element("label", "ID exacto de salida propuesta (ProposalResultId)");
  proposalLabel.append(proposal);
  form.append(proposalLabel);
  const historical = element("input");
  historical.type = "checkbox";
  historical.checked = route.historical;
  historical.style.width = "auto";
  const historicalLabel = element("label", "Incluir protocolos, ejecuciones y resultados historicos (opt-in)");
  historicalLabel.className = "check-label";
  historicalLabel.append(historical);
  form.append(historicalLabel);
  const submit = element("button", "Aplicar filtros", "secondary");
  submit.type = "submit";
  form.append(submit);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const exact = proposal.value.trim();
    if (exact && !/^[0-9a-f]{64}$/.test(exact)) {
      byId("evaluations-status").textContent = "El ID debe conservar los 64 caracteres hexadecimales exactos. No se buscara una coincidencia aproximada.";
      proposal.focus();
      return;
    }
    const next = new URLSearchParams();
    if (exact) next.set("proposal", exact);
    if (historical.checked) next.set("historical", "true");
    location.hash = "evaluaciones-documentales" + (next.size ? "?" + next : "");
  });
  host.append(form);
}

function documentEvaluationFractionLabel(fraction) {
  if (!fraction) return "Desconocido (fraccion no registrada)";
  const numerator = documentEvaluationValue(fraction.numerator);
  const denominator = documentEvaluationValue(fraction.denominator);
  const value = fraction.value;
  const percent = value === null || value === undefined ? "valor desconocido/no calculado" : `${(Number(value) * 100).toFixed(2)}%`;
  return `${numerator} / ${denominator} · ${percent}`;
}

function documentEvaluationRenderMeasurement(host, measurement, budget) {
  const panel = element("section", null, "panel");
  panel.append(element("h4", "Medicion registrada"),
    badge(measurement.complete === true ? "Completa" : measurement.complete === false ? "Parcial" : "Completitud desconocida", measurement.complete === true ? "good" : "warning"),
    element("p", "Afirmaciones pendientes: " + documentEvaluationValue(measurement.pendingClaims), "compact"),
    element("p", "Decision: " + (measurement.decision === "TechnicalMeasurementOnly" ? "TechnicalMeasurementOnly · medicion tecnica solamente" : documentEvaluationValue(measurement.decision)), "compact"));
  if (budget) panel.append(element("p", `Presupuesto registrado: maxClaims ${documentEvaluationValue(budget.maxClaims)} · maxJudgments ${documentEvaluationValue(budget.maxJudgments)}.`, "compact"));
  const metrics = measurement.metrics ?? [];
  if (metrics.length) panel.append(documentEvaluationTable(
    ["Dimension", "Afirmaciones", "Desconocidas", "Pendientes", "Respaldadas", "Incorrectas", "Respaldo insuficiente", "No adjudicables", "Duplicadas", "Correctas sin pareja", "Referencias sin pareja", "Precision (n/d; valor)", "Recall (n/d; valor)", "Estado del criterio"],
    metrics.map(metric => [metric.dimension, metric.claims, metric.unknown, metric.pending, metric.correctSupported, metric.incorrect,
      metric.insufficientEvidence, metric.notAdjudicable, metric.duplicates, metric.unmatchedCorrect, metric.unmatchedReference,
      documentEvaluationFractionLabel(metric.precision), documentEvaluationFractionLabel(metric.recall), metric.criterionState])));
  else panel.append(element("p", "La medicion no devuelve metricas por dimension.", "compact"));
  if (measurement.limits?.length) {
    panel.append(element("p", "Limites registrados: " + measurement.limits.join(", "), "muted compact"));
  } else panel.append(element("p", "Limites no informados.", "muted compact"));
  if (measurement.complete !== true) panel.append(element("p", "La medicion incompleta no se trata como resultado aprobado ni como denominador completo.", "alert"));
  host.append(panel);
}

function documentEvaluationRenderResultRow(result, route, protocolId, variant) {
  const row = element("article", null, "panel");
  row.append(element("h4", "Intento " + documentEvaluationValue(result.attempt)),
    badge(result.current === true ? "Resultado actual" : result.current === false ? "Resultado historico" : "Vigencia desconocida", result.current === true ? "good" : "warning"),
    element("p", "ID de medicion: " + documentEvaluationValue(result.id), "compact"),
    element("p", "Salida propuesta exacta (Run.ProposalResultId): " + documentEvaluationValue(result.proposalResultId), "compact"));
  if (!route.proposal || result.proposalResultId === route.proposal) {
    const next = { protocol: protocolId, detail: result.id, offset: route.offset };
    row.append(documentEvaluationRouteLink("Abrir denominadores y medicion", route, next));
  } else row.append(element("p", "No se enlaza a esta medicion porque su ProposalResultId no coincide exactamente con el filtro de origen.", "muted compact"));
  return row;
}

function documentEvaluationRenderComparison(host, comparison, route) {
  const panel = element("section", null, "panel");
  const protocol = comparison.protocol ?? {};
  const history = comparison.history ?? {};
  panel.append(element("h2", "Comparacion registrada de variantes"),
    badge(comparison.current === true ? "Protocolo actual" : comparison.current === false ? "Protocolo historico" : "Vigencia desconocida", comparison.current === true ? "good" : "warning"),
    element("p", "Protocolo " + documentEvaluationValue(protocol.id) + " · Contexto D40 fijado: " + documentEvaluationValue(protocol.contextResultId), "compact"),
    element("p", comparison.scopeStatement ?? "Alcance de comparacion no declarado.", "muted compact"),
    element("p", "Las mediciones D43 se refieren a salidas congeladas y contexto D40 registrado. No miden la consulta D45 actual ni crean asociaciones nuevas.", "alert"));
  if (history.omittedHistoricalRuns > 0 || history.omittedHistoricalResults > 0) panel.append(element("p",
    `Historico omitido por opt-in apagado: ${history.omittedHistoricalRuns ?? 0} Run(s), ${history.omittedHistoricalResults ?? 0} medicion(es).`, "muted compact"));
  if (route.proposal) panel.append(element("p", "Esta vista conserva el filtro por igualdad exacta de Run.ProposalResultId: " + route.proposal + ".", "compact"));
  host.append(panel);
  const variants = comparison.variants ?? [];
  if (!variants.length) host.append(element("p", "No hay variantes registradas para este protocolo.", "panel"));
  for (const variant of variants) {
    const card = element("article", null, "panel");
    const label = documentEvaluationOutcomes[variant.outcome] ?? documentEvaluationValue(variant.outcome);
    const run = variant.run;
    const runState = run
      ? run.current === true ? "Run actual" : run.current === false ? "Run historico" : "Run con vigencia desconocida"
      : variant.outcome === "HistoricalNotIncluded" || variant.historicalRunOmitted === true
        ? "Run historico omitido (opt-in apagado)"
        : variant.outcome === "NotRecorded" ? "Sin Run registrado" : "Run no disponible";
    card.append(element("h3", "Variante " + documentEvaluationValue(variant.key)), badge(label, variant.outcome === "Frozen" ? "good" : variant.outcome === "Failed" ? "bad" : "warning"),
      badge(runState, run?.current === true ? "good" : "warning"));
    if (run) {
      card.append(element("p", "Run " + documentEvaluationValue(run.id) + " · estado " + documentEvaluationValue(run.outcome), "compact"),
        element("p", "ProposalResultId exacto: " + documentEvaluationValue(run.proposalResultId), "compact"));
      if (run.reasonCode) card.append(element("p", "Motivo declarado: " + run.reasonCode, "muted compact"));
      if (run.outputSha256) card.append(element("p", "SHA-256 de salida: " + run.outputSha256, "compact"));
    } else if (variant.outcome === "HistoricalNotIncluded" || variant.historicalRunOmitted === true) {
      card.append(element("p", "Existe un Run historico, pero se omitio porque el opt-in historico esta apagado. No se representa como una variante no registrada.", "muted compact"));
    } else card.append(element("p", "La variante esta prevista, pero no tiene un Run registrado. No se inventa una medicion.", "muted compact"));

    const results = variant.results ?? [];
    const page = variant.resultPage ?? {};
    const omittedHistoricalResults = variant.omittedHistoricalResults;
    const outputPanel = element("section", null, "panel");
    outputPanel.append(element("h4", "Resultados de medicion existentes"),
      element("p", `${page.returnedItems ?? results.length} resultado(s) visibles de ${page.totalItems ?? "desconocido"}.`, "compact"),
      element("p", `Mediciones historicas omitidas: ${omittedHistoricalResults ?? "no informado"}${route.historical ? " · opt-in historico activo" : " · opt-in apagado"}.`, "muted compact"));
    if (results.length) for (const result of results) outputPanel.append(documentEvaluationRenderResultRow(result, route, protocol.id, variant));
    else outputPanel.append(element("p", variant.outcome === "NotRecorded"
      ? "Sin registro para esta variante prevista."
      : variant.outcome === "Failed" ? "La ejecucion fallo y no produjo una medicion." : "No hay resultados de medicion en esta pagina.", "compact"));
    const pages = element("nav", null, "code-actions compact");
    pages.setAttribute("aria-label", "Paginas de mediciones de " + documentEvaluationValue(variant.key));
    const offset = Number.isSafeInteger(page.offset) ? page.offset : route.offset;
    const limit = Number.isSafeInteger(page.limit) ? page.limit : 20;
    if (offset > 0) pages.append(documentEvaluationRouteLink("Mediciones anteriores", route, { protocol: protocol.id, detail: null, offset: Math.max(0, offset - limit) }));
    if (page.hasMore) pages.append(documentEvaluationRouteLink("Mas mediciones", route, { protocol: protocol.id, detail: null, offset: offset + limit }));
    if (pages.childElementCount) outputPanel.append(pages);
    if (route.proposal && run?.proposalResultId && run.proposalResultId !== route.proposal) {
      outputPanel.append(element("p", "Este Run no coincide con el ID exacto de propuesta filtrado. No se enlaza como una asociacion.", "alert"));
    }
    card.append(outputPanel);
    host.append(card);
  }
}

function documentEvaluationRenderDetail(host, detail) {
  const protocol = detail.protocol ?? {};
  const run = detail.run ?? {};
  const result = detail.result ?? {};
  const heading = element("section", null, "panel");
  heading.append(element("h3", "Detalle de medicion " + documentEvaluationValue(result.id)),
    badge(detail.current === true ? "Resultado actual" : detail.current === false ? "Resultado historico" : "Vigencia desconocida", detail.current === true ? "good" : "warning"),
    element("p", "Protocolo: " + documentEvaluationValue(protocol.id) + " · Contexto D40: " + documentEvaluationValue(protocol.contextResultId), "compact"),
    element("p", "Run: " + documentEvaluationValue(run.id) + " · " + (run.current === true ? "actual" : run.current === false ? "historico" : "vigencia desconocida") + " · variante: " + documentEvaluationValue(run.variantKey) + " · estado: " + documentEvaluationValue(run.outcome), "compact"),
    element("p", "ProposalResultId exacto: " + documentEvaluationValue(run.proposalResultId), "compact"),
    element("p", "Version: " + documentEvaluationValue(result.version) + " · intento: " + documentEvaluationValue(result.attempt) + " · plan: " + documentEvaluationValue(result.planId), "compact"));
  if (result.taskId) heading.append(element("p", "Tarea de medicion: " + result.taskId, "compact"));
  heading.append(element("p", "Decision: " + (result.measurement?.decision === "TechnicalMeasurementOnly"
    ? "TechnicalMeasurementOnly · medicion tecnica solamente" : documentEvaluationValue(result.measurement?.decision)), "alert"));
  host.append(heading);
  documentEvaluationRenderMeasurement(host, result.measurement ?? {}, result.budget);
  documentEvaluationRenderWarnings(host, detail.warnings);
}

async function documentEvaluationLoadCatalog(signal, generation) {
  const catalog = await api("/api/document-knowledge", { signal });
  if (!documentEvaluationsCurrent(signal, generation)) return null;
  setKnowledgeEnabled(catalog.enabled === true);
  return catalog.enabled === true ? catalog : null;
}

function loadDocumentEvaluations(params = navigationRoute().params) {
  clearDocumentEvaluations();
  const generation = documentEvaluationsGeneration;
  const controller = new AbortController();
  documentEvaluationsController = controller;
  const { signal } = controller;
  const surface = byId("evaluations-surface");
  const host = byId("evaluations-body");
  const status = byId("evaluations-status");
  if (!surface || !host || !status) return;
  host.replaceChildren();
  status.textContent = "Comprobando disponibilidad de conocimiento documental.";

  void (async () => {
    try {
      const catalog = await documentEvaluationLoadCatalog(signal, generation);
      if (!documentEvaluationsCurrent(signal, generation)) return;
      if (!catalog) {
        status.textContent = "Esta superficie requiere conocimiento documental habilitado.";
        return;
      }
      surface.hidden = false;
      const route = documentEvaluationRoute(params);
      if (route.error) {
        status.textContent = route.error;
        return;
      }
      status.textContent = "Consultando protocolos registrados en modo de solo lectura.";
      const listQuery = documentEvaluationQuery(route, route.protocol ? route.protocolOffset : route.offset);
      const listed = await api("/api/document-evaluations?" + listQuery, { signal });
      if (!documentEvaluationsCurrent(signal, generation)) return;
      if (listed.enabled !== true) {
        status.textContent = "Las mediciones documentales no estan habilitadas en este espacio.";
        return;
      }
      host.replaceChildren();
      documentEvaluationRenderFilter(host, route);
      const count = element("p", "", "muted compact");
      if (listed.selection?.proposalResultId) count.textContent = "Filtro por ProposalResultId exacto: " + listed.selection.proposalResultId + ".";
      host.append(count);
      if (route.historical) host.append(badge("Opt-in historico activo: se mostraran registros no actuales marcados como tales.", "warning"));
      if (route.proposal && listed.selection?.proposalResultId !== route.proposal) {
        status.textContent = "La respuesta no confirma la igualdad exacta del ProposalResultId solicitado. No se selecciono otro ID.";
        return;
      }
      const listedProtocols = listed.protocols ?? [];
      if (route.protocol) {
        const selectedProtocol = listedProtocols.find(protocol => protocol.id === route.protocol);
        if (!selectedProtocol) {
          documentEvaluationRenderProtocolList(host, listed, route);
          status.textContent = "El protocolo explicitado no aparece en la lista visible con estos filtros. No se sustituyo por otro ni se consulto su comparacion.";
          return;
        }
      }
      if (!route.protocol) {
        documentEvaluationRenderProtocolList(host, listed, route);
        status.textContent = listedProtocols.length
          ? "Protocolos y variantes previstas cargados. Abre una comparacion para consultar los resultados registrados."
          : "No hay resultados para mostrar con los filtros seleccionados.";
        return;
      }

      const comparisonQuery = new URLSearchParams({ historical: String(route.historical), offset: String(route.offset) });
      status.textContent = "Consultando variantes y paginas de resultados registradas.";
      const comparison = await api(`/api/document-evaluations/${encodeURIComponent(route.protocol)}/comparison?${comparisonQuery}`, { signal });
      if (!documentEvaluationsCurrent(signal, generation)) return;
      if (!comparison.protocol || comparison.protocol.id !== route.protocol) {
        status.textContent = "La comparacion no confirma el ID de protocolo explicitado. Se descarto la respuesta.";
        return;
      }
      if (route.proposal) {
        const matchingRun = (comparison.variants ?? []).some(variant => variant.run?.proposalResultId === route.proposal
          || (variant.results ?? []).some(result => result.proposalResultId === route.proposal));
        if (!matchingRun && route.offset === 0) {
          status.textContent = "El protocolo seleccionado no presenta una salida con el ProposalResultId exacto filtrado. No se asocio con otra propuesta.";
          return;
        }
      }
      host.replaceChildren();
      documentEvaluationRenderFilter(host, route);
      const back = documentEvaluationRouteLink("Volver a protocolos", route, {
        protocol: null, detail: null, offset: route.protocolOffset, protocolOffset: null
      });
      host.append(back);
      documentEvaluationRenderComparison(host, comparison, route);
      if (!route.detail) {
        status.textContent = "Comparacion cargada. Los estados actuales e historicos, las variantes no registradas y las paginas permanecen separados.";
        return;
      }
      const matchingVariant = (comparison.variants ?? []).find(variant => (variant.results ?? []).some(result => result.id === route.detail));
      const matchingResult = matchingVariant?.results?.find(result => result.id === route.detail);
      if (!matchingResult || !matchingVariant) {
        status.textContent = "El ID de detalle no aparece en la pagina de resultados visible del protocolo. No se consulto otra medicion.";
        return;
      }
      if (route.proposal && matchingResult.proposalResultId !== route.proposal) {
        status.textContent = "El resultado visible no coincide con el ProposalResultId exacto filtrado. No se consulto ni asocio.";
        return;
      }
      const detailQuery = new URLSearchParams({ historical: String(route.historical) });
      status.textContent = "Cargando el detalle de la medicion seleccionada.";
      const detail = await api(`/api/document-evaluations/results/${encodeURIComponent(route.detail)}?${detailQuery}`, { signal });
      if (!documentEvaluationsCurrent(signal, generation)) return;
      if (!detail.result || detail.result.id !== route.detail || detail.protocol?.id !== route.protocol) {
        status.textContent = "El detalle devuelto no coincide exactamente con los IDs de ruta. Se descarto.";
        return;
      }
      if (detail.run?.id !== matchingVariant.run?.id || detail.run?.variantKey !== matchingVariant.key
          || detail.current !== matchingResult.current || detail.run?.proposalResultId !== matchingResult.proposalResultId
          || (route.proposal && detail.run?.proposalResultId !== route.proposal)) {
        status.textContent = "El detalle no mantiene la misma salida congelada (ProposalResultId) que la fila seleccionada. Se descarto.";
        return;
      }
      const detailPanel = element("section", null, "review-results");
      detailPanel.append(element("h2", "Detalle y denominadores"));
      documentEvaluationRenderDetail(detailPanel, detail);
      host.append(detailPanel);
      status.textContent = "Detalle cargado desde la medicion registrada. TechnicalMeasurementOnly no equivale a aceptacion de fase.";
    } catch (error) {
      if (!documentEvaluationsCurrent(signal, generation) || error.name === "AbortError") return;
      status.textContent = error.message;
    }
  })();
}
