"use strict";

let documentContextController;
let documentContextGeneration = 0;

const documentContextFields = ["Concept", "Alias", "Definition", "Condition", "Effect", "Exception", "Scope", "Validity"];
const documentContextFieldLabels = {
  Concept: "Concepto", Alias: "Alias", Definition: "Definicion", Condition: "Condicion",
  Effect: "Efecto", Exception: "Excepcion", Scope: "Alcance", Validity: "Vigencia"
};
const documentContextRouteKeys = new Set(["result", "q", "match", "field", "limited", "direction", "depth", "hits", "concepts", "quoteUses", "bytes"]);

function clearDocumentContext() {
  documentContextGeneration++;
  documentContextController?.abort();
  documentContextController = null;
  state.evidenceRequest?.abort();
  const surface = byId("context-surface");
  if (surface) surface.hidden = true;
  const host = byId("context-body");
  if (host) host.replaceChildren();
  const status = byId("context-status");
  if (status) status.textContent = "";
  const evidence = byId("context-evidence-body");
  if (evidence) evidence.textContent = "Abre una cita para comprobar el original.";
}

function documentContextCurrent(signal, generation) {
  return !signal.aborted && generation === documentContextGeneration;
}

function documentContextValue(value) {
  return value === null || value === undefined || value === "" ? "Desconocido" : String(value);
}

function documentContextExactInteger(params, name, fallback, min, max) {
  if (!params.has(name)) return { value: fallback };
  const values = params.getAll(name);
  if (values.length !== 1 || !/^(0|[1-9]\d*)$/.test(values[0])) return { error: "El parametro " + name + " debe aparecer una vez con un entero valido." };
  const value = Number(values[0]);
  if (!Number.isSafeInteger(value) || value < min || value > max) return { error: "El presupuesto " + name + " queda fuera de " + min + " a " + max + "." };
  return { value };
}

function documentContextRoute(params) {
  const unknown = [...params.keys()].filter(name => !documentContextRouteKeys.has(name));
  if (unknown.length) return { error: "El enlace incluye parametros desconocidos: " + [...new Set(unknown)].join(", ") + ". No se consulto el contexto." };
  const singleton = ["q", "match", "limited", "direction", "depth", "hits", "concepts", "quoteUses", "bytes"];
  for (const name of singleton) if (params.getAll(name).length > 1)
    return { error: "El parametro " + name + " aparece mas de una vez. No se consulto el contexto." };
  const resultIds = params.getAll("result");
  if (params.has("result") && (resultIds.length < 1 || resultIds.length > 8 || resultIds.some(id => !id) || new Set(resultIds).size !== resultIds.length))
    return { error: "La seleccion explicita debe contener de 1 a 8 expedientes distintos. No se sustituyo ningun ID." };
  if (resultIds.some(id => !/^[0-9a-f]{64}$/.test(id)))
    return { error: "Cada ID de expediente debe ser el valor hexadecimal exacto de 64 caracteres. No se busco una variante." };
  const fields = params.getAll("field");
  if (fields.some(field => !documentContextFields.includes(field)) || new Set(fields).size !== fields.length)
    return { error: "Los campos del enlace no son validos o estan duplicados. No se consulto el contexto." };
  const query = params.get("q");
  if (params.has("q") && (!query || !query.trim() || query.length > 2048)) return { error: "La consulta explicita esta vacia o supera 2048 caracteres." };
  const match = params.get("match") ?? "all";
  if (!["all", "any"].includes(match)) return { error: "El enlace contiene un criterio de coincidencia invalido." };
  const limitedText = params.get("limited") ?? "false";
  if (!["true", "false"].includes(limitedText)) return { error: "La opcion de expedientes parciales debe ser true o false." };
  const direction = params.get("direction") ?? "dependencies";
  if (!["dependencies", "dependents"].includes(direction)) return { error: "La direccion del recorrido no es valida." };
  const depth = documentContextExactInteger(params, "depth", 1, 0, 3);
  const hits = documentContextExactInteger(params, "hits", 10, 1, 10);
  const concepts = documentContextExactInteger(params, "concepts", 12, 1, 24);
  const quoteUses = documentContextExactInteger(params, "quoteUses", 64, 0, 128);
  const bytes = documentContextExactInteger(params, "bytes", 65536, 1, 65536);
  const budgetError = [depth, hits, concepts, quoteUses, bytes].find(item => item.error);
  if (budgetError) return { error: budgetError.error };
  return { resultIds, fields: params.has("field") ? fields : documentContextFields, query: query?.trim() ?? "", match, limited: limitedText === "true", direction,
    depth: depth.value, hits: hits.value, concepts: concepts.value, quoteUses: quoteUses.value, bytes: bytes.value };
}

