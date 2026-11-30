"use strict";

const documentKnowledgeProvenanceFields = Object.freeze([
  "Definition",
  "Condition",
  "Effect",
  "Exception",
  "Scope",
  "Validity"
]);

const documentKnowledgeProvenanceParameters = new Set([
  "result",
  "vista",
  "key",
  "field",
  "evidenceId",
  "offset",
  "limit"
]);

function documentKnowledgeProvenanceIsCurrent(signal, generation) {
  return !signal?.aborted && generation === documentKnowledgeGeneration;
}

function documentKnowledgeProvenanceParseInteger(params, name, defaultValue, minimum, maximum) {
  if (!params.has(name)) return { value: defaultValue };
  const raw = params.get(name);
  if (raw === null || !/^\d+$/.test(raw)) return { error: `El parámetro ${name} no es un entero decimal válido.` };
  const value = Number(raw);
  if (!Number.isSafeInteger(value) || value < minimum || value > maximum)
    return { error: `El parámetro ${name} debe estar entre ${minimum} y ${maximum}.` };
  return { value };
}

function documentKnowledgeProvenanceParseRequest(resultId, params, selected) {
  if (!params || typeof params.getAll !== "function" || typeof params.keys !== "function")
    return { error: "La ruta de procedencia no contiene parámetros legibles. No se consultó otro expediente." };

  for (const name of params.keys()) {
    if (!documentKnowledgeProvenanceParameters.has(name))
      return { error: `El parámetro ${name} no pertenece a esta vista. Corrige el enlace; no se consultó ni sustituyó la selección.` };
  }
  for (const name of documentKnowledgeProvenanceParameters) {
    if (params.getAll(name).length > 1)
      return { error: `El enlace repite ${name}. No se eligió uno de sus valores ni se consultó la API.` };
  }

  if (typeof resultId !== "string" || resultId.length === 0
      || params.getAll("result").length !== 1 || params.get("result") !== resultId)
    return { error: "El ID del expediente no coincide exactamente con el enlace. Corrígelo; no se sustituyó por otro expediente." };
  if (params.get("vista") !== "procedencia")
    return { error: "La vista solicitada no es procedencia de citas. No se ejecutó la consulta." };
  if (!selected || selected.id !== resultId || selected.current !== true)
    return { error: "El expediente exacto del enlace no está vigente en el catálogo. No se sustituyó por otro." };

  const key = params.has("key") ? params.get("key") : null;
  if (key !== null && !/^[\p{L}\p{N}_-]{1,80}$/u.test(key))
    return { error: "La clave debe coincidir exactamente con 1–80 letras o dígitos Unicode, guion bajo o guion. No se recortó ni se buscó un alias." };

  const field = params.has("field") ? params.get("field") : null;
  if (field !== null && !documentKnowledgeProvenanceFields.includes(field))
    return { error: "El campo no coincide exactamente con Definition, Condition, Effect, Exception, Scope o Validity." };

  const evidenceId = params.has("evidenceId") ? params.get("evidenceId") : null;
  if (evidenceId !== null && !/^[0-9a-f]{64}$/.test(evidenceId))
    return { error: "evidenceId debe ser un SHA-256 literal de 64 caracteres hexadecimales minúsculos. No se usó un ID de cita como respaldo." };

  const offset = documentKnowledgeProvenanceParseInteger(params, "offset", 0, 0, 1_000_000);
  if (offset.error) return offset;
  const limit = documentKnowledgeProvenanceParseInteger(params, "limit", 20, 1, 20);
  if (limit.error) return limit;

  return {
    request: {
      resultId,
      key,
      field,
      evidenceId,
      offset: offset.value,
      limit: limit.value
    }
  };
}

