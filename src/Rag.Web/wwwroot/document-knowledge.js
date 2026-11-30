"use strict";

let documentKnowledgeController;
let documentKnowledgeGeneration = 0;

function clearDocumentKnowledge() {
  const hadKnowledgeRequest = Boolean(documentKnowledgeController);
  documentKnowledgeGeneration++;
  documentKnowledgeController?.abort();
  documentKnowledgeController = null;
  if (hadKnowledgeRequest) {
    state.evidenceRequest?.abort();
    state.evidenceRequest = null;
    const evidence = byId("knowledge-evidence-body");
    if (evidence) evidence.textContent = "Selecciona una cita para verificar el original.";
  }
  const host = byId("knowledge-body");
  if (host) host.replaceChildren();
}

function knowledgeRoute(params) {
  const query = new URLSearchParams();
  for (const name of ["result", "after", "before", "q", "key", "from", "to", "limited", "matchNames", "analisis", "vista", "term", "offset", "direction", "depth", "maxNodes", "maxEdges", "field", "evidenceId", "limit"]) {
    const value = params.get(name);
    if (value) query.set(name, value);
  }
  return "#conocimiento" + (query.size ? "?" + query : "");
}

function knowledgeHeader(host, title, description) {
  const heading = byId("knowledge-title");
  if (heading) heading.textContent = title;
  host.append(element("p", description, "muted"));
}

function knowledgeStatus(host, message, tone = "") {
  const status = element("p", message, tone ? "alert " + tone : "compact");
  status.setAttribute("role", "status");
  host.append(status);
  return status;
}

function knowledgeValue(value) {
  if (value === null || value === undefined || value === "") return "Desconocido";
  return String(value);
}

function knowledgeConceptTitle(concept) {
  return [concept?.concept, concept?.key].filter(Boolean).join(" · ") || "Concepto sin nombre";
}

function knowledgeEdgeKind(kind) {
  return kind === "DeclaredDependency" ? "Dependencia declarada" : knowledgeValue(kind);
}

function knowledgeQuoteButton(quote) {
  const button = element("button", "Abrir evidencia en el original", "secondary");
  button.type = "button";
  button.addEventListener("click", () => openEvidence(
    { resultId: quote.corpusResultId, id: quote.evidenceId }, quote.text, "knowledge-evidence"));
  return button;
}

function knowledgeRouteLink(label, params) {
  const link = element("a", label, "button");
  link.href = knowledgeRoute(params);
  return link;
}

function knowledgeViewLinks(host, resultId, params, selected) {
  const tools = element("nav", null, "code-actions compact");
  tools.setAttribute("aria-label", "Vistas de conocimiento documental");
  const base = new URLSearchParams();
  base.set("result", resultId);
  if (params.get("q")) base.set("q", params.get("q"));
  if (params.get("limited") === "true") base.set("limited", "true");
  const search = new URLSearchParams(base);
  search.set("vista", "busqueda");
  tools.append(knowledgeRouteLink("Búsqueda", search));
  const dictionary = new URLSearchParams(base);
  dictionary.set("vista", "diccionario");
  if (params.get("term")) dictionary.set("term", params.get("term"));
  tools.append(knowledgeRouteLink("Diccionario", dictionary));
  const trace = new URLSearchParams(base);
  trace.set("vista", "recorrido");
  trace.set("direction", params.get("direction") || "dependencies");
  trace.set("depth", params.get("depth") || "2");
  if (params.get("key")) trace.set("key", params.get("key"));
  tools.append(knowledgeRouteLink("Recorrido de dependencias", trace));
  if (selected?.current === true) {
    const map = new URLSearchParams({ result: resultId, vista: "mapa" });
    for (const name of ["maxNodes", "maxEdges"]) if (params.has(name)) map.set(name, params.get(name));
    tools.append(knowledgeRouteLink("Mapa documental", map));
    const provenance = new URLSearchParams({ result: resultId, vista: "procedencia" });
    for (const name of ["key", "field", "evidenceId", "offset", "limit"])
      if (params.has(name)) provenance.set(name, params.get(name));
    tools.append(knowledgeRouteLink("Usos de citas", provenance));
  }
  if (selected?.current === true) {
    const route = new URLSearchParams({ result: resultId, vista: "ruta" });
    route.set("direction", params.has("direction") ? params.get("direction") : "dependencies");
    route.set("depth", params.has("depth") ? params.get("depth") : "2");
    for (const name of ["from", "to"]) if (params.has(name)) route.set(name, params.get(name));
    tools.append(knowledgeRouteLink("Ruta entre conceptos", route));
  }
  const comparison = new URLSearchParams({ vista: "comparar" });
  if (params.get("vista") === "comparar") {
    for (const name of ["result", "after", "before", "limited", "matchNames", "analisis", "depth"])
      if (params.has(name)) comparison.set(name, params.get(name));
  } else if (selected?.current) {
    comparison.set("result", resultId);
    comparison.set("after", resultId);
  }
  tools.append(knowledgeRouteLink("Comparar revisiones", comparison));
  if (selected?.current === true) {
    const editorial = element("a", "Preparar publicación", "button");
    editorial.href = "/editorial.html?result=" + encodeURIComponent(resultId);
    editorial.hidden = true;
    editorial.dataset.editorialShortcut = resultId;
    tools.append(editorial);
    fetch("/api/editorial/session", { headers: { Accept: "application/json" } })
      .then(response => response.ok ? response.json() : null)
      .then(session => { if (session?.mode === "editor") editorial.hidden = false; })
      .catch(() => {});
  }
  host.append(tools);
}

function knowledgeDictionaryLink(resultId, key, params) {
  const target = new URLSearchParams();
  target.set("result", resultId);
  target.set("vista", "ficha");
  target.set("key", key);
  if (params.get("q")) target.set("q", params.get("q"));
  if (params.get("limited") === "true") target.set("limited", "true");
  for (const name of ["from", "to", "direction", "depth"])
    if (params.has(name)) target.set(name, params.get(name));
  return knowledgeRouteLink("Abrir ficha de «" + key + "»", target);
}