function documentContextAppendField(form, labelText, control) {
  const label = element("label", labelText);
  label.append(control);
  form.append(label);
  return control;
}

function documentContextCitationButton(quote) {
  const csvLocator = window.documentCsvEvidence?.locatorOf(quote);
  const docxLocator = window.documentDocxEvidence?.locatorOf(quote);
  const legacyLocation = quote?.location?.pdfPage ?? quote?.location?.page
    ? "pagina " + (quote.location.pdfPage ?? quote.location.page)
    : quote?.location?.byteOffset !== undefined
      ? "byte " + quote.location.byteOffset + " / " + documentContextValue(quote.location.byteLength) + " bytes"
      : "ubicacion fisica";
  const isCsv = csvLocator !== null || window.documentCsvEvidence?.isCsvPath(quote) === true;
  const location = isCsv ? window.documentCsvEvidence.locationText(quote)
    : docxLocator ? window.documentDocxEvidence.format(docxLocator) : legacyLocation;
  const button = element("button", (quote?.unitPath ?? "Cita") + " · " + location, "secondary");
  button.type = "button";
  if (!quote?.corpusResultId || !quote?.evidenceId) {
    button.disabled = true;
    button.title = "No hay un localizador fisico para abrir.";
  } else {
    button.addEventListener("click", () => openEvidence({ resultId: quote.corpusResultId, id: quote.evidenceId }, quote.text, "context-evidence"));
  }
  return button;
}

function documentContextRouteLink(label, hash) {
  const link = element("a", label, "button");
  link.href = hash;
  return link;
}

function documentContextRenderRequestTable(requests) {
  const section = element("section", null, "panel");
  section.append(element("h4", "Solicitudes de expansion", "compact"));
  const rows = (requests ?? []).map(request => [
    documentContextValue(request.anchorRank), documentContextValue(request.parentConceptId),
    documentContextValue(request.edgeId), documentContextValue(request.depth)
  ]);
  if (rows.length) {
    const table = element("div", null, "scroll-table");
    const node = element("table");
    const head = element("thead");
    const header = element("tr");
    for (const text of ["Ancla", "Concepto padre", "Relacion declarada", "Profundidad"]) header.append(element("th", text));
    head.append(header);
    const body = element("tbody");
    for (const row of rows) {
      const tr = element("tr");
      for (const value of row) tr.append(element("td", value));
      body.append(tr);
    }
    node.append(head, body);
    table.append(node);
    section.append(table);
  } else section.append(element("p", "Sin solicitudes registradas.", "compact"));
  return section;
}