function documentKnowledgeProvenanceBuildRoute(request, changes = {}) {
  const next = new URLSearchParams({
    result: request.resultId,
    vista: "procedencia"
  });
  const key = Object.hasOwn(changes, "key") ? changes.key : request.key;
  const field = Object.hasOwn(changes, "field") ? changes.field : request.field;
  const evidenceId = Object.hasOwn(changes, "evidenceId") ? changes.evidenceId : request.evidenceId;
  const offset = Object.hasOwn(changes, "offset") ? changes.offset : request.offset;
  const limit = Object.hasOwn(changes, "limit") ? changes.limit : request.limit;
  if (key !== null && key !== undefined) next.set("key", key);
  if (field !== null && field !== undefined) next.set("field", field);
  if (evidenceId !== null && evidenceId !== undefined) next.set("evidenceId", evidenceId);
  next.set("offset", String(offset));
  next.set("limit", String(limit));
  return next;
}

function documentKnowledgeProvenanceBuildFilterForm(section, request) {
  const form = element("form", null, "judgment-form panel");
  form.append(
    element("h3", "Filtrar usos de citas"),
    element("p", "Los filtros se combinan dentro de este expediente. La clave se envía tal como se escribe, sin alias ni recorte.", "muted compact")
  );

  const keyInput = element("input");
  keyInput.type = "search";
  keyInput.name = "key";
  keyInput.maxLength = 80;
  keyInput.value = request.key ?? "";
  keyInput.placeholder = "Clave exacta del concepto";
  const keyLabel = element("label", "Clave del concepto (opcional)");
  keyLabel.append(keyInput);

  const fieldSelect = element("select");
  fieldSelect.name = "field";
  fieldSelect.append(option("", "Todos los campos"));
  for (const field of documentKnowledgeProvenanceFields)
    fieldSelect.append(option(field, field));
  fieldSelect.value = request.field ?? "";
  const fieldLabel = element("label", "Campo exacto (opcional)");
  fieldLabel.append(fieldSelect);

  const evidenceInput = element("input");
  evidenceInput.type = "text";
  evidenceInput.name = "evidenceId";
  evidenceInput.maxLength = 64;
  evidenceInput.value = request.evidenceId ?? "";
  evidenceInput.autocomplete = "off";
  evidenceInput.spellcheck = false;
  evidenceInput.placeholder = "SHA-256 exacto de la evidencia";
  const evidenceLabel = element("label", "Evidencia (evidenceId, opcional)");
  evidenceLabel.append(evidenceInput);

  const limitInput = element("input");
  limitInput.type = "number";
  limitInput.name = "limit";
  limitInput.min = "1";
  limitInput.max = "20";
  limitInput.step = "1";
  limitInput.required = true;
  limitInput.value = String(request.limit);
  const limitLabel = element("label", "Usos por página (1–20)");
  limitLabel.append(limitInput);

  const submit = element("button", "Consultar usos", "secondary");
  submit.type = "submit";
  const formStatus = element("p", "", "alert");
  formStatus.hidden = true;
  formStatus.setAttribute("role", "alert");
  form.append(keyLabel, fieldLabel, evidenceLabel, limitLabel, submit, formStatus);
  form.addEventListener("submit", event => {
    event.preventDefault();
    formStatus.hidden = true;
    const key = keyInput.value === "" ? null : keyInput.value;
    if (key !== null && !/^[\p{L}\p{N}_-]{1,80}$/u.test(key)) {
      formStatus.textContent = "La clave debe coincidir exactamente con 1–80 letras o dígitos Unicode, guion bajo o guion. No se recortó.";
      formStatus.hidden = false;
      keyInput.focus();
      return;
    }
    const evidenceId = evidenceInput.value === "" ? null : evidenceInput.value;
    if (evidenceId !== null && !/^[0-9a-f]{64}$/.test(evidenceId)) {
      formStatus.textContent = "Escribe el SHA-256 literal de 64 caracteres hexadecimales minúsculos, sin espacios ni cambios.";
      formStatus.hidden = false;
      evidenceInput.focus();
      return;
    }
    const limitText = limitInput.value;
    const limit = /^\d+$/.test(limitText) ? Number(limitText) : NaN;
    if (!Number.isSafeInteger(limit) || limit < 1 || limit > 20) {
      formStatus.textContent = "El tamaño de página debe ser un entero entre 1 y 20.";
      formStatus.hidden = false;
      limitInput.focus();
      return;
    }
    const route = documentKnowledgeProvenanceBuildRoute(request, {
      key,
      field: fieldSelect.value === "" ? null : fieldSelect.value,
      evidenceId,
      offset: 0,
      limit
    });
    location.hash = knowledgeRoute(route);
  });
  section.append(form);
}