function knowledgeViewParametersProblem(view, params) {
  const repeated = [...new Set([...params.keys()])].filter(name => params.getAll(name).length > 1);
  if (repeated.length) return "El enlace repite estos parámetros: " + repeated.join(", ") + ". No se eligió un valor.";
  const strictViews = {
    mapa: new Set(["result", "vista", "maxNodes", "maxEdges"]),
    procedencia: new Set(["result", "vista", "key", "field", "evidenceId", "offset", "limit"]),
    ficha: new Set(["result", "vista", "key", "q", "limited", "from", "to", "direction", "depth"])
  };
  const allowed = strictViews[view];
  if (!allowed) return "";
  const unexpected = [...new Set([...params.keys()])].filter(name => !allowed.has(name));
  if (unexpected.length) return "El enlace contiene parámetros no permitidos para esta vista: " + unexpected.join(", ") + ".";
  if (!params.has("result") || params.get("result") === "")
    return "Esta vista requiere un ID de expediente explícito. No se seleccionó otro expediente.";
  if (view === "ficha") {
    if (!params.has("key") || params.get("key") === "") return "La ficha requiere una clave exacta. No se eligió otra clave.";
    if (!/^[\p{L}\p{N}_-]{1,80}$/u.test(params.get("key"))) return "La clave de la ficha no cumple la sintaxis permitida. No se eligió otra clave.";
  }
  if (view === "mapa") {
    for (const [name, minimum, maximum] of [["maxNodes", 1, 25], ["maxEdges", 0, 100]]) {
      if (!params.has(name)) continue;
      const raw = params.get(name);
      if (!/^(0|[1-9]\d*)$/.test(raw) || Number(raw) < minimum || Number(raw) > maximum)
        return "El parámetro " + name + " debe ser un entero entre " + minimum + " y " + maximum + ".";
    }
  }
  if (view === "procedencia") {
    if (params.has("key") && !/^[\p{L}\p{N}_-]{1,80}$/u.test(params.get("key")))
      return "La clave de filtro debe tener de 1 a 80 letras o dígitos Unicode, guion bajo o guion.";
    const fields = new Set(["Definition", "Condition", "Effect", "Exception", "Scope", "Validity"]);
    if (params.has("field") && !fields.has(params.get("field"))) return "El campo de cita no pertenece al contrato permitido.";
    if (params.has("evidenceId") && !/^[0-9a-f]{64}$/.test(params.get("evidenceId")))
      return "El ID de evidencia debe ser el SHA-256 literal de 64 caracteres hexadecimales minúsculos.";
    for (const [name, minimum, maximum] of [["offset", 0, 1000000], ["limit", 1, 20]]) {
      if (!params.has(name)) continue;
      const raw = params.get(name);
      if (!/^(0|[1-9]\d*)$/.test(raw) || Number(raw) < minimum || Number(raw) > maximum)
        return "El parámetro " + name + " debe ser un entero entre " + minimum + " y " + maximum + ".";
    }
  }
  return "";
}

async function knowledgeLoadDictionary(host, resultId, params, signal, generation) {
  const section = element("section", null, "panel");
  section.append(element("h2", "Diccionario de nombres"),
    element("p", "Busca conceptos, nombres y alias del expediente. Las coincidencias ambiguas se muestran como opciones separadas.", "muted compact"));
  const form = element("form", null, "judgment-form");
  const term = element("input");
  term.type = "search";
  term.name = "term";
  term.maxLength = 160;
  term.value = params.get("term") ?? "";
  term.placeholder = "Nombre o alias";
  const label = element("label", "Término del diccionario");
  label.append(term);
  const submit = element("button", "Consultar diccionario", "secondary");
  submit.type = "submit";
  form.append(label, submit);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const next = new URLSearchParams();
    next.set("result", resultId);
    next.set("vista", "diccionario");
    if (term.value.trim()) next.set("term", term.value.trim());
    location.hash = knowledgeRoute(next);
  });
  section.append(form);
  host.append(section);
  const offsetValue = Number.parseInt(params.get("offset") ?? "0", 10);
  const offset = Number.isInteger(offsetValue) && offsetValue >= 0 && offsetValue <= 1000000 ? offsetValue : 0;
  const query = new URLSearchParams({ offset: String(offset) });
  if (term.value.trim()) query.set("q", term.value.trim());
  section.append(element("p", "Consultando el diccionario…", "muted compact"));
  try {
    const page = await api(`/api/document-knowledge/${encodeURIComponent(resultId)}/dictionary?${query}`, { signal });
    if (signal.aborted || generation !== documentKnowledgeGeneration) return;
    section.lastChild.remove();
    section.append(element("p", `${page.total ?? page.items?.length ?? 0} coincidencia(s)${page.term ? " para «" + page.term + "»" : ""}.`, "muted compact"));
    for (const item of page.items ?? []) {
      const row = element("article", null, "panel");
      row.append(element("h3", item.term), element("p", item.kind === "Alias" ? "Alias" : "Nombre de concepto", "compact"));
      if (item.ambiguous) row.append(badge("Coincidencia ambigua · elige un candidato", "warning"));
      row.append(knowledgeDictionaryLink(resultId, item.key, params));
      section.append(row);
    }
    if (!(page.items?.length)) section.append(element("p", "No se encontraron términos en esta página.", "compact"));
    const paging = element("div", null, "code-actions compact");
    if (offset > 0) {
      const previous = new URLSearchParams({ result: resultId, vista: "diccionario", offset: String(Math.max(0, offset - 20)) });
      if (term.value.trim()) previous.set("term", term.value.trim());
      paging.append(knowledgeRouteLink("Página anterior", previous));
    }
    if (page.hasMore) {
      const next = new URLSearchParams({ result: resultId, vista: "diccionario", offset: String(offset + 20) });
      if (term.value.trim()) next.set("term", term.value.trim());
      paging.append(knowledgeRouteLink("Página siguiente", next));
    }
    if (paging.childElementCount) section.append(paging);
  } catch (error) {
    if (error.name !== "AbortError" && generation === documentKnowledgeGeneration)
      section.append(element("p", "No se pudo consultar el diccionario: " + error.message, "alert"));
  }
}

function knowledgeTraceControls(host, resultId, params) {
  const section = element("section", null, "panel");
  section.append(element("h2", "Recorrido de dependencias"), element("p", "Sigue relaciones declaradas en el expediente. Un recorrido no demuestra causalidad ni ejecución.", "muted compact"));
  const form = element("form", null, "judgment-form");
  const key = element("input");
  key.type = "search";
  key.name = "key";
  key.required = true;
  key.maxLength = 256;
  key.value = params.get("key") ?? "";
  key.placeholder = "Clave exacta del concepto";
  const keyLabel = element("label", "Concepto de inicio");
  keyLabel.append(key);
  const direction = element("select");
  direction.append(option("dependencies", "Hacia sus dependencias"), option("dependents", "Hacia sus dependientes"));
  direction.value = params.get("direction") === "dependents" ? "dependents" : "dependencies";
  const directionLabel = element("label", "Dirección");
  directionLabel.append(direction);
  const depth = element("select");
  for (let value = 0; value <= 5; value++) depth.append(option(String(value), String(value) + (value === 1 ? " nivel" : " niveles")));
  depth.value = /^[0-5]$/.test(params.get("depth") ?? "") ? params.get("depth") : "2";
  const depthLabel = element("label", "Profundidad máxima");
  depthLabel.append(depth);
  const submit = element("button", "Recorrer relaciones", "secondary");
  submit.type = "submit";
  form.append(keyLabel, directionLabel, depthLabel, submit);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const next = new URLSearchParams({ result: resultId, vista: "recorrido", key: key.value.trim(), direction: direction.value, depth: depth.value });
    location.hash = knowledgeRoute(next);
  });
  section.append(form);
  host.append(section);
  return { section, key: key.value.trim(), direction: direction.value, depth: depth.value };
}