function documentContextRenderItem(item, index, context) {
  const concept = item?.body?.concept ?? {};
  const card = element("article", null, "panel answer-card");
  card.append(element("h3", `${index + 1}. ${concept.concept || concept.key || "Concepto sin nombre"}`),
    badge(item.anchor ? "Ancla de recuperacion" : "Vecino declarado", item.anchor ? "good" : "warning"),
    element("p", "Expediente de salida: " + documentContextValue(item.resultId) + " · Clave: " + documentContextValue(concept.key), "compact"),
    element("p", "Version del contrato: " + documentContextValue(context.version) + " · ID del elemento incluido: " + documentContextValue(item.citationId) + " · Bytes del cuerpo: " + documentContextValue(item.utf8Bytes), "compact"));
  if (concept.attestation) card.append(badge("Atribucion: " + concept.attestation, "warning"));
  if (concept.aliases?.length) card.append(element("p", "Nombres relacionados: " + concept.aliases.join(", "), "compact"));
  if (concept.dependsOnConceptIds?.length) card.append(element("p", "Dependencias declaradas: " + concept.dependsOnConceptIds.join(", "), "compact"));

  const fields = concept.fields ?? [];
  if (fields.length) {
    const fieldList = element("div", null, "review-results");
    for (const field of fields) {
      const panel = element("section", null, "panel");
      panel.append(element("h4", documentContextFieldLabels[field.kind] ?? field.kind ?? "Campo"),
        element("p", documentContextValue(field.proposal), "excerpt"),
        badge(field.state === "Unknown" ? "Desconocido" : documentContextValue(field.state), field.state === "Unknown" ? "warning" : ""));
      const quotes = field.quotes ?? [];
      if (quotes.length) for (const quote of quotes) {
        const row = element("p", null, "compact");
        row.append(element("q", quote.text ?? "Cita sin texto"), document.createTextNode(" "), documentContextCitationButton(quote));
        panel.append(row);
      } else panel.append(element("p", "Sin cita asociada al campo.", "muted compact"));
      fieldList.append(panel);
    }
    card.append(fieldList);
  } else card.append(element("p", "El concepto no tiene campos declarados.", "compact"));

  const citations = item.body?.citations ?? [];
  const citationPanel = element("details", null, "panel");
  citationPanel.append(element("summary", "Citas documentales registradas (" + citations.length + ")"));
  if (citations.length) {
    for (const citation of citations) {
      const quote = citation.quote ?? {};
      const row = element("article", null, "panel");
      row.append(element("h4", [citation.fieldKind, citation.key].filter(Boolean).join(" · ") || "Cita"),
        element("blockquote", quote.text ?? "Cita sin texto"),
        element("p", quote.unitPath ?? citation.evidence?.unitPath ?? "Ubicacion no disponible", "compact"),
        documentContextCitationButton(quote));
      citationPanel.append(row);
    }
  } else citationPanel.append(element("p", "No hay citas registradas para este elemento.", "compact"));
  card.append(citationPanel, documentContextRenderRequestTable(item.requests));

  const links = element("nav", null, "code-actions compact");
  links.setAttribute("aria-label", "Acciones del concepto");
  if (item.resultId && concept.key) {
    const cardQuery = new URLSearchParams({ result: item.resultId, vista: "ficha", key: concept.key });
    links.append(documentContextRouteLink("Abrir ficha del concepto", "#conocimiento?" + cardQuery));
  }
  if (item.resultId) {
    const measureQuery = new URLSearchParams({ proposal: item.resultId });
    links.append(documentContextRouteLink("Buscar mediciones por salida exacta", "#evaluaciones-documentales?" + measureQuery));
  }
  card.append(links, element("p", "La medicion D43, si existe una coincidencia exacta, corresponde a la salida congelada y al contexto D40 registrados; no mide esta consulta D45 actual.", "muted compact"));
  return card;
}