function documentKnowledgeProvenanceMatchesResponse(page, request) {
  const selection = page?.selection;
  const header = page?.header;
  if (!header || header.resultId !== request.resultId || header.current !== true)
    return "La respuesta no confirma el ID exacto del expediente vigente. Se descartó sin reemplazarlo.";
  if (!selection || selection.resultId !== request.resultId
      || selection.key !== request.key || selection.field !== request.field
      || selection.evidenceId !== request.evidenceId
      || selection.offset !== request.offset || selection.limit !== request.limit
      || page.limit !== request.limit)
    return "La respuesta no conserva exactamente el expediente, filtros y presupuesto solicitados. Se descartó.";
  if (!Number.isSafeInteger(page.total) || page.total < 0
      || page.offset !== request.offset || !Array.isArray(page.items)
      || typeof page.hasMore !== "boolean" || page.items.length > request.limit)
    return "La respuesta de paginación es incompleta o no coincide con el desplazamiento pedido. Se descartó.";
  if ((page.offset < page.total && (page.items.length === 0 || page.offset + page.items.length > page.total))
      || (page.offset >= page.total && page.items.length !== 0)
      || (page.hasMore && page.items.length !== request.limit)
      || page.hasMore !== (page.offset + page.items.length < page.total))
    return "El total, la ventana de resultados y hasMore no son coherentes entre sí. Se descartó la página.";

  const citationIds = new Set();
  for (const item of page.items) {
    const evidenceId = item?.evidence?.id;
    const quote = item?.quote;
    if (!item || typeof item.id !== "string" || item.id.length === 0
        || citationIds.has(item.id)
        || typeof item.conceptId !== "string" || typeof item.key !== "string"
        || !documentKnowledgeProvenanceFields.includes(item.fieldKind)
        || typeof evidenceId !== "string" || !/^[0-9a-f]{64}$/.test(evidenceId)
        || !quote || quote.evidenceId !== evidenceId
        || typeof quote.corpusResultId !== "string" || quote.corpusResultId.length === 0
        || typeof quote.text !== "string")
      return "Un uso no conserva por separado Citation.Id, Evidence.Id y Quote.CorpusResultId. Se descartó la respuesta.";
    citationIds.add(item.id);
    if ((request.key !== null && item.key !== request.key)
        || (request.field !== null && item.fieldKind !== request.field)
        || (request.evidenceId !== null && evidenceId !== request.evidenceId))
      return "Un uso devuelto no satisface los filtros exactos. Se descartó sin mostrar resultados sustitutos.";
  }
  return null;
}

function documentKnowledgeProvenanceOpenOriginalButton(item) {
  const button = element("button", "Abrir y verificar el original", "secondary");
  button.type = "button";
  button.setAttribute("aria-label", `Verificar el original citado por ${item.key}, campo ${item.fieldKind}`);
  button.addEventListener("click", () => openEvidence(
    { resultId: item.quote.corpusResultId, id: item.evidence.id },
    item.quote.text,
    "knowledge-evidence"
  ));
  return button;
}

