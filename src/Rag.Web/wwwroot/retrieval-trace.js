"use strict";

const retrievalTraceMaximumHits = 5;
const retrievalTraceMaximumScopeIds = 8;
const retrievalTraceCoverageNotes = {
  "hybrid-context": "La traza incluye la búsqueda y el contexto armado para esta consulta.",
  "hybrid-search": "La traza cubre el ranking disponible, sin detalle de armado de contexto.",
  "lexical-search": "La traza cubre la búsqueda léxica; no se informan señales vectoriales ni de fusión.",
  "answer-summary": "Solo se conserva el resumen de límites de respuesta; no se reconstruyó el contexto."
};

function retrievalTraceValue(value) {
  if (typeof value === "string") return value;
  if (typeof value === "boolean") return value ? "Sí" : "No";
  if (typeof value === "number" && Number.isFinite(value)) return String(value);
  return null;
}

function retrievalTraceAddPair(entries, label, value) {
  const formatted = retrievalTraceValue(value);
  if (formatted !== null) entries.push([label, formatted]);
}

function retrievalTraceDescriptionList(entries) {
  if (!entries.length) return null;
  const list = element("dl", null, "compact");
  for (const [label, value] of entries) list.append(element("dt", label), element("dd", value));
  return list;
}

function retrievalTraceTerms(value) {
  if (!Array.isArray(value)) return [];
  return value.filter(term => typeof term === "string" && term.length > 0).slice(0, 16);
}

function retrievalTraceCitationKey(resultId, evidenceId) {
  return typeof resultId === "string" && typeof evidenceId === "string"
    ? JSON.stringify([resultId, evidenceId]) : null;
}

function retrievalTraceAddScope(panel, trace) {
  const entries = [];
  retrievalTraceAddPair(entries, "Publicación", trace.publicationId);
  retrievalTraceAddPair(entries, "Índice (SHA-256)", trace.indexSha256);
  retrievalTraceAddPair(entries, "Solicitud de recuperación (SHA-256)", trace.requestSha256);
  retrievalTraceAddPair(entries, "Corpus en alcance", trace.corpusCount);
  const ids = Array.isArray(trace.corpusResultIds)
    ? trace.corpusResultIds.filter(value => typeof value === "string" && value.length > 0) : [];
  if (ids.length) {
    const shown = ids.slice(0, retrievalTraceMaximumScopeIds);
    entries.push([ids.length === 1 ? "Corpus seleccionado" : "Corpus seleccionados (muestra)",
      shown.join(" · ") + (ids.length > shown.length ? ` · y ${ids.length - shown.length} más` : "")]);
  }
  const list = retrievalTraceDescriptionList(entries);
  if (list) panel.append(element("h3", "Alcance exacto"), list);
}

function retrievalTraceAddTerms(parent, terms) {
  const values = retrievalTraceTerms(terms);
  if (values.length) parent.append(element("p", "Términos de recuperación: " + values.join(", "), "muted compact"));
}

