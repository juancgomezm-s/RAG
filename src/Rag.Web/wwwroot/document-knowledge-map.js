"use strict";

function documentKnowledgeMapSvgElement(name, attributes = {}) {
  const node = document.createElementNS("http://www.w3.org/2000/svg", name);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
  return node;
}

function documentKnowledgeMapConceptLabel(node) {
  return [node?.name, node?.key].filter(value => typeof value === "string" && value.length > 0).join(" · ")
    || "Concepto sin nombre";
}

function documentKnowledgeMapShortLabel(value, maxLength = 24) {
  const text = String(value ?? "");
  return text.length > maxLength ? text.slice(0, maxLength - 1) + "…" : text;
}

function documentKnowledgeMapKeyIsValid(key) {
  return typeof key === "string" && /^[\p{L}\p{N}_-]{1,80}$/u.test(key);
}

function documentKnowledgeMapFicheLink(label, resultId, key) {
  const target = new URLSearchParams({ result: resultId, vista: "ficha", key });
  return knowledgeRouteLink(label, target);
}

function documentKnowledgeMapTraceLink(label, resultId, key) {
  const target = new URLSearchParams({ result: resultId, vista: "recorrido", key, direction: "dependencies", depth: "2" });
  return knowledgeRouteLink(label, target);
}

function documentKnowledgeMapRouteActionLinks(resultId, key) {
  const defaults = new URLSearchParams({ direction: "dependencies", depth: "2" });
  const actions = element("div", null, "code-actions compact");
  actions.append(
    documentKnowledgeRouteActionLink("Usar como origen de una ruta", resultId, key, defaults, "from"),
    documentKnowledgeRouteActionLink("Usar como destino de una ruta", resultId, key, defaults, "to")
  );
  return actions;
}

function documentKnowledgeMapProvenanceLink(label, resultId, filters = {}) {
  const target = new URLSearchParams({ result: resultId, vista: "procedencia" });
  for (const name of ["key", "field", "evidenceId", "offset", "limit"])
    if (filters[name] !== undefined && filters[name] !== null && filters[name] !== "") target.set(name, String(filters[name]));
  return knowledgeRouteLink(label, target);
}

function documentKnowledgeMapEndpointLabel(conceptId, nodeById, resultId) {
  const node = nodeById.get(conceptId);
  if (!node) return element("span", "Concepto no incluido en los nodos devueltos (ID: " + conceptId + "). No hay enlace disponible.");
  if (!node.key) return element("span", documentKnowledgeMapConceptLabel(node) + " (ID: " + conceptId + "; clave no disponible)");
  return documentKnowledgeMapFicheLink(documentKnowledgeMapConceptLabel(node), resultId, node.key);
}