function documentKnowledgeProvenanceConceptLinks(item, request) {
  const links = element("nav", null, "code-actions compact");
  links.setAttribute("aria-label", `Acciones para ${item.key}, campo ${item.fieldKind}`);

  const card = new URLSearchParams({ result: request.resultId, vista: "ficha", key: item.key });
  links.append(knowledgeRouteLink("Abrir ficha", card));

  const trace = new URLSearchParams({
    result: request.resultId,
    vista: "recorrido",
    key: item.key,
    direction: "dependencies",
    depth: "2"
  });
  links.append(knowledgeRouteLink("Abrir traza de dependencias", trace));

  const routeDefaults = new URLSearchParams({ direction: "dependencies", depth: "2" });
  links.append(documentKnowledgeRouteActionLink(
    "Usar en una ruta de conceptos",
    request.resultId,
    item.key,
    routeDefaults,
    "from"
  ));

  const alreadyUnfilteredEvidence = request.evidenceId === item.evidence.id
    && request.key === null && request.field === null && request.offset === 0;
  if (!alreadyUnfilteredEvidence) {
    const allUses = documentKnowledgeProvenanceBuildRoute(request, {
      key: null,
      field: null,
      evidenceId: item.evidence.id,
      offset: 0
    });
    links.append(knowledgeRouteLink("Ver todos los usos de esta evidencia en este expediente", allUses));
  }
  return links;
}

function documentKnowledgeProvenanceRenderUsage(section, item, request) {
  const card = element("article", null, "panel");
  card.append(
    element("h3", [item.key, item.fieldKind].join(" · ")),
    element("p", "Este es un uso de cita asociado al concepto y campo mostrados; no es una regla aprobada ni demuestra una arista o causalidad.", "muted compact"),
    ...((window.documentCsvEvidence?.hasLocator(item.evidence) === true || window.documentCsvEvidence?.isCsvPath(item.evidence) === true)
      ? [element("p", "Texto derivado de fila CSV; no es literal del original. RAG no ejecuta fórmulas; una hoja de cálculo externa podría interpretarlas.", "muted compact"),
        element("blockquote", item.quote.text || "Texto derivado vacío")]
      : [element("blockquote", item.quote.text || "Cita literal vacía")])
  );
  if (item.evidence.unitPath) {
    const csvLocator = window.documentCsvEvidence?.locatorOf(item.evidence);
    const docxLocator = window.documentDocxEvidence?.locatorOf(item.evidence);
    const location = csvLocator || window.documentCsvEvidence?.isCsvPath(item.evidence) === true
      ? " · " + window.documentCsvEvidence.locationText(item.evidence)
      : docxLocator ? " · " + window.documentDocxEvidence.format(docxLocator) : "";
    card.append(element("p", "Ubicación registrada: " + item.evidence.unitPath + location, "compact"));
  }
  card.append(documentKnowledgeProvenanceOpenOriginalButton(item));
  card.append(documentKnowledgeProvenanceConceptLinks(item, request));
  section.append(card);
}