async function knowledgeLoadTrace(host, resultId, params, signal, generation, current) {
  const controls = knowledgeTraceControls(host, resultId, params);
  if (!controls.key) return;
  const query = new URLSearchParams({ key: controls.key, direction: controls.direction, depth: controls.depth });
  const pending = element("p", "Recorriendo relaciones…", "muted compact");
  controls.section.append(pending);
  try {
    const trace = await api(`/api/document-knowledge/${encodeURIComponent(resultId)}/trace?${query}`, { signal });
    if (signal.aborted || generation !== documentKnowledgeGeneration) return;
    pending.remove();
    const status = trace.complete ? "Recorrido completo" : "Recorrido con fronteras pendientes";
    controls.section.append(badge(status, trace.complete ? "good" : "warning"),
      badge(trace.direction === "dependents" ? "Dependientes" : "Dependencias"),
      element("p", `${trace.visits?.length ?? 0} concepto(s) · profundidad máxima ${controls.depth}.`, "muted compact"));
    const visits = trace.visits ?? [];
    const visitById = new Map(visits.map(visit => [visit.concept?.id, visit]));
    const edgeById = new Map((trace.edges ?? []).map(edge => [edge.id, edge]));
    for (const visit of visits) {
      const row = element("article", null, "panel");
      const parent = visit.parentConceptId ? visitById.get(visit.parentConceptId)?.concept : null;
      row.append(element("h3", knowledgeConceptTitle(visit.concept)),
        element("p", `Nivel ${visit.depth}${visit.parentConceptId ? " · desde " + (parent ? knowledgeConceptTitle(parent) : "una relación previa") : " · inicio"}`, "compact"));
      const via = edgeById.get(visit.viaEdgeId);
      if (via?.kind) row.append(element("p", "Relación: " + knowledgeEdgeKind(via.kind), "muted compact"));
      if (visit.concept?.key) row.append(knowledgeDictionaryLink(resultId, visit.concept.key, params));
      if (current === true && visit.concept?.key)
        row.append(documentKnowledgeRouteActionLink("Usar como origen", resultId, visit.concept.key, params, "from"),
          documentKnowledgeRouteActionLink("Usar como destino", resultId, visit.concept.key, params, "to"));
      controls.section.append(row);
    }
    for (const boundary of trace.frontier ?? []) {
      const item = element("p", null, "alert");
      const reason = ({
        DepthBudget: "Se alcanzó la profundidad elegida.",
        NodeBudget: "Se alcanzó el límite de conceptos del recorrido.",
        EdgeBudget: "Se alcanzó el límite de relaciones del recorrido."
      })[boundary.reason] ?? "El recorrido quedó limitado por una frontera.";
      const nextConcept = visitById.get(boundary.nextConceptId)?.concept;
      item.append(element("strong", "Frontera: "), document.createTextNode(`${reason}${boundary.edge?.kind ? " Relación: " + knowledgeEdgeKind(boundary.edge.kind) + "." : ""}${nextConcept ? " Concepto siguiente: " + knowledgeConceptTitle(nextConcept) + "." : ""}`));
      controls.section.append(item);
    }
    if (!visits.length) controls.section.append(element("p", "El recorrido no devolvió conceptos.", "compact"));
  } catch (error) {
    if (error.name !== "AbortError" && generation === documentKnowledgeGeneration)
      controls.section.append(element("p", "No se pudo completar el recorrido: " + error.message, "alert"));
  }
}

function knowledgeRenderConcept(host, concept, resultId) {
  const section = element("section", null, "review-results");
  section.append(element("h3", knowledgeConceptTitle(concept)));
  if (concept.attestation) section.append(badge(concept.attestation === "DeclaredLocally"
    ? "Propuesta declarada localmente" : "Atribución: " + concept.attestation));
  if (concept.aliases?.length) section.append(element("p", "Nombres relacionados: " + concept.aliases.join(", "), "compact"));
  section.append(element("p", "Los campos sin evidencia suficiente permanecen desconocidos. Las propuestas requieren revisión.", "muted compact"));

  const fields = concept.fields ?? [];
  if (fields.length) {
    section.append(codeTable(["Campo", "Propuesta", "Estado", "Evidencia"], fields.map(field => {
      const evidence = element("div");
      if (field.quotes?.length) for (const quote of field.quotes) {
        const row = element("p", null, "compact");
        row.append(element("q", quote.text ?? "Cita sin texto"), document.createTextNode(" "), knowledgeQuoteButton(quote));
        if (quote.evidenceId) {
          const inverse = new URLSearchParams({ result: resultId, vista: "procedencia", evidenceId: quote.evidenceId });
          row.append(document.createTextNode(" "), knowledgeRouteLink("Ver otros usos de esta evidencia", inverse));
        }
        evidence.append(row);
      } else evidence.textContent = "Sin cita asociada";
      return [field.kind, knowledgeValue(field.proposal), field.state === "Unknown" ? "Desconocido" : knowledgeValue(field.state), evidence];
    }), "No hay campos registrados."));
  } else section.append(element("p", "No hay campos registrados para este concepto.", "compact"));
  if (concept.dependsOnConceptIds?.length) section.append(element("p", "Dependencias declaradas: " + concept.dependsOnConceptIds.join(", "), "compact"));
  host.append(section);
}

function knowledgeRenderCitations(host, page, signal, resultId) {
  if (!page) return;
  const section = element("section", null, "review-results");
  section.append(element("h3", "Citas del concepto"));
  section.append(element("p", `${page.total} cita(s) registradas${page.hasMore ? "; hay más disponibles" : ""}.`, "muted compact"));
  for (const item of page.items ?? []) {
    const card = element("article", null, "panel");
    card.append(element("h4", [item.fieldKind, item.key].filter(Boolean).join(" · ")),
      element("blockquote", item.quote?.text ?? "Cita sin texto"),
      element("p", item.evidence?.unitPath ?? item.quote?.unitPath ?? "Ubicación no disponible", "compact"));
    if (item.quote) {
      card.append(knowledgeQuoteButton(item.quote));
      if (item.quote.evidenceId) {
        const inverse = new URLSearchParams({ result: resultId, vista: "procedencia", evidenceId: item.quote.evidenceId });
        card.append(knowledgeRouteLink("Ver otros usos de esta evidencia", inverse));
      }
    }
    section.append(card);
  }
  if (!(page.items?.length)) section.append(element("p", "No se encontraron citas para mostrar.", "compact"));
  if (signal.aborted) return;
  host.append(section);
}

async function knowledgeLoadSelection(host, params, signal, generation) {
  const resultId = params.get("result");
  const key = params.get("key");
  if (!resultId || !key) return;
  const section = element("section", null, "panel");
  section.append(element("h2", "Ficha del concepto"), element("p", "Consultando ficha y citas…", "muted compact"));
  host.append(section);
  try {
    const encodedResult = encodeURIComponent(resultId);
    const suffix = "?key=" + encodeURIComponent(key);
    const [card, citations] = await Promise.all([
      api(`/api/document-knowledge/${encodedResult}/card${suffix}`, { signal }),
      api(`/api/document-knowledge/${encodedResult}/citations${suffix}`, { signal })
    ]);
    if (signal.aborted || generation !== documentKnowledgeGeneration) return;
    section.replaceChildren(element("h2", knowledgeConceptTitle(card.concept)));
    const header = card.header ?? {};
    section.append(badge(header.current ? "Expediente vigente" : "Expediente histórico", header.current ? "good" : "warning"),
      badge(header.limitedContext ? "Contexto parcial" : "Contexto completo"),
      element("p", `${header.unknownFields ?? 0} campo(s) desconocido(s) · ${header.uncitedFields ?? 0} campo(s) sin cita`, "muted compact"),
      element("p", header.scopeStatement ?? "Alcance no declarado.", "muted compact"));
    knowledgeRenderConcept(section, card.concept, resultId);
    const provenance = new URLSearchParams({ result: resultId, vista: "procedencia", key: card.concept.key });
    section.append(knowledgeRouteLink("Ver citas paginadas de este concepto", provenance));
    if (header.current === true && card.concept?.key)
      section.append(documentKnowledgeRouteActionLink("Usar como origen de una ruta", resultId, card.concept.key, params, "from"),
        documentKnowledgeRouteActionLink("Usar como destino de una ruta", resultId, card.concept.key, params, "to"));
    if (card.dependencies?.length) section.append(codeTable(["Relación", "Destino"], card.dependencies.map(edge => [edge.kind, edge.toConceptId]), ""));
    if (card.dependents?.length) section.append(codeTable(["Relación", "Origen"], card.dependents.map(edge => [edge.kind, edge.fromConceptId]), ""));
    if (card.discrepancies?.length) section.append(codeTable(["Discrepancia", "Categoría", "Estado"],
      card.discrepancies.map(item => [item.key, item.category, item.state]), ""));
    if (card.knownCycles?.length) section.append(element("p", "Ciclos conocidos: " + card.knownCycles.map(cycle => cycle.join(" → ")).join("; "), "compact"));
    knowledgeRenderCitations(section, citations, signal, resultId);
  } catch (error) {
    if (error.name === "AbortError" || generation !== documentKnowledgeGeneration) return;
    section.replaceChildren(element("p", "No se pudo cargar la ficha: " + error.message, "alert"));
  }
}