function retrievalTraceAddHitList(parent, hits, citations, openCitation, answerSummary = false) {
  if (!Array.isArray(hits) || !hits.length) return;
  const byCitation = new Map();
  for (const citation of Array.isArray(citations) ? citations : []) {
    const key = retrievalTraceCitationKey(citation?.resultId, citation?.id);
    if (key) byCitation.set(key, citation);
  }
  const linked = [];
  for (const hit of hits) {
    const key = retrievalTraceCitationKey(hit?.resultId, hit?.evidenceId);
    const citation = key ? byCitation.get(key) : null;
    if (citation) linked.push({ hit, citation });
    if (linked.length >= retrievalTraceMaximumHits) break;
  }
  if (!linked.length) return;
  const list = element("ul", null, "retrieval-trace-hits");
  for (const { hit, citation } of linked) {
    const item = element("li");
    const docxLocator = window.documentDocxEvidence?.locatorOf(citation);
    const legacyLocation = citation.page
      ? citation.unitPath + " · página " + retrievalTraceValue(citation.page)
      : citation.unitPath;
    const location = docxLocator
      ? citation.unitPath + " · " + window.documentDocxEvidence.format(docxLocator)
      : legacyLocation;
    const action = element("button", "Abrir " + location, "secondary");
    action.type = "button";
    action.setAttribute("aria-label", "Abrir la cita de " + location + " en el lector de evidencia");
    action.addEventListener("click", () => openCitation(citation));
    item.append(action);
    const signals = [];
    retrievalTraceAddPair(signals, "Rango", hit.rank);
    retrievalTraceAddPair(signals, "Rango léxico", hit.lexicalRank);
    retrievalTraceAddPair(signals, "Rango vectorial", hit.vectorRank);
    retrievalTraceAddPair(signals, "Señal léxica", hit.lexicalScore);
    retrievalTraceAddPair(signals, "Señal vectorial", hit.vectorScore);
    retrievalTraceAddPair(signals, "Señal de fusión", hit.fusionScore);
    const matchedTerms = retrievalTraceTerms(hit.matchedTerms);
    if (matchedTerms.length) signals.push(["Términos coincidentes", matchedTerms.join(", ")]);
    const detail = retrievalTraceDescriptionList(signals);
    if (detail) item.append(detail);
    list.append(item);
  }
  parent.append(element("h4", "Rangos de las citas mostradas"), list,
    element("p", answerSummary
      ? "En una respuesta, solo se listan sus citas finales con señal; no es el ranking completo. Los conteos agregados pueden incluir otros candidatos."
      : "Solo se listan citas de este resultado con señales disponibles; otros candidatos pueden reflejarse en los conteos.", "muted compact"));
  if (hits.length > linked.length)
    parent.append(element("p", `Se muestran hasta ${retrievalTraceMaximumHits} de ${hits.length} citas devueltas con señales disponibles.`, "muted compact"));
}

function retrievalTraceAddLexical(parent, lexical, citations, openCitation) {
  if (!lexical || typeof lexical !== "object") return;
  parent.append(element("h3", "Búsqueda léxica"));
  const entries = [];
  retrievalTraceAddPair(entries, "Criterio de coincidencia", lexical.match);
  retrievalTraceAddPair(entries, "Pasajes encontrados", lexical.totalHits);
  retrievalTraceAddPair(entries, "Corpus parcial", lexical.partialCorpus);
  const list = retrievalTraceDescriptionList(entries);
  if (list) parent.append(list);
  retrievalTraceAddTerms(parent, lexical.terms);
  retrievalTraceAddHitList(parent, lexical.hits, citations, openCitation);
}

function retrievalTraceAddHybrid(parent, hybrid, citations, openCitation, answerSummary = false) {
  if (!hybrid || typeof hybrid !== "object") return;
  parent.append(element("h3", "Ranking híbrido"));
  const entries = [];
  const modeLabels = { lexical: "Léxico", hybrid: "Híbrido" };
  retrievalTraceAddPair(entries, "Modo", modeLabels[hybrid.mode] ?? hybrid.mode);
  retrievalTraceAddPair(entries, "Criterio de coincidencia", hybrid.match);
  retrievalTraceAddPair(entries, "Solicitud de búsqueda (SHA-256)", hybrid.searchRequestSha256);
  retrievalTraceAddPair(entries, "Ventana léxica", hybrid.lexicalWindow);
  retrievalTraceAddPair(entries, "Ventana vectorial", hybrid.vectorWindow);
  retrievalTraceAddPair(entries, "Top K", hybrid.topK);
  retrievalTraceAddPair(entries, "Umbral de coseno", hybrid.minCosine);
  retrievalTraceAddPair(entries, "Coincidencias léxicas", hybrid.lexicalMatches);
  retrievalTraceAddPair(entries, "Coincidencias vectoriales", hybrid.vectorMatches);
  retrievalTraceAddPair(entries, "Bajo el umbral vectorial", hybrid.belowCosine);
  retrievalTraceAddPair(entries, "Candidatos totales", hybrid.totalCandidates);
  retrievalTraceAddPair(entries, "Candidatos dentro de ventanas", hybrid.candidatesInWindows);
  retrievalTraceAddPair(entries, "Dentro de ventana léxica", hybrid.lexicalWindowCount);
  retrievalTraceAddPair(entries, "Dentro de ventana vectorial", hybrid.vectorWindowCount);
  retrievalTraceAddPair(entries, "Ranking limitado", hybrid.limited);
  const list = retrievalTraceDescriptionList(entries);
  if (list) parent.append(list);
  retrievalTraceAddTerms(parent, hybrid.terms);
  retrievalTraceAddHitList(parent, hybrid.hits, citations, openCitation, answerSummary);
}