function documentKnowledgeProvenanceRenderPage(section, page, request) {
  const summary = element("section", null, "panel");
  summary.append(
    element("h2", request.evidenceId === null ? "Usos de citas" : "Usos de la evidencia seleccionada"),
    element("p", `${page.total} uso(s) en este expediente · offset ${page.offset} · ventana ${request.limit} · hasMore: ${page.hasMore ? "sí" : "no"}.`, "muted compact"),
    element("p", "La vigencia del expediente es lógica. El original se vuelve a verificar al abrirlo; esta vista no afirma frescura física continua.", "muted compact")
  );
  if (page.header.limitedContext === true)
    summary.append(badge("Contexto de origen parcial", "warning"));
  else if (page.header.limitedContext === false)
    summary.append(badge("Contexto de origen no marcado como parcial"));
  if (page.header.scopeStatement)
    summary.append(element("p", page.header.scopeStatement, "muted compact"));
  section.append(summary);

  if (page.items.length) {
    const first = page.offset + 1;
    const last = page.offset + page.items.length;
    section.append(element("p", `Mostrando los usos ${first}–${last} de ${page.total}.`, "muted compact"));
    for (const item of page.items) documentKnowledgeProvenanceRenderUsage(section, item, request);
  } else if (page.total === 0) {
    if (request.evidenceId !== null) {
      section.append(element("p", "No se encontraron usos de esta evidencia en el expediente seleccionado. Esto no indica si la evidencia existe en otros expedientes.", "compact"));
    } else {
      section.append(element("p", "No hay usos de cita que coincidan con estos filtros en el expediente seleccionado.", "compact"));
    }
  } else if (page.offset > page.total) {
    section.append(element("p", `La página solicitada empieza en el offset ${page.offset}, después de los ${page.total} usos coincidentes. El total permanece disponible; no equivale a un resultado vacío global.`, "compact"));
  } else {
    section.append(element("p", `No hay usos a partir del offset ${page.offset}; existen ${page.total} usos en páginas anteriores.`, "compact"));
  }

  const paging = element("nav", null, "code-actions compact");
  paging.setAttribute("aria-label", "Paginación de usos de cita");
  if (request.offset > 0) {
    paging.append(knowledgeRouteLink("Primera página", documentKnowledgeProvenanceBuildRoute(request, { offset: 0 })));
    const previousOffset = Math.max(0, request.offset - request.limit);
    paging.append(knowledgeRouteLink("Página anterior", documentKnowledgeProvenanceBuildRoute(request, { offset: previousOffset })));
  }
  if (page.total > 0 && page.offset >= page.total) {
    const lastPageOffset = Math.floor((page.total - 1) / request.limit) * request.limit;
    if (lastPageOffset !== request.offset)
      paging.append(knowledgeRouteLink("Última página con usos", documentKnowledgeProvenanceBuildRoute(request, { offset: lastPageOffset })));
  }
  if (page.hasMore) {
    const nextOffset = request.offset + request.limit;
    if (nextOffset <= 1_000_000)
      paging.append(knowledgeRouteLink("Página siguiente", documentKnowledgeProvenanceBuildRoute(request, { offset: nextOffset })));
    else
      paging.append(element("span", "Hay más usos, pero se alcanzó el offset máximo admitido para esta consulta.", "muted compact"));
  }
  if (paging.childElementCount) section.append(paging);
}

async function loadDocumentKnowledgeProvenance(host, resultId, params, selected, signal, generation) {
  if (!host) return;
  const section = element("section", null, "review-results");
  section.append(
    element("h2", "Procedencia bidireccional de citas"),
    element("p", "Consulta usos de citas por concepto y campo, o sigue un Evidence.Id exacto hacia todos sus usos en este expediente. Cada fila es un uso de cita, no un documento único.", "muted compact")
  );
  host.append(section);

  const parsed = documentKnowledgeProvenanceParseRequest(resultId, params, selected);
  if (parsed.error) {
    knowledgeStatus(section, parsed.error, "error");
    return;
  }
  const request = parsed.request;
  documentKnowledgeProvenanceBuildFilterForm(section, request);
  const pending = element("p", "Consultando usos de citas en el expediente seleccionado.", "muted compact");
  pending.setAttribute("role", "status");
  section.append(pending);

  const query = new URLSearchParams();
  if (request.key !== null) query.set("key", request.key);
  if (request.field !== null) query.set("field", request.field);
  if (request.evidenceId !== null) query.set("evidenceId", request.evidenceId);
  query.set("offset", String(request.offset));
  query.set("limit", String(request.limit));

  try {
    const page = await api(`/api/document-knowledge/${encodeURIComponent(request.resultId)}/citations?${query}`, { signal });
    if (!documentKnowledgeProvenanceIsCurrent(signal, generation)) return;
    const mismatch = documentKnowledgeProvenanceMatchesResponse(page, request);
    pending.remove();
    if (mismatch) {
      knowledgeStatus(section, mismatch, "error");
      return;
    }
    documentKnowledgeProvenanceRenderPage(section, page, request);
  } catch (error) {
    if (!documentKnowledgeProvenanceIsCurrent(signal, generation) || error.name === "AbortError") return;
    pending.remove();
    knowledgeStatus(section, "No se pudieron consultar los usos de cita del expediente exacto: " + error.message, "error");
  }
}