function knowledgeComparisonFlag(value) {
  return value === true ? "Sí" : value === false ? "No" : "Desconocido";
}

function knowledgeComparisonRevisionLabel(revision) {
  const key = revision?.key ?? revision?.id ?? "Registro";
  return knowledgeValue(key) + " · revisión " + knowledgeValue(revision?.revision) + " · " + knowledgeValue(revision?.id);
}

function knowledgeComparisonHeaderCard(title, header, revision) {
  const card = element("section", null, "panel");
  card.append(element("h3", title));
  if (revision) card.append(element("p", "Registro: " + knowledgeComparisonRevisionLabel(revision), "compact"));
  const rows = [
    ["ID del expediente", header?.resultId ?? revision?.id],
    ["ID del contexto", header?.contextResultId],
    ["SHA-256 del modelo", header?.modelSha256],
    ["Vigencia registrada", header?.current === true ? "Vigente" : header?.current === false ? "Histórico" : "Desconocido"],
    ["Contexto parcial", knowledgeComparisonFlag(header?.limitedContext)],
    ["Campos desconocidos", header?.unknownFields],
    ["Campos sin cita", header?.uncitedFields],
    ["Versión", header?.version]
  ];
  card.append(codeTable(["Cabecera", "Valor"], rows.map(([key, value]) => [key, knowledgeValue(value)]), ""));
  if (header?.corpora?.length) {
    card.append(element("h4", "Corpus registrado"));
    card.append(codeTable(["Resultado", "Fuente", "Snapshot", "Perfil", "Generación", "Completo"],
      header.corpora.map(corpus => [
        corpus.resultId, corpus.sourceId, corpus.snapshotId, corpus.profileId,
        corpus.generation, knowledgeComparisonFlag(corpus.complete)
      ].map(knowledgeValue)), ""));
  }
  card.append(element("p", header?.scopeStatement ?? "Alcance no declarado.", "muted compact"));
  return card;
}

function knowledgeComparisonQuote(host, quote, side) {
  const card = element("article", null, "panel");
  card.append(element("h5", side));
  const pdfPage = quote.location?.pdfPage ?? quote.location?.page;
  const csvLocator = window.documentCsvEvidence?.locatorOf(quote);
  const isCsv = csvLocator !== null || window.documentCsvEvidence?.isCsvPath(quote) === true;
  const docxLocator = window.documentDocxEvidence?.locatorOf(quote);
  const legacyLocation = [quote.unitPath, pdfPage ? "página " + pdfPage : null,
    quote.location?.byteOffset !== undefined ? "byte " + quote.location.byteOffset : null,
    quote.location?.byteLength !== undefined ? quote.location.byteLength + " bytes" : null,
    quote.startUtf16 !== undefined ? "rango UTF-16 desde " + quote.startUtf16 : null]
    .filter(value => value !== null && value !== undefined && value !== "").join(" · ");
  const location = isCsv
    ? [quote.unitPath, window.documentCsvEvidence.locationText(quote)].filter(Boolean).join(" · ")
    : docxLocator
    ? [quote.unitPath, window.documentDocxEvidence.format(docxLocator)].filter(Boolean).join(" · ")
    : legacyLocation;
  card.append(element("p", location || "Ubicación no disponible.", "compact"),
    ...(isCsv ? [element("p", "Texto derivado de fila CSV; no es literal del original. RAG no ejecuta fórmulas; una hoja de cálculo externa podría interpretarlas.", "muted compact")] : []),
    element("blockquote", quote.text ?? "Cita sin texto"));
  card.append(codeTable(["Huella", "Valor"], [
    ["SHA-256 de la cita", knowledgeValue(quote.sha256)],
    ["SHA-256 de la fuente", knowledgeValue(quote.sourceSha256)],
    ["Fuente", knowledgeValue(quote.sourceId)],
    ["Snapshot", knowledgeValue(quote.snapshotId)],
    ["Generación", knowledgeValue(quote.generation)]
  ], ""));
  if (quote.corpusResultId && quote.evidenceId) card.append(knowledgeQuoteButton(quote));
  return host.append(card);
}

function knowledgeComparisonFieldSide(title, field) {
  const side = element("article", null, "panel");
  side.append(element("h5", title));
  if (!field) {
    side.append(badge("Campo ausente en este registro", "warning"),
      element("p", "Propuesta y estado: desconocidos.", "compact"));
    return side;
  }
  side.append(element("p", "Propuesta: " + knowledgeValue(field.proposal), "compact"),
    element("p", "Estado de soporte: " + knowledgeValue(field.state), "compact"));
  if (field.state === "Unknown" || field.proposal === null || field.proposal === undefined)
    side.append(badge("Dato desconocido o no propuesto", "warning"));
  const quotes = field.quotes ?? [];
  if (quotes.length) {
    side.append(element("p", quotes.length + " cita(s) registradas.", "muted compact"));
    for (const quote of quotes) knowledgeComparisonQuote(side, quote, "Cita");
  } else side.append(element("p", "Sin citas registradas para este campo.", "muted compact"));
  return side;
}

function knowledgeRenderComparisonField(host, field) {
  const card = element("article", null, "panel");
  card.append(element("h4", "Campo: " + knowledgeValue(field.kind)),
    badge("Cambio: " + knowledgeValue(field.status), field.supportStateChanged ? "warning" : ""),
    element("p", "Cambió el estado de soporte: " + knowledgeComparisonFlag(field.supportStateChanged), "compact"));
  const sides = element("div", null, "review-results");
  sides.append(knowledgeComparisonFieldSide("Antes", field.before), knowledgeComparisonFieldSide("Después", field.after));
  card.append(sides);
  if (field.citations?.length) {
    card.append(element("h5", "Cambios de localizador y citas"));
    card.append(codeTable(["Localizador", "Estado", "Archivo cambió", "Texto cambió", "Bytes cambiaron", "Procedencia cambió"],
      field.citations.map(item => [
        item.locatorId, item.status, knowledgeComparisonFlag(item.sourceFileChanged),
        knowledgeComparisonFlag(item.quoteTextChanged), knowledgeComparisonFlag(item.quoteBytesChanged),
        knowledgeComparisonFlag(item.provenanceChanged)
      ]), ""));
  }
  host.append(card);
}