function documentKnowledgeMapSvg(nodes, edges, resultId) {
  const columns = 5;
  const horizontalStep = 130;
  const verticalStep = 100;
  const rows = Math.max(1, Math.ceil(nodes.length / columns));
  const height = 140 + rows * verticalStep;
  const positions = new Map();
  nodes.forEach((node, index) => positions.set(node.id, {
    x: 74 + (index % columns) * horizontalStep,
    y: 110 + Math.floor(index / columns) * verticalStep
  }));

  const svg = documentKnowledgeMapSvgElement("svg", {
    viewBox: `0 0 680 ${height}`,
    role: "group",
    "aria-label": "Diagrama de conceptos y dependencias declaradas. Selecciona un nodo para abrir su ficha."
  });
  svg.style.width = "100%";
  svg.style.height = "auto";
  svg.style.maxHeight = "36rem";
  const title = documentKnowledgeMapSvgElement("title");
  title.textContent = "Mapa acotado de conceptos. Las flechas conservan el sentido declarado de cada relación.";
  svg.append(title);

  const defs = documentKnowledgeMapSvgElement("defs");
  const marker = documentKnowledgeMapSvgElement("marker", {
    id: "document-knowledge-map-arrow",
    viewBox: "0 0 10 10",
    refX: "9",
    refY: "5",
    markerWidth: "6",
    markerHeight: "6",
    orient: "auto"
  });
  marker.append(documentKnowledgeMapSvgElement("path", { d: "M 0 0 L 10 5 L 0 10 z", fill: "#59636b" }));
  defs.append(marker);
  svg.append(defs);

  for (const edge of edges) {
    const from = positions.get(edge.fromConceptId);
    const to = positions.get(edge.toConceptId);
    if (!from || !to) continue;
    const fromNode = nodes.find(node => node.id === edge.fromConceptId);
    const toNode = nodes.find(node => node.id === edge.toConceptId);
    let relation;
    if (edge.fromConceptId === edge.toConceptId) {
      const startX = from.x + 30;
      const endX = from.x - 30;
      const loop = documentKnowledgeMapSvgElement("path", {
        d: `M ${startX} ${from.y + 37} C ${from.x + 62} ${from.y + 65}, ${from.x - 62} ${from.y + 65}, ${endX} ${from.y + 37}`,
        fill: "none",
        stroke: "#879096",
        "stroke-width": "2",
        "marker-end": "url(#document-knowledge-map-arrow)"
      });
      relation = loop;
    } else {
      const dx = to.x - from.x;
      const dy = to.y - from.y;
      const distance = Math.hypot(dx, dy);
      if (distance === 0) continue;
      const ux = dx / distance;
      const uy = dy / distance;
      const halfWidth = 55;
      const halfHeight = 29;
      const boundaryDistance = (x, y) => Math.min(
        Math.abs(x) > 0 ? halfWidth / Math.abs(x) : Number.POSITIVE_INFINITY,
        Math.abs(y) > 0 ? halfHeight / Math.abs(y) : Number.POSITIVE_INFINITY
      );
      const startDistance = boundaryDistance(ux, uy) + 2;
      const endDistance = boundaryDistance(ux, uy) + 8;
      relation = documentKnowledgeMapSvgElement("line", {
        x1: from.x + ux * startDistance,
        y1: from.y + uy * startDistance,
        x2: to.x - ux * endDistance,
        y2: to.y - uy * endDistance,
        stroke: "#879096",
        "stroke-width": "2",
        "marker-end": "url(#document-knowledge-map-arrow)"
      });
    }
    const description = documentKnowledgeMapSvgElement("title");
    description.textContent = documentKnowledgeMapConceptLabel(fromNode)
      + " → " + documentKnowledgeMapConceptLabel(toNode)
      + " · " + knowledgeEdgeKind(edge.kind);
    relation.append(description);
    svg.append(relation);
  }

  for (const node of nodes) {
    const point = positions.get(node.id);
    const interactive = documentKnowledgeMapKeyIsValid(node.key);
    const group = documentKnowledgeMapSvgElement("g", {
      role: interactive ? "button" : "img",
      "aria-label": interactive
        ? "Abrir ficha de " + documentKnowledgeMapConceptLabel(node)
        : "Clave no disponible para " + documentKnowledgeMapConceptLabel(node)
    });
    if (interactive) group.setAttribute("tabindex", "0");
    group.style.cursor = interactive ? "pointer" : "default";
    const hint = documentKnowledgeMapSvgElement("title");
    hint.textContent = node.key
      ? "Abrir ficha y citas de " + documentKnowledgeMapConceptLabel(node)
      : "Clave no disponible para este concepto";
    group.append(hint);
    group.append(documentKnowledgeMapSvgElement("rect", {
      x: point.x - 55,
      y: point.y - 29,
      width: "110",
      height: "58",
      rx: "12",
      fill: "#dce8f6",
      stroke: "#143a66",
      "stroke-width": "2"
    }));
    const name = documentKnowledgeMapSvgElement("text", {
      x: point.x,
      y: point.y - 2,
      "text-anchor": "middle",
      fill: "#29323a",
      "font-size": "11",
      "font-weight": "700"
    });
    name.textContent = documentKnowledgeMapShortLabel(node.name || node.key || "Concepto");
    const key = documentKnowledgeMapSvgElement("text", {
      x: point.x,
      y: point.y + 15,
      "text-anchor": "middle",
      fill: "#59636b",
      "font-size": "10"
    });
    key.textContent = documentKnowledgeMapShortLabel(node.key || node.id, 23);
    group.append(name, key);
    if (interactive) {
      const open = () => { location.hash = knowledgeRoute(new URLSearchParams({ result: resultId, vista: "ficha", key: node.key })); };
      group.addEventListener("click", open);
      group.addEventListener("keydown", event => {
        if (event.key !== "Enter" && event.key !== " ") return;
        event.preventDefault();
        open();
      });
    }
    svg.append(group);
  }
  return svg;
}