function documentContextRender(report, host, formHost) {
  host.replaceChildren(formHost);
  const modelList = report.models ?? [];
  const modelSection = element("section", null, "panel");
  modelSection.append(element("h2", "Modelos de expediente consultados"),
    element("p", "Consulta lexico-declarativa; no implica vigencia fisica continua ni validacion semantica.", "muted compact"));
  for (const model of modelList) {
    const row = element("article", null, "panel");
    row.append(element("h3", "Expediente " + documentContextValue(model.resultId)),
      badge(model.current === true ? "Vigente" : model.current === false ? "Historico" : "Vigencia desconocida", model.current === true ? "good" : "warning"),
      badge(model.limitedContext ? "Contexto de origen parcial" : "Contexto de origen completo"),
      element("p", "Contexto de origen: " + documentContextValue(model.contextResultId), "compact"),
      element("p", "SHA-256 del modelo: " + documentContextValue(model.modelSha256), "compact"),
      element("p", `${model.unknownFields ?? "?"} campo(s) desconocido(s) · ${model.uncitedFields ?? "?"} sin cita`, "compact"));
    if (model.corpora?.length) {
      const lines = model.corpora.map(corpus => `${corpus.resultId}: ${corpus.sourceId} · snapshot ${corpus.snapshotId} · perfil ${corpus.profileId} · generación ${corpus.generation} · ${corpus.complete ? "completo" : "parcial/desconocido"}`);
      row.append(element("p", "Corpus: " + lines.join("; "), "compact"));
    }
    if (model.scopeStatement) row.append(element("p", model.scopeStatement, "muted compact"));
    modelSection.append(row);
  }
  if (!modelList.length) modelSection.append(element("p", "La respuesta no identifica modelos de expediente.", "compact"));
  host.append(modelSection);

  const summary = element("section", null, "panel");
  summary.append(element("h2", "Resumen de recuperacion"),
    badge(report.limited ? "Resultado parcial" : "Resultado sin parcialidad declarada", report.limited ? "warning" : "good"),
    element("p", "Version " + documentContextValue(report.version) + " · Coincidencias totales: " + documentContextValue(report.totalMatches) + " · Anclas mostradas: " + (report.anchors?.length ?? 0), "compact"),
    element("p", "Terminos: " + ((report.terms ?? []).join(", ") || "ninguno"), "compact"),
    element("p", "Citas usadas: " + documentContextValue(report.quoteUses) + " · Bytes UTF-8 de cuerpos incluidos: " + documentContextValue(report.utf8Bytes), "compact"),
    element("p", "Campos desconocidos: " + documentContextValue(report.unknownFields) + " · Campos sin cita: " + documentContextValue(report.uncitedFields), "compact"),
    element("p", report.scopeStatement ?? "Alcance no declarado.", "muted compact"),
    element("p", "El presupuesto de bytes solo contabiliza cuerpos de elementos incluidos; anclas, fronteras y metadatos quedan fuera. Una propuesta o dependencia declarada no equivale a una regla aprobada ni a causalidad.", "muted compact"),
    element("p", "Las mediciones D43, si se encuentran por igualdad exacta ResultId = Run.ProposalResultId, se refieren a la salida congelada y contexto D40; no miden esta consulta D45 actual.", "muted compact"));
  host.append(summary);

  const anchors = report.anchors ?? [];
  const anchorSection = element("section", null, "panel");
  anchorSection.append(element("h2", "Anclas y ranking lexicos"));
  if (anchors.length) {
    const table = element("div", null, "scroll-table");
    const grid = element("table");
    const head = element("thead");
    const header = element("tr");
    for (const title of ["Rango", "Expediente / salida", "Concepto", "Terminos coincidentes", "Campos coincidentes", "Mediciones por ID exacto"]) header.append(element("th", title));
    head.append(header);
    const body = element("tbody");
    for (const anchor of anchors) {
      const tr = element("tr");
      const item = (report.items ?? []).find(candidate => candidate.resultId === anchor.resultId && candidate.body?.concept?.id === anchor.conceptId);
      const sourceCell = element("td", documentContextValue(anchor.resultId));
      const measureCell = element("td");
      if (anchor.resultId) {
        const measureQuery = new URLSearchParams({ proposal: anchor.resultId });
        measureCell.append(documentContextRouteLink("Buscar D43 para esta salida exacta", "#evaluaciones-documentales?" + measureQuery));
      } else measureCell.textContent = "Sin ID de salida";
      tr.append(element("td", documentContextValue(anchor.rank)), sourceCell,
        element("td", item?.body?.concept?.key ?? documentContextValue(anchor.conceptId)),
        element("td", (anchor.matchedTerms ?? []).join(", ") || "Sin terminos listados"),
        element("td", (anchor.matches ?? []).map(match => (documentContextFieldLabels[match.field] ?? match.field) + ": " + (match.terms ?? []).join(", ")).join("; ") || "Sin campos listados"),
        measureCell);
      body.append(tr);
    }
    grid.append(head, body);
    table.append(grid);
    anchorSection.append(table);
  } else anchorSection.append(element("p", "No se recuperaron anclas para la consulta.", "compact"));
  host.append(anchorSection);

  const items = report.items ?? [];
  const itemSection = element("section", null, "review-results");
  itemSection.append(element("h2", "Elementos incluidos"));
  if (items.length) for (const [index, item] of items.entries()) itemSection.append(documentContextRenderItem(item, index, report));
  else itemSection.append(element("p", "No hay conceptos incluidos dentro de los limites seleccionados.", "panel"));
  host.append(itemSection);

  const frontier = report.expansionFrontier ?? [];
  const exclusions = report.exclusions ?? [];
  const boundaries = element("details", null, "panel");
  boundaries.append(element("summary", `Fronteras y exclusiones (${frontier.length} fronteras, ${exclusions.length} exclusiones)`),
    element("p", "Los elementos omitidos permanecen visibles aqui; no se vuelven a recuperar de forma implicita.", "muted compact"));
  if (frontier.length) {
    boundaries.append(element("h3", "Frontera de expansion"));
    for (const item of frontier) boundaries.append(element("p", `Ancla ${item.anchorRank} · expediente ${item.resultId} · desde ${item.fromConceptId} · siguiente ${item.nextConceptId} · relacion ${item.edgeId}`, "compact"));
  }
  if (exclusions.length) {
    boundaries.append(element("h3", "Exclusiones por presupuesto o dependencia"));
    for (const item of exclusions) {
      const row = element("article", null, "panel");
      row.append(element("p", `Expediente ${item.resultId} · concepto ${item.conceptId} · motivo ${item.reason}`, "compact"));
      row.append(documentContextRenderRequestTable(item.requests));
      boundaries.append(row);
    }
  }
  if (!frontier.length && !exclusions.length) boundaries.append(element("p", "No se registraron fronteras ni exclusiones.", "compact"));
  host.append(boundaries);
}