function knowledgeRenderComparisonReport(host, report, beforeRevision, afterRevision) {
  const heads = element("div", null, "review-results");
  heads.append(
    knowledgeComparisonHeaderCard("Antes · registro histórico", report.before, beforeRevision),
    knowledgeComparisonHeaderCard("Después · registro vigente", report.after, afterRevision));
  host.append(heads);

  const summary = element("section", null, "panel");
  summary.append(element("h3", "Resumen de la comparación"),
    badge(report.complete ? "Comparación completa" : "Comparación incompleta", report.complete ? "good" : "warning"),
    element("p", "Declaraciones registradas; una diferencia no demuestra causalidad, ejecución ni una regla aprobada.", "muted compact"));
  summary.append(codeTable(["Medida", "Valor"], [
    ["Pares candidatos", report.candidatePairs],
    ["Pares comparados", report.pairs?.length ?? 0],
    ["Límite de pares", report.spec?.maxPairs],
    ["Límite de campos", report.spec?.maxFields],
    ["Límite de citas", report.spec?.maxCitations],
    ["Omisiones", report.omissions?.length ?? 0],
    ["Ambigüedades", report.ambiguities?.length ?? 0],
    ["Discrepancias registradas", report.conflicts?.length ?? 0],
    ["Semillas para revisión potencial", report.reviewSeeds?.length ?? 0],
    ["Cambió la familia", knowledgeComparisonFlag(report.familyChanged)]
  ].map(row => row.map(knowledgeValue)), ""));
  if (report.scopeStatement) summary.append(element("p", report.scopeStatement, "muted compact"));
  if (report.sourceSetChanges?.length) {
    summary.append(element("h4", "Cambios declarados en conjuntos de fuentes"));
    summary.append(codeTable(["Cambio"], report.sourceSetChanges.map(value => [value]), ""));
  }
  if (report.profileChanges?.length) {
    summary.append(element("h4", "Cambios declarados en perfiles"));
    summary.append(codeTable(["Cambio"], report.profileChanges.map(value => [value]), ""));
  }
  host.append(summary);

  const pairs = report.pairs ?? [];
  const pairSection = element("section", null, "review-results");
  pairSection.append(element("h3", "Cambios por concepto y campo"));
  if (!pairs.length) pairSection.append(element("p", "No hay pares comparables en el resultado.", "compact"));
  for (const pair of pairs) {
    const card = element("article", null, "panel");
    card.append(element("h4", "Antes: " + knowledgeValue(pair.beforeKey) + " → Después: " + knowledgeValue(pair.afterKey)),
      badge("Correspondencia: " + knowledgeValue(pair.matchKind)),
      element("p", "Estado de dependencias: " + knowledgeValue(pair.dependencyStatus), "compact"));
    if (pair.metadataChanges?.length) {
      card.append(element("h5", "Metadatos con diferencias"));
      card.append(codeTable(["Dato"], pair.metadataChanges.map(value => [value]), ""));
    }
    card.append(codeTable(["Dato", "Antes", "Después"], [[
      "Dependencias declaradas",
      (pair.beforeDependencies ?? []).join(", ") || "Ninguna registrada",
      (pair.afterDependencies ?? []).join(", ") || "Ninguna registrada"
    ]], ""));
    if (pair.unmappedBeforeDependencies?.length || pair.unmappedAfterDependencies?.length) {
      card.append(codeTable(["Dato", "Antes", "Después"], [[
        "Dependencias sin correspondencia",
        (pair.unmappedBeforeDependencies ?? []).join(", ") || "Ninguna",
        (pair.unmappedAfterDependencies ?? []).join(", ") || "Ninguna"
      ]], ""));
    }
    const fields = pair.fields ?? [];
    if (fields.length) for (const field of fields) knowledgeRenderComparisonField(card, field);
    else card.append(element("p", "No hay cambios de campo reportados para este par.", "muted compact"));
    pairSection.append(card);
  }
  host.append(pairSection);

  if (report.omissions?.length) {
    const section = element("section", null, "review-results");
    section.append(element("h3", "Pares omitidos"));
    section.append(codeTable(["Antes", "Después", "Correspondencia", "Motivo"],
      report.omissions.map(item => [
        item.pair?.beforeKey, item.pair?.afterKey, item.matchKind, item.reason
      ].map(knowledgeValue)), ""));
    host.append(section);
  }
  if (report.ambiguities?.length) {
    const section = element("section", null, "review-results");
    section.append(element("h3", "Ambigüedades de correspondencia"));
    section.append(codeTable(["Nombre", "Claves antes", "Claves después"],
      report.ambiguities.map(item => [
        item.name, (item.beforeKeys ?? []).join(", ") || "Ninguna",
        (item.afterKeys ?? []).join(", ") || "Ninguna"
      ]), ""));
    host.append(section);
  }
  if (report.unmatchedBeforeKeys?.length || report.unmatchedAfterKeys?.length) {
    const section = element("section", null, "review-results");
    section.append(element("h3", "Conceptos sin correspondencia"));
    section.append(codeTable(["Solo antes", "Solo después"], [[
      (report.unmatchedBeforeKeys ?? []).join(", ") || "Ninguno",
      (report.unmatchedAfterKeys ?? []).join(", ") || "Ninguno"
    ]], ""));
    host.append(section);
  }
  if (report.conflicts?.length) {
    const section = element("section", null, "review-results");
    section.append(element("h3", "Discrepancias registradas"));
    section.append(codeTable(["Clave", "Antes", "Después", "Estado"],
      report.conflicts.map(item => [
        item.key,
        item.before ? [item.before.category, item.before.state, item.before.note].filter(Boolean).join(" · ") : "No registrada",
        item.after ? [item.after.category, item.after.state, item.after.note].filter(Boolean).join(" · ") : "No registrada",
        item.status
      ].map(knowledgeValue)), ""));
    host.append(section);
  }
  if (report.reviewSeeds?.length) {
    const section = element("section", null, "review-results");
    section.append(element("h3", "Semillas candidatas de revisión potencial"),
      element("p", "Son declaraciones para orientar una revisión humana, no una inferencia causal.", "muted compact"));
    section.append(codeTable(["Clave", "Motivos declarados"],
      report.reviewSeeds.map(seed => [seed.key, (seed.reasons ?? []).join(", ") || "Motivo no especificado"]), ""));
    host.append(section);
  }
  if (report.beforeCycles?.length || report.afterCycles?.length) {
    const section = element("section", null, "review-results");
    section.append(element("h3", "Ciclos declarados"));
    section.append(codeTable(["Antes", "Después"], [[
      (report.beforeCycles ?? []).map(cycle => cycle.join(" → ")).join("; ") || "Ninguno registrado",
      (report.afterCycles ?? []).map(cycle => cycle.join(" → ")).join("; ") || "Ninguno registrado"
    ]], ""));
    host.append(section);
  }
}

function knowledgeImpactBoundaryReason(reason) {
  return ({
    DepthBudget: "Se alcanzó la profundidad seleccionada.",
    NodeBudget: "Se alcanzó el límite de visitas.",
    EdgeBudget: "Se alcanzó el límite de relaciones."
  })[reason] ?? knowledgeValue(reason);
}