function documentKnowledgeMapValidateResponse(report, expected) {
  if (!report || typeof report !== "object") return "La respuesta no contiene un mapa documental.";
  const selection = report.selection;
  if (!selection || selection.resultId !== expected.resultId
    || selection.maxNodes !== expected.maxNodes || selection.maxEdges !== expected.maxEdges)
    return "La respuesta no confirma el expediente y los presupuestos exactos del mapa solicitado.";
  if (typeof documentKnowledgeRouteHeaderIsValid !== "function"
    || !documentKnowledgeRouteHeaderIsValid(report.header, expected.resultId))
    return "La cabecera no confirma que el expediente seleccionado siga vigente.";
  if (!Array.isArray(report.nodes) || report.nodes.length > expected.maxNodes
    || report.nodes.some(node => !node || typeof node.id !== "string" || typeof node.key !== "string" || typeof node.name !== "string"))
    return "La lista de nodos no coincide con el contrato de datos compactos.";
  if (report.nodes.some(node => !node.id || !documentKnowledgeMapKeyIsValid(node.key))
    || new Set(report.nodes.map(node => node.id)).size !== report.nodes.length
    || new Set(report.nodes.map(node => node.key)).size !== report.nodes.length)
    return "La respuesta contiene IDs o claves vacíos, repetidos o fuera de la sintaxis permitida.";
  if (!Array.isArray(report.edges) || report.edges.length > expected.maxEdges
    || report.edges.some(edge => !edge || typeof edge.id !== "string" || typeof edge.fromConceptId !== "string"
      || typeof edge.toConceptId !== "string" || typeof edge.kind !== "string"))
    return "La lista de relaciones no conserva los extremos declarados esperados.";
  if (new Set(report.edges.map(edge => edge.id)).size !== report.edges.length)
    return "La respuesta contiene IDs de relación repetidos.";
  for (const name of ["totalNodes", "totalEdges", "totalDiscrepancies", "omittedEdges", "omittedDiscrepancies"])
    if (!Number.isInteger(report[name]) || report[name] < 0) return "La respuesta no contiene los totales y límites esperados.";
  if (!Array.isArray(report.discrepancies) || !Array.isArray(report.knownCycles)
    || !Array.isArray(report.isolatedConceptIds) || !Array.isArray(report.omittedNodeIds)
    || report.omittedNodeIds.some(id => typeof id !== "string")
    || report.isolatedConceptIds.some(id => typeof id !== "string")
    || report.knownCycles.some(cycle => !Array.isArray(cycle) || cycle.some(id => typeof id !== "string"))
    || report.discrepancies.some(item => !item || typeof item.key !== "string"
      || typeof item.leftConceptId !== "string" || typeof item.rightConceptId !== "string"
      || typeof item.category !== "string" || typeof item.state !== "string")
    || typeof report.complete !== "boolean")
    return "La respuesta no incluye las declaraciones de ciclos, aislados, discrepancias y omisiones.";
  if (report.totalNodes < report.nodes.length || report.totalEdges < report.edges.length
    || report.totalDiscrepancies < report.discrepancies.length)
    return "Los totales declarados son menores que los elementos recibidos.";
  if (report.totalNodes - report.nodes.length !== report.omittedNodeIds.length
    || report.totalEdges - report.edges.length !== report.omittedEdges
    || report.totalDiscrepancies - report.discrepancies.length !== report.omittedDiscrepancies)
    return "Los contadores de omisión no coinciden con los totales y elementos recibidos.";
  const completeFromBudgets = report.omittedNodeIds.length === 0 && report.omittedEdges === 0
    && report.omittedDiscrepancies === 0;
  if (report.complete !== completeFromBudgets)
    return "La marca de completitud no coincide con las omisiones informadas.";
  return "";
}