function retrievalTraceAddContext(parent, context) {
  if (!context || typeof context !== "object") return;
  parent.append(element("h3", "Presupuesto y contexto"));
  const entries = [];
  retrievalTraceAddPair(entries, "Radio de vecinos", context.neighborRadius);
  if (context.expandDocxTableRows) retrievalTraceAddPair(entries, "Filas DOCX", "Misma fila, limitada por presupuesto");
  retrievalTraceAddPair(entries, "Máximo de recursos", context.maxResources);
  retrievalTraceAddPair(entries, "Máximo de pasajes", context.maxSegments);
  retrievalTraceAddPair(entries, "Máximo de bytes UTF-8", context.maxUtf8Bytes);
  retrievalTraceAddPair(entries, "Coincidencias", context.totalMatches);
  retrievalTraceAddPair(entries, "Anclas", context.anchorCount);
  retrievalTraceAddPair(entries, "Coincidencias fuera de ventana", context.matchesOutsideWindow);
  retrievalTraceAddPair(entries, "Recursos incluidos", context.includedResources);
  retrievalTraceAddPair(entries, "Pasajes incluidos", context.includedSegments);
  retrievalTraceAddPair(entries, "Bytes UTF-8 incluidos", context.utf8Bytes);
  retrievalTraceAddPair(entries, "Entrada parcial", context.partialInput);
  retrievalTraceAddPair(entries, "Contexto limitado", context.limited);
  const exclusions = context.exclusionCounts;
  retrievalTraceAddPair(entries, "Exclusiones por presupuesto de recursos", exclusions?.resourceBudget);
  retrievalTraceAddPair(entries, "Exclusiones por presupuesto de pasajes", exclusions?.segmentBudget);
  retrievalTraceAddPair(entries, "Exclusiones por presupuesto de bytes", exclusions?.utf8ByteBudget);
  retrievalTraceAddPair(entries, "Anclas no incluidas", exclusions?.anchorNotIncluded);
  const list = retrievalTraceDescriptionList(entries);
  if (list) parent.append(list);
}

function retrievalTraceAddAnswerSummary(parent, summary) {
  if (!summary || typeof summary !== "object") return;
  parent.append(element("h3", "Resumen de respuesta"));
  const entries = [];
  retrievalTraceAddPair(entries, "Estado", summary.status);
  retrievalTraceAddPair(entries, "Motivo registrado", summary.reason);
  retrievalTraceAddPair(entries, "Contexto limitado", summary.contextLimited);
  retrievalTraceAddPair(entries, "Ranking limitado", summary.rankingLimited);
  retrievalTraceAddPair(entries, "Corpus parcial", summary.partialCorpus);
  retrievalTraceAddPair(entries, "Pasajes omitidos del contexto", summary.contextOmissions);
  retrievalTraceAddPair(entries, "Pasajes omitidos de la entrada del modelo", summary.promptOmissions);
  retrievalTraceAddPair(entries, "Bytes UTF-8 de la entrada", summary.promptUtf8Bytes);
  retrievalTraceAddPair(entries, "Máximo de bytes UTF-8", summary.maxPromptUtf8Bytes);
  const list = retrievalTraceDescriptionList(entries);
  if (list) parent.append(list);
}

function renderRetrievalTrace(trace, citations, openCitation) {
  if (!trace || typeof trace !== "object"
    || !Object.prototype.hasOwnProperty.call(retrievalTraceCoverageNotes, trace.coverage)) return null;
  const panel = element("section", null, "panel retrieval-trace");
  panel.setAttribute("aria-labelledby", "retrieval-trace-title");
  const title = element("h2", "Cómo se recuperaron estos pasajes");
  title.id = "retrieval-trace-title";
  panel.append(title, badge("Cobertura: " + trace.coverage),
    element("p", retrievalTraceCoverageNotes[trace.coverage], "muted compact"));
  if (trace.lexical || trace.hybrid)
    panel.append(element("p", "Las señales describen el orden de recuperación; no demuestran certeza ni respaldo semántico.", "muted compact"));
  retrievalTraceAddScope(panel, trace);
  retrievalTraceAddLexical(panel, trace.lexical, citations, openCitation);
  retrievalTraceAddHybrid(panel, trace.hybrid, citations, openCitation, Boolean(trace.answerSummary));
  retrievalTraceAddContext(panel, trace.context);
  retrievalTraceAddAnswerSummary(panel, trace.answerSummary);
  return panel;
}