function knowledgeRenderComparisonImpact(host, impact) {
  const section = element("section", null, "review-results");
  section.append(element("h3", "Revisión potencial de dependientes"),
    badge(impact.complete ? "Recorrido completo dentro de los límites" : "Recorrido incompleto o limitado",
      impact.complete ? "good" : "warning"),
    element("p", "Dependientes potenciales basados en relaciones declaradas. No se atribuye causalidad, ejecución ni aprobación de reglas.", "muted compact"));
  const budget = impact.budget ?? {};
  section.append(codeTable(["Límite", "Presupuesto"], [
    ["Semillas máximas", budget.maxSeeds],
    ["Visitas máximas", budget.maxVisits],
    ["Aristas máximas", budget.maxEdges],
    ["Profundidad máxima", budget.maxDepth],
    ["Visitas realizadas", impact.visits],
    ["Aristas recorridas", impact.edges],
    ["Resultado completo", knowledgeComparisonFlag(impact.complete)]
  ].map(row => row.map(knowledgeValue)), ""));
  if (impact.scopeStatement) section.append(element("p", impact.scopeStatement, "muted compact"));

  const traces = impact.traces ?? [];
  if (!traces.length) section.append(element("p", "No se devolvieron recorridos de dependientes.", "compact"));
  for (const trace of traces) {
    const card = element("article", null, "panel");
    card.append(element("h4", "Semilla de recorrido: " + knowledgeValue(trace.rootConceptId)),
      badge(trace.complete ? "Recorrido completo" : "Recorrido limitado", trace.complete ? "good" : "warning"),
      element("p", (trace.visits?.length ?? 0) + " dependiente(s) potencial(es) visitado(s).", "compact"));
    const edgeById = new Map((trace.edges ?? []).map(edge => [edge.id, edge]));
    for (const visit of trace.visits ?? []) {
      const via = edgeById.get(visit.viaEdgeId);
      card.append(element("p", "Nivel " + knowledgeValue(visit.depth) + " · " +
        knowledgeConceptTitle(visit.concept) +
        (visit.parentConceptId ? " · desde " + visit.parentConceptId : " · semilla") +
        (via?.kind ? " · relación " + knowledgeEdgeKind(via.kind) : ""), "compact"));
    }
    for (const boundary of trace.frontier ?? []) {
      card.append(element("p", "Frontera: " + knowledgeImpactBoundaryReason(boundary.reason) +
        " · siguiente concepto " + knowledgeValue(boundary.nextConceptId) +
        (boundary.edge?.kind ? " · relación " + knowledgeEdgeKind(boundary.edge.kind) : ""), "alert"));
    }
    section.append(card);
  }
  if (impact.skippedSeeds?.length) {
    section.append(element("h4", "Semillas omitidas"));
    section.append(codeTable(["Clave", "Motivo"], impact.skippedSeeds.map(item => [item.key, item.reason]), ""));
  }
  host.append(section);
}

function knowledgeNewestComparisonRevision(revisions) {
  return revisions.slice().sort((left, right) => {
    const a = Number(left.revision);
    const b = Number(right.revision);
    return Number.isFinite(a) && Number.isFinite(b) ? b - a : 0;
  })[0] ?? null;
}

function knowledgeRememberComparisonRoute(afterId, beforeId, limited, matchNames, depth, analysis) {
  const params = new URLSearchParams({
    result: afterId, after: afterId, before: beforeId, vista: "comparar",
    limited: String(limited), matchNames: String(matchNames), depth: String(depth)
  });
  if (analysis === "impacto") params.set("analisis", "impacto");
  const route = knowledgeRoute(params);
  if (location.hash !== route) history.replaceState(history.state, "", route);
}