function documentKnowledgeMapIdLabel(conceptId, nodeById, omittedNodeIds) {
  const node = nodeById.get(conceptId);
  if (node) return documentKnowledgeMapConceptLabel(node) + " (ID: " + conceptId + ")";
  if (omittedNodeIds.has(conceptId)) return "ID omitido por el presupuesto de nodos: " + conceptId;
  return "ID de concepto no incluido en los nodos devueltos: " + conceptId;
}

function documentKnowledgeMapRender(host, report, resultId, expected) {
  const content = element("section", null, "review-results");
  const header = report.header;
  content.append(element("h2", "Mapa del expediente vigente"),
    badge(report.complete ? "Mapa completo dentro de los límites solicitados" : "Mapa limitado por presupuesto", report.complete ? "good" : "warning"),
    element("p", "El mapa representa dependencias y discrepancias declaradas en este expediente. No demuestra causalidad, soporte semántico ni aceptación de F2. Complete solo describe el resultado dentro de estos límites, no la exhaustividad del conocimiento.", "muted compact"),
    element("p", "La vigencia es lógica. El original físico no se verifica durante el mapa ni la procedencia; se comprueba al abrir el lector de evidencia.", "alert warning"));

  content.append(codeTable(["Cabecera del expediente", "Valor"], [
    ["ID del resultado", knowledgeValue(header.resultId)],
    ["Versión de la vista", knowledgeValue(header.version)],
    ["Resultado de contexto", knowledgeValue(header.contextResultId)],
    ["Huella del modelo documental", knowledgeValue(header.modelSha256)],
    ["Contexto", header.limitedContext ? "Parcial" : "Completo según el expediente"],
    ["Campos desconocidos / sin cita", knowledgeValue(header.unknownFields) + " / " + knowledgeValue(header.uncitedFields)],
    ["Alcance declarado", knowledgeValue(header.scopeStatement)]
  ], "No hay cabecera disponible."));

  const totals = element("section", null, "panel");
  totals.append(element("h3", "Cobertura del mapa"), codeTable(["Elemento", "Recibidos / declarados"], [
    ["Nodos", report.nodes.length + " / " + report.totalNodes],
    ["Relaciones", report.edges.length + " / " + report.totalEdges],
    ["Discrepancias", report.discrepancies.length + " / " + report.totalDiscrepancies],
    ["Nodos omitidos por presupuesto", report.omittedNodeIds.length],
    ["Relaciones omitidas por presupuesto", report.omittedEdges],
    ["Discrepancias omitidas por presupuesto", report.omittedDiscrepancies],
    ["Límites solicitados", expected.maxNodes + " nodos · " + expected.maxEdges + " relaciones"],
    ["Complete dentro de los límites", report.complete ? "Sí" : "No"]
  ], "No hay totales disponibles."));
  content.append(totals);

  const nodeById = new Map(report.nodes.map(node => [node.id, node]));
  if (report.nodes.length) {
    const diagramSection = element("section", null, "panel");
    diagramSection.append(element("h3", "Diagrama de relaciones"),
      element("p", "Las flechas siguen el origen y destino declarados por el expediente. Activa un nodo para abrir su ficha.", "muted compact"),
      documentKnowledgeMapSvg(report.nodes, report.edges, resultId));
    content.append(diagramSection);
  }

  content.append(element("h3", "Nodos seleccionables"),
    codeTable(["Concepto", "Clave exacta", "ID", "Acciones"], report.nodes.map(node => {
      const actions = element("div", null, "code-actions compact");
      if (documentKnowledgeMapKeyIsValid(node.key)) actions.append(documentKnowledgeMapFicheLink("Abrir ficha", resultId, node.key),
        documentKnowledgeMapTraceLink("Abrir traza", resultId, node.key),
        documentKnowledgeMapProvenanceLink("Usos de citas", resultId, { key: node.key }),
        documentKnowledgeMapRouteActionLinks(resultId, node.key));
      else actions.append(element("span", "Clave no disponible; no se creó un enlace."));
      return [node.name || "Concepto sin nombre", node.key || "Clave no disponible", node.id, actions];
    }), "El expediente no contiene nodos para mostrar."));

  content.append(element("h3", "Relaciones declaradas"),
    element("p", "Las relaciones conservan la dirección original. Una relación faltante por presupuesto no se reconstruye ni se enlaza.", "muted compact"),
    codeTable(["Origen", "Relación", "Destino", "ID de relación"], report.edges.map(edge => [
      documentKnowledgeMapEndpointLabel(edge.fromConceptId, nodeById, resultId),
      knowledgeEdgeKind(edge.kind),
      documentKnowledgeMapEndpointLabel(edge.toConceptId, nodeById, resultId),
      edge.id
    ]), "No hay relaciones incluidas dentro de este presupuesto."));

  if (report.omittedNodeIds.length) {
    const omitted = element("details", null, "panel");
    omitted.append(element("summary", "IDs de nodos omitidos por presupuesto (" + report.omittedNodeIds.length + ")"));
    omitted.append(element("p", "Estos IDs no están representados como conceptos en este mapa. No se inventan claves ni enlaces para ellos.", "muted compact"));
    const list = element("ul");
    for (const id of report.omittedNodeIds) list.append(element("li", id));
    omitted.append(list);
    content.append(omitted);
  }
  if (report.omittedEdges) content.append(element("p", report.omittedEdges + " relación(es) no fueron incluidas por los límites del mapa; esta omisión puede incluir relaciones con extremos de nodos omitidos.", "alert warning"));

  if (report.isolatedConceptIds.length) {
    const isolated = element("section", null, "panel");
    isolated.append(element("h3", "Conceptos aislados declarados"),
      element("p", "La lista procede del modelo completo del expediente y no se recalcula a partir de las relaciones visibles; un ID no incluido en los nodos visibles no se convierte en una ficha.", "muted compact"));
    const list = element("ul");
    for (const id of report.isolatedConceptIds)
      list.append(element("li", documentKnowledgeMapIdLabel(id, nodeById, new Set(report.omittedNodeIds))));
    isolated.append(list);
    content.append(isolated);
  }

  if (report.knownCycles.length) {
    const cycles = element("section", null, "panel");
    cycles.append(element("h3", "Ciclos declarados"),
      element("p", "Los ciclos se reciben como declaraciones del modelo completo y pueden nombrar nodos omitidos del overview; no son prueba de flujo ejecutado.", "muted compact"));
    const list = element("ol");
    for (const cycle of report.knownCycles) {
      const item = element("li");
      item.textContent = (Array.isArray(cycle) ? cycle : []).map(id => documentKnowledgeMapIdLabel(id, nodeById, new Set(report.omittedNodeIds))).join(" → ");
      list.append(item);
    }
    cycles.append(list);
    content.append(cycles);
  }

  if (report.discrepancies.length || report.omittedDiscrepancies) {
    const discrepancies = element("section", null, "panel");
    discrepancies.append(element("h3", "Discrepancias declaradas"),
      element("p", "Se muestran las discrepancias del expediente sin interpretar sus notas como política aprobada.", "muted compact"),
      codeTable(["Clave", "Categoría", "Estado", "Concepto izquierdo", "Concepto derecho"], report.discrepancies.map(item => [
        item.key ?? "Clave no disponible",
        item.category ?? "Categoría desconocida",
        item.state ?? "Estado desconocido",
        item.leftConceptId ? documentKnowledgeMapEndpointLabel(item.leftConceptId, nodeById, resultId) : "ID izquierdo no disponible",
        item.rightConceptId ? documentKnowledgeMapEndpointLabel(item.rightConceptId, nodeById, resultId) : "ID derecho no disponible"
      ]), "No se devolvieron discrepancias dentro del presupuesto."));
    if (report.omittedDiscrepancies) discrepancies.append(element("p", report.omittedDiscrepancies + " discrepancia(s) no se incluyeron por presupuesto.", "alert warning"));
    content.append(discrepancies);
  }
  host.append(content);
}