function documentContextMatchesRequest(report, selectedIds, route) {
  const spec = report?.spec;
  const search = spec?.search;
  if (!Array.isArray(search?.resultIds) || !Array.isArray(search?.fields)) return false;
  const sameSet = (left, right) => left.length === right.length && new Set(left).size === left.length
    && new Set(right).size === right.length && right.every(value => left.includes(value));
  if (!sameSet(search.resultIds, selectedIds) || search.query !== route.query || search.match !== route.match
      || search.allowLimitedContext !== route.limited || !sameSet(search.fields, route.fields)
      || search.maxHits !== route.hits
      || spec.direction !== route.direction || spec.neighborDepth !== route.depth
      || spec.maxConcepts !== route.concepts || spec.maxQuoteUses !== route.quoteUses || spec.maxUtf8Bytes !== route.bytes)
    return false;
  const selected = new Set(selectedIds);
  const models = report.models ?? [];
  if (!sameSet(models.map(model => model.resultId), selectedIds) || models.some(model => model.current !== true)) return false;
  if ((report.anchors ?? []).some(anchor => !selected.has(anchor.resultId))) return false;
  if ((report.items ?? []).some(item => !selected.has(item.resultId))) return false;
  return true;
}

function documentContextBuildForm(host, catalog, route, params) {
  const form = element("form", null, "judgment-form panel");
  form.append(element("h2", "Configurar recuperacion de solo lectura"),
    element("p", "Elige de 1 a 8 expedientes vigentes exactos. No se eligen expedientes historicos desde esta consulta.", "muted compact"));
  const current = (catalog.results ?? []).filter(result => result.current === true);
  const explicitIds = params.getAll("result");
  const selectedIds = params.has("result") ? explicitIds : (current[0]?.id ? [current[0].id] : []);
  const select = element("select");
  select.multiple = true;
  select.size = Math.min(8, Math.max(3, current.length));
  select.setAttribute("aria-label", "Expedientes vigentes para recuperacion");
  for (const result of current) {
    const item = option(result.id, `${result.key ?? result.id} · ${result.id}${result.limited ? " · parcial" : ""}`);
    item.selected = selectedIds.includes(result.id);
    select.append(item);
  }
  for (const id of selectedIds) if (!current.some(result => result.id === id)) {
    const invalid = option(id, "No vigente o no disponible: " + id);
    invalid.selected = true;
    invalid.disabled = true;
    select.append(invalid);
  }
  documentContextAppendField(form, "Expedientes vigentes (usa Ctrl o Command para elegir varios)", select);
  if (selectedIds.length > 8 || new Set(selectedIds).size !== selectedIds.length || selectedIds.some(id => !current.some(item => item.id === id))) {
    form.append(element("p", "Uno o mas IDs explicitados no corresponden a expedientes vigentes disponibles. No se sustituyeron por otros.", "alert"));
  }

  const query = element("textarea");
  query.rows = 2;
  query.maxLength = 2048;
  query.required = true;
  query.value = route.query;
  query.placeholder = "Terminos de negocio, nombre o concepto";
  documentContextAppendField(form, "Consulta lexica", query);

  const match = element("select");
  match.append(option("all", "Coinciden todos los terminos"), option("any", "Coincide al menos un termino"));
  match.value = route.match;
  documentContextAppendField(form, "Criterio", match);

  const fieldset = element("fieldset");
  fieldset.append(element("legend", "Campos de busqueda"));
  const fieldChecks = [];
  const chosenFields = params.has("field") ? route.fields : documentContextFields;
  for (const field of documentContextFields) {
    const checkbox = element("input");
    checkbox.type = "checkbox";
    checkbox.value = field;
    checkbox.checked = chosenFields.includes(field);
    checkbox.style.width = "auto";
    const label = element("label", documentContextFieldLabels[field]);
    label.className = "check-label";
    label.append(checkbox);
    fieldset.append(label);
    fieldChecks.push(checkbox);
  }
  form.append(fieldset);

  const limited = element("input");
  limited.type = "checkbox";
  limited.checked = route.limited;
  limited.style.width = "auto";
  const limitedLabel = element("label", "Incluir expedientes de origen parciales (opt-in)");
  limitedLabel.className = "check-label";
  limitedLabel.append(limited);
  form.append(limitedLabel);

  const direction = element("select");
  direction.append(option("dependencies", "Seguir dependencias declaradas"), option("dependents", "Seguir dependientes declarados"));
  direction.value = route.direction;
  documentContextAppendField(form, "Direccion", direction);
  const depth = element("select");
  for (let value = 0; value <= 3; value++) depth.append(option(String(value), value + (value === 1 ? " nivel" : " niveles")));
  depth.value = String(route.depth);
  documentContextAppendField(form, "Profundidad de vecinos", depth);

  const budgetGrid = element("div", null, "controls");
  const numberControl = (label, value, min, max) => {
    const input = element("input");
    input.type = "number";
    input.min = String(min);
    input.max = String(max);
    input.step = "1";
    input.required = true;
    input.value = String(value);
    const wrapper = element("div");
    const labelNode = element("label", label);
    labelNode.append(input);
    wrapper.append(labelNode);
    budgetGrid.append(wrapper);
    return input;
  };
  const hits = numberControl("Maximo de anclas (1-10)", route.hits, 1, 10);
  const concepts = numberControl("Maximo de conceptos (1-24)", route.concepts, 1, 24);
  const quoteUses = numberControl("Usos de citas (0-128)", route.quoteUses, 0, 128);
  const bytes = numberControl("Bytes UTF-8 (1-65536)", route.bytes, 1, 65536);
  form.append(budgetGrid);
  const submit = element("button", "Recuperar contexto", "secondary");
  submit.type = "submit";
  form.append(submit);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const ids = [...select.selectedOptions].filter(item => !item.disabled).map(item => item.value);
    if (ids.length < 1 || ids.length > 8 || new Set(ids).size !== ids.length || ids.some(id => !current.some(item => item.id === id))) {
      byId("context-status").textContent = "Selecciona de 1 a 8 IDs vigentes exactos. La seleccion invalida no fue reemplazada.";
      return;
    }
    const terms = query.value.trim();
    if (!terms) {
      byId("context-status").textContent = "Escribe terminos para buscar.";
      query.focus();
      return;
    }
    const pickedFields = fieldChecks.filter(control => control.checked).map(control => control.value);
    if (!pickedFields.length) {
      byId("context-status").textContent = "Selecciona al menos un campo.";
      return;
    }
    const budgets = [hits, concepts, quoteUses, bytes];
    if (budgets.some(input => !input.checkValidity() || !Number.isSafeInteger(Number(input.value)))) {
      byId("context-status").textContent = "Revisa los presupuestos numericos antes de consultar.";
      return;
    }
    const next = new URLSearchParams();
    for (const id of ids) next.append("result", id);
    next.set("q", terms);
    next.set("match", match.value);
    for (const field of pickedFields) next.append("field", field);
    next.set("limited", String(limited.checked));
    next.set("direction", direction.value);
    next.set("depth", depth.value);
    next.set("hits", hits.value);
    next.set("concepts", concepts.value);
    next.set("quoteUses", quoteUses.value);
    next.set("bytes", bytes.value);
    location.hash = "contexto-documental?" + next;
  });
  host.append(form);
  return current;
}