async function knowledgeLoadComparison(host, params, results, signal, generation) {
  const section = element("section", null, "panel");
  section.append(element("h2", "Comparación histórica y revisión potencial"),
    element("p", "Esta vista compara declaraciones registradas. El recorrido es una revisión potencial, no demuestra causalidad ni establece reglas aprobadas.", "muted compact"),
    element("p", "Una cita histórica no garantiza que el original físico siga igual. Abrir una cita reutiliza la verificación existente; puede no confirmar el mismo contenido.", "alert warning"));
  host.append(section);
  if (params.has("result") && params.has("after") && params.get("result") !== params.get("after")) {
    knowledgeStatus(section, "Los IDs explícitos result y after difieren (" + JSON.stringify(params.get("result")) + " y " + JSON.stringify(params.get("after")) + "). No se consultó el historial ni se reemplazó el par.", "error");
    return;
  }

  const currentResults = results.filter(result => result.current === true);
  const afterWasExplicit = params.has("after") || params.has("result");
  const requestedAfter = params.has("after") ? params.get("after") : params.get("result");
  const afterRevision = afterWasExplicit
    ? currentResults.find(result => result.id === requestedAfter)
    : currentResults[0] ?? null;

  const form = element("form", null, "judgment-form");
  const afterSelect = element("select");
  afterSelect.required = true;
  afterSelect.append(option("", "Selecciona el registro vigente posterior"));
  for (const result of currentResults) {
    afterSelect.append(option(result.id, (result.key ?? result.id) + " · " + result.id +
      (result.limited ? " · parcial" : "")));
  }
  if (afterRevision) afterSelect.value = afterRevision.id;
  const afterLabel = element("label", "Después · expediente vigente");
  afterLabel.append(afterSelect);
  form.append(afterLabel);
  afterSelect.addEventListener("change", () => {
    if (!afterSelect.value) return;
    const next = new URLSearchParams({ vista: "comparar", result: afterSelect.value, after: afterSelect.value });
    for (const name of ["limited", "matchNames", "depth"]) if (params.has(name)) next.set(name, params.get(name));
    location.hash = knowledgeRoute(next);
  });
  section.append(form);

  if (!currentResults.length) {
    knowledgeStatus(section, "No hay un registro vigente disponible para usar como extremo posterior.", "warning");
    return;
  }
  if (afterWasExplicit && !afterRevision) {
    knowledgeStatus(section, "El ID posterior explicitado no corresponde a un registro vigente disponible. No se sustituyó por otro.", "error");
    return;
  }

  const pending = element("p", "Consultando revisiones anteriores del mismo expediente.", "muted compact");
  section.append(pending);
  let historyReport;
  try {
    historyReport = await api("/api/document-knowledge/" + encodeURIComponent(afterRevision.id) + "/history", { signal });
  } catch (error) {
    if (error.name !== "AbortError" && generation === documentKnowledgeGeneration)
      section.append(element("p", "No se pudo consultar el historial: " + error.message, "alert"));
    return;
  }
  if (signal.aborted || generation !== documentKnowledgeGeneration) return;
  pending.remove();
  if (!historyReport.after || historyReport.after.id !== afterRevision.id || historyReport.after.current !== true) {
    knowledgeStatus(section, "La respuesta del historial no confirma que el registro posterior siga vigente. No se inició la comparación.", "error");
    return;
  }

  const revisions = (historyReport.revisions ?? []).filter(revision =>
    revision && revision.id && revision.id !== historyReport.after.id && revision.current !== true);
  const requestedBefore = params.get("before");
  const beforeWasExplicit = params.has("before");
  const beforeRevision = beforeWasExplicit
    ? revisions.find(revision => revision.id === requestedBefore) ?? null
    : knowledgeNewestComparisonRevision(revisions);

  const beforeSelect = element("select");
  beforeSelect.required = true;
  beforeSelect.append(option("", "Selecciona una revisión histórica anterior"));
  for (const revision of revisions) {
    beforeSelect.append(option(revision.id, knowledgeComparisonRevisionLabel(revision) +
      (revision.limited ? " · parcial" : "")));
  }
  if (beforeRevision) beforeSelect.value = beforeRevision.id;
  const beforeLabel = element("label", "Antes · revisión histórica de la misma familia");
  beforeLabel.append(beforeSelect);
  form.append(beforeLabel);
  section.append(element("p", "El registro anterior es una revisión histórica del expediente, no una copia garantizada del original físico.", "muted compact"));

  if (!revisions.length) {
    knowledgeStatus(section, "No hay revisiones históricas anteriores para este registro.", "warning");
    return;
  }
  if (beforeWasExplicit && !beforeRevision) {
    knowledgeStatus(section, "El ID anterior explicitado no aparece entre las revisiones históricas de esta familia. No se sustituyó por otra revisión.", "error");
    return;
  }

  const limited = element("input");
  limited.type = "checkbox";
  limited.checked = params.get("limited") === "true";
  const limitedLabel = element("label", "Incluir contexto parcial explícitamente");
  limitedLabel.prepend(limited);
  const matchNames = element("input");
  matchNames.type = "checkbox";
  matchNames.checked = params.get("matchNames") !== "false";
  const matchNamesLabel = element("label", "Proponer correspondencias por nombres únicos");
  matchNamesLabel.prepend(matchNames);
  const depth = element("select");
  for (let value = 0; value <= 5; value++)
    depth.append(option(String(value), String(value) + (value === 1 ? " nivel" : " niveles")));
  depth.value = /^[0-5]$/.test(params.get("depth") ?? "") ? params.get("depth") : "2";
  const depthLabel = element("label", "Profundidad de revisión potencial");
  depthLabel.append(depth);
  form.append(limitedLabel, matchNamesLabel, depthLabel);

  const compareButton = element("button", "Comparar revisiones", "secondary");
  compareButton.type = "submit";
  compareButton.value = "comparar";
  const impactButton = element("button", "Comparar y revisar dependientes potenciales", "secondary");
  impactButton.type = "submit";
  impactButton.value = "impacto";
  form.append(compareButton, impactButton);
  form.addEventListener("submit", event => {
    event.preventDefault();
    if (!beforeSelect.value || !afterSelect.value) return;
    const next = new URLSearchParams({
      result: afterSelect.value, after: afterSelect.value, before: beforeSelect.value,
      vista: "comparar", limited: String(limited.checked),
      matchNames: String(matchNames.checked), depth: depth.value
    });
    if (event.submitter?.value === "impacto") next.set("analisis", "impacto");
    location.hash = knowledgeRoute(next);
  });

  if (afterRevision.limited || beforeRevision.limited) {
    section.append(element("p", limited.checked ? "Se incluyó contexto parcial por elección explícita; el resultado conserva esa marca." : "Uno o ambos registros tienen contexto parcial. La opción permanece apagada hasta que la marques expresamente.", "warning compact"));
  }
  knowledgeRememberComparisonRoute(afterRevision.id, beforeRevision.id, limited.checked,
    matchNames.checked, Number(depth.value), params.get("analisis"));

  const query = new URLSearchParams({
    before: beforeRevision.id,
    limited: String(limited.checked),
    matchNames: String(matchNames.checked)
  });
  const analysis = params.get("analisis") === "impacto" ? "impacto" : "comparar";
  if (analysis === "impacto") query.set("depth", depth.value);
  const pendingReport = element("p", analysis === "impacto"
    ? "Calculando dependientes potenciales declarados."
    : "Comparando campos, citas y discrepancias declaradas.", "muted compact");
  section.append(pendingReport);
  try {
    const path = "/api/document-knowledge/" + encodeURIComponent(afterRevision.id) +
      (analysis === "impacto" ? "/impact" : "/compare") + "?" + query;
    const report = await api(path, { signal });
    if (signal.aborted || generation !== documentKnowledgeGeneration) return;
    pendingReport.remove();
    const comparison = analysis === "impacto" ? report.comparison : report;
    if (!comparison) {
      section.append(element("p", "La respuesta no contiene una comparación para mostrar.", "alert"));
      return;
    }
    if (comparison.before?.resultId !== beforeRevision.id || comparison.after?.resultId !== historyReport.after.id) {
      section.append(element("p", "Los IDs de la comparación no coinciden con el par seleccionado. No se mostrarán como el mismo par.", "alert"));
      return;
    }
    knowledgeRenderComparisonReport(section, comparison, beforeRevision, historyReport.after);
    if (analysis === "impacto") knowledgeRenderComparisonImpact(section, report);
  } catch (error) {
    if (error.name !== "AbortError" && generation === documentKnowledgeGeneration)
      section.append(element("p", "No se pudo completar la comparación: " + error.message, "alert"));
  }
}