async function loadDocumentKnowledgeMap(host, resultId, params, selected, signal, generation) {
  const maxNodes = Number(params.get("maxNodes") ?? "25");
  const maxEdges = Number(params.get("maxEdges") ?? "100");
  const expected = { resultId, maxNodes, maxEdges };
  const section = element("section", null, "panel");
  section.append(element("h2", "Mapa documental"),
    element("p", "Vista acotada del grafo declarado del expediente vigente. Los detalles de texto y las citas se consultan en la ficha y la procedencia.", "muted compact"));
  if (selected?.current !== true) {
    knowledgeStatus(section, "El mapa requiere un expediente vigente. El ID explicitado se conserva y no se sustituye.", "error");
    host.append(section);
    return;
  }

  const form = element("form", null, "judgment-form");
  const nodes = element("input");
  nodes.type = "number";
  nodes.name = "maxNodes";
  nodes.min = "1";
  nodes.max = "25";
  nodes.step = "1";
  nodes.required = true;
  nodes.value = String(maxNodes);
  const nodesLabel = element("label", "Máximo de nodos (1–25)");
  nodesLabel.append(nodes);
  const edges = element("input");
  edges.type = "number";
  edges.name = "maxEdges";
  edges.min = "0";
  edges.max = "100";
  edges.step = "1";
  edges.required = true;
  edges.value = String(maxEdges);
  const edgesLabel = element("label", "Máximo de relaciones (0–100)");
  edgesLabel.append(edges);
  const submit = element("button", "Actualizar presupuesto", "secondary");
  submit.type = "submit";
  form.append(nodesLabel, edgesLabel, submit);
  form.addEventListener("submit", event => {
    event.preventDefault();
    if (!form.reportValidity()) return;
    const next = new URLSearchParams({ result: resultId, vista: "mapa", maxNodes: nodes.value, maxEdges: edges.value });
    location.hash = knowledgeRoute(next);
  });
  section.append(form,
    element("p", "Expediente: " + (selected.key ?? resultId) + " · " + resultId, "muted compact"),
    knowledgeStatus(section, "Consultando el mapa acotado."));
  host.append(section);

  const query = new URLSearchParams({ maxNodes: String(maxNodes), maxEdges: String(maxEdges) });
  try {
    const report = await api(`/api/document-knowledge/${encodeURIComponent(resultId)}/graph?${query}`, { signal });
    if (signal.aborted || generation !== documentKnowledgeGeneration) return;
    const problem = documentKnowledgeMapValidateResponse(report, expected);
    if (problem) {
      section.append(element("p", problem, "alert"));
      return;
    }
    const pending = section.querySelector('[role="status"]');
    pending?.remove();
    documentKnowledgeMapRender(section, report, resultId, expected);
  } catch (error) {
    if (error.name === "AbortError" || signal.aborted || generation !== documentKnowledgeGeneration) return;
    section.append(element("p", "No se pudo cargar el mapa documental: " + error.message, "alert"));
  }
}