async function documentContextLoadCatalog(signal, generation) {
  const catalog = await api("/api/document-knowledge", { signal });
  if (!documentContextCurrent(signal, generation)) return null;
  setKnowledgeEnabled(catalog.enabled === true);
  return catalog.enabled === true ? catalog : null;
}

function loadDocumentContext(params = navigationRoute().params) {
  clearDocumentContext();
  const generation = documentContextGeneration;
  const controller = new AbortController();
  documentContextController = controller;
  const { signal } = controller;
  const surface = byId("context-surface");
  const host = byId("context-body");
  const status = byId("context-status");
  if (!surface || !host || !status) return;
  host.replaceChildren();
  status.textContent = "Comprobando disponibilidad de conocimiento documental.";

  void (async () => {
    try {
      const catalog = await documentContextLoadCatalog(signal, generation);
      if (!documentContextCurrent(signal, generation)) return;
      if (!catalog) {
        status.textContent = "Esta superficie requiere conocimiento documental habilitado.";
        return;
      }
      surface.hidden = false;
      const route = documentContextRoute(params);
      const current = (catalog.results ?? []).filter(result => result.current === true);
      host.replaceChildren();
      if (route.error) {
        status.textContent = route.error;
        return;
      }
      if (!current.length) {
        status.textContent = "No hay expedientes tecnicos vigentes disponibles para recuperacion.";
        return;
      }
      const currentSelection = params.has("result") ? route.resultIds : [current[0].id];
      const invalid = currentSelection.filter(id => !current.some(result => result.id === id));
      const formHost = element("div");
      documentContextBuildForm(formHost, catalog, route, params);
      host.append(formHost);
      if (invalid.length || currentSelection.length > 8 || new Set(currentSelection).size !== currentSelection.length) {
        status.textContent = "Uno o mas IDs explicitados no coinciden exactamente con expedientes vigentes. No se hizo una sustitucion ni una consulta.";
        return;
      }
      if (!route.query) {
        status.textContent = "Selecciona expedientes, terminos y presupuestos; la consulta solo se ejecuta al enviar el formulario.";
        return;
      }
      const query = new URLSearchParams();
      for (const id of currentSelection) query.append("result", id);
      query.set("q", route.query);
      query.set("match", route.match);
      for (const field of route.fields) query.append("field", field);
      query.set("limited", String(route.limited));
      query.set("direction", route.direction);
      query.set("depth", String(route.depth));
      query.set("hits", String(route.hits));
      query.set("concepts", String(route.concepts));
      query.set("quoteUses", String(route.quoteUses));
      query.set("bytes", String(route.bytes));
      status.textContent = "Recuperando contexto documental de solo lectura.";
      const report = await api("/api/document-knowledge/context?" + query, { signal });
      if (!documentContextCurrent(signal, generation)) return;
      if (!report || !Array.isArray(report.items) || !Array.isArray(report.models) || !documentContextMatchesRequest(report, currentSelection, route)) {
        status.textContent = "La respuesta no conserva exactamente la seleccion, consulta, campos y presupuestos de la ruta. Se descarto, sin sustituir IDs ni interpretar otro formato.";
        return;
      }
      documentContextRender(report, host, formHost);
      status.textContent = report.limited
        ? "Contexto recuperado con fronteras o exclusiones visibles. Revisa el estado parcial y los limites antes de usarlo."
        : "Contexto recuperado. No se ejecuta ni se guarda ninguna propuesta.";
    } catch (error) {
      if (!documentContextCurrent(signal, generation) || error.name === "AbortError") return;
      status.textContent = error.message;
    }
  })();
}