function loadDocumentKnowledge(params = navigationRoute().params) {
  clearDocumentKnowledge();
  const host = byId("knowledge-body");
  if (!host) return;
  const generation = documentKnowledgeGeneration;
  const controller = new AbortController();
  documentKnowledgeController = controller;
  const { signal } = controller;
  host.replaceChildren();
  knowledgeHeader(host, "Conocimiento documental", "Consulta el conocimiento extraído de los expedientes técnicos de este espacio. Los vínculos y propuestas conservan su procedencia.");

  void (async () => {
    try {
      const catalog = await api("/api/document-knowledge", { signal });
      if (signal.aborted || generation !== documentKnowledgeGeneration) return;
      setKnowledgeEnabled(catalog.enabled === true);
      if (!catalog.enabled) {
        knowledgeStatus(host, "La consulta de conocimiento documental no está disponible en este espacio.");
        return;
      }
      const results = catalog.results ?? [];
      if (!results.length) {
        knowledgeStatus(host, "No hay expedientes de conocimiento técnico disponibles para consultar.");
        return;
      }
      const routeView = params.get("vista") ?? "busqueda";
      const supportedViews = new Set(["busqueda", "diccionario", "recorrido", "ruta", "comparar", "ficha", "mapa", "procedencia"]);
      if (!supportedViews.has(routeView)) {
        knowledgeStatus(host, "La vista explicitada no está disponible. No se cambió a otra vista.", "error");
        return;
      }
      const parameterProblem = knowledgeViewParametersProblem(routeView, params);
      if (parameterProblem) {
        knowledgeStatus(host, parameterProblem, "error");
        return;
      }
      if (routeView === "ruta") {
        const repeated = documentKnowledgeRouteRepeatedParameters(params);
        if (repeated.length) {
          knowledgeStatus(host, "El enlace de ruta repite estos parámetros: " + repeated.join(", ") + ". No se consultó ni se seleccionó uno de ellos.", "error");
          return;
        }
      }
      const comparisonIdConflict = routeView === "comparar" && params.has("result") && params.has("after") && params.get("result") !== params.get("after");
      const requested = comparisonIdConflict ? params.get("result") : routeView === "comparar" ? (params.get("after") ?? params.get("result")) : params.get("result");
      const stale = requested !== null && !results.some(result => result.id === requested);
      const comparisonResult = routeView === "comparar" ? results.find(result => result.current === true) : null;
      const currentResult = results.find(result => result.current === true) ?? null;
      const requiresCurrent = routeView === "mapa" || routeView === "procedencia";
      const noCurrentDefault = requiresCurrent && requested === null && !currentResult;
      const routeNeedsExplicitResult = routeView === "ruta" && !params.has("result");
      const defaultResultId = requiresCurrent ? currentResult?.id ?? "" : comparisonResult?.id ?? results[0].id;
      const resultId = stale || routeNeedsExplicitResult ? "" : requested ?? defaultResultId;
      const selected = results.find(result => result.id === resultId);
      const picker = element("label", "Expediente técnico");
      const select = element("select");
      if (stale || routeNeedsExplicitResult || noCurrentDefault) {
        const placeholder = option("", "Selecciona un expediente vigente");
        placeholder.disabled = true;
        select.append(placeholder);
      }
      for (const result of results) {
        const label = `${result.key ?? result.id} · ${result.current ? "vigente" : "histórico"}${result.limited ? " · parcial" : ""}`;
        select.append(option(result.id, label));
      }
      select.value = resultId;
      picker.append(select);
      select.addEventListener("change", () => {
        const next = new URLSearchParams({ result: select.value });
        if (routeView === "ruta") {
          next.set("vista", "ruta");
          for (const name of ["from", "to", "direction", "depth"])
            if (params.has(name)) next.set(name, params.get(name));
        }
        location.hash = knowledgeRoute(next);
      });
      host.append(picker);
      if (comparisonIdConflict) {
        knowledgeStatus(host, "Los IDs del hash no coinciden: result=" + JSON.stringify(params.get("result")) + " y after=" + JSON.stringify(params.get("after")) + ". Corrige el par. No se consultó el historial y no se cambió la ruta ni la selección.", "error");
        return;
      }
      if (stale || routeNeedsExplicitResult) {
        if (routeView === "ruta") {
          knowledgeStatus(host, stale
            ? "El expediente explicitado no está disponible. Selecciona otro; no se sustituyó el ID del enlace."
            : "Selecciona un expediente vigente para calcular una ruta entre conceptos.", "warning");
          await loadDocumentKnowledgeRoute(host, resultId, params, selected, signal, generation);
          return;
        }
        knowledgeStatus(host, "El expediente del enlace dejó de estar vigente. Selecciona otro para consultar su conocimiento.", "warning");
        return;
      }
      if (requiresCurrent && selected?.current !== true) {
        knowledgeStatus(host, noCurrentDefault
          ? "No hay un expediente vigente disponible para esta vista. No se seleccionó un expediente histórico."
          : "La vista requiere un expediente vigente. El expediente explicitado se conserva y no se sustituyó.", "error");
        return;
      }
      if (selected) host.append(element("p", (selected.concepts ?? 0) + " conceptos disponibles" +
        (selected.limited ? " · expediente parcial" : ""), "muted compact"));

      const view = routeView;
      knowledgeViewLinks(host, resultId, params, selected);
      if (view === "mapa") {
        await loadDocumentKnowledgeMap(host, resultId, params, selected, signal, generation);
      } else if (view === "procedencia") {
        await loadDocumentKnowledgeProvenance(host, resultId, params, selected, signal, generation);
      } else if (view === "ficha") {
        await knowledgeLoadSelection(host, params, signal, generation);
      } else if (view === "comparar") {
        await knowledgeLoadComparison(host, params, results, signal, generation);
      } else if (view === "diccionario") {
        await knowledgeLoadDictionary(host, resultId, params, signal, generation);
      } else if (view === "recorrido") {
        await knowledgeLoadTrace(host, resultId, params, signal, generation, selected?.current === true);
      } else if (view === "ruta") {
        await loadDocumentKnowledgeRoute(host, resultId, params, selected, signal, generation);
      } else {
      const form = element("form", null, "judgment-form");
      const query = element("input");
      query.type = "search";
      query.name = "q";
      query.maxLength = 2048;
      query.required = true;
      query.value = params.get("q") ?? "";
      query.placeholder = "Busca un término, nombre o concepto";
      const queryLabel = element("label", "Términos de búsqueda");
      queryLabel.append(query);
      const allowLimitedLabel = element("label", "Incluir expedientes parciales");
      const allowLimited = element("input");
      allowLimited.type = "checkbox";
      allowLimited.checked = params.get("limited") === "true";
      allowLimitedLabel.prepend(allowLimited);
      const submit = element("button", "Buscar conceptos", "secondary");
      submit.type = "submit";
      form.append(queryLabel, allowLimitedLabel, submit);
      form.addEventListener("submit", event => {
        event.preventDefault();
        const next = new URLSearchParams();
        next.set("result", select.value);
        next.set("q", query.value.trim());
        if (allowLimited.checked) next.set("limited", "true");
        location.hash = knowledgeRoute(next);
      });
      host.append(form);

      const searchText = (params.get("q") ?? "").trim();
      if (searchText) {
        const searchArea = element("section", null, "panel");
        searchArea.append(element("h2", "Resultados"), element("p", "Buscando coincidencias…", "muted compact"));
        host.append(searchArea);
        const searchParams = new URLSearchParams({ result: resultId, q: searchText, limited: allowLimited.checked ? "true" : "false" });
        try {
          const report = await api("/api/document-knowledge/search?" + searchParams, { signal });
          if (signal.aborted || generation !== documentKnowledgeGeneration) return;
          searchArea.replaceChildren(element("h2", "Resultados"));
          searchArea.append(element("p", `${report.totalMatches ?? report.hits?.length ?? 0} coincidencia(s) · términos: ${(report.terms ?? []).join(", ") || "ninguno"}`, "muted compact"));
          if (report.scopeStatement) searchArea.append(element("p", report.scopeStatement, "muted compact"));
          const models = report.models ?? [];
          if (models.some(model => model.limitedContext)) searchArea.append(badge("Hay resultados con contexto parcial", "warning"));
          const hits = report.hits ?? [];
          for (const hit of hits) {
            const article = element("article", null, "panel");
            const concept = hit.concept ?? {};
            article.append(element("h3", `#${hit.rank} ${knowledgeConceptTitle(concept)}`),
              element("p", "Términos coincidentes: " + (hit.matchedTerms ?? []).join(", "), "compact"));
            if (concept.attestation) article.append(badge("Propuesta declarada localmente", "warning"));
            const matches = hit.matches ?? [];
            if (matches.length) article.append(codeTable(["Campo", "Términos"], matches.map(match => [match.field, (match.terms ?? []).join(", ")]), ""));
            article.append(knowledgeDictionaryLink(hit.resultId ?? resultId, concept.key ?? "", new URLSearchParams({ q: searchText,
              limited: allowLimited.checked ? "true" : "" })));
            if (selected?.current === true && (hit.resultId ?? resultId) === resultId && concept.key)
              article.append(documentKnowledgeRouteActionLink("Usar como origen de una ruta", resultId, concept.key, params, "from"));
            searchArea.append(article);
          }
          if (!hits.length) searchArea.append(element("p", "No hay coincidencias en el expediente seleccionado.", "compact"));
        } catch (error) {
          if (error.name !== "AbortError" && generation === documentKnowledgeGeneration)
            searchArea.replaceChildren(element("h2", "Resultados"), element("p", "No se pudo completar la búsqueda: " + error.message, "alert"));
        }
      }
      const selectedParams = new URLSearchParams({ result: resultId, key: params.get("key") ?? "", limited: allowLimited.checked ? "true" : "false" });
      for (const name of ["from", "to", "direction", "depth"])
        if (params.has(name)) selectedParams.set(name, params.get(name));
      await knowledgeLoadSelection(host, selectedParams, signal, generation);
      }
    } catch (error) {
      if (error.name !== "AbortError" && generation === documentKnowledgeGeneration)
        knowledgeStatus(host, "No se pudo cargar el conocimiento documental: " + error.message, "error");
    }
  })();
}
