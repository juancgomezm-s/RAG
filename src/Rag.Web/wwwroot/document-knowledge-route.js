"use strict";

const documentKnowledgeRouteMaxNodes = 25;
const documentKnowledgeRouteMaxEdges = 100;

function documentKnowledgeRouteRepeatedParameters(params) {
  return ["result", "vista", "from", "to", "direction", "depth"]
    .filter(name => params.getAll(name).length > 1);
}

function documentKnowledgeRouteActionLink(label, resultId, key, params, endpoint) {
  const direction = params.has("direction") ? params.get("direction") : "dependencies";
  const depth = params.has("depth") ? params.get("depth") : "2";
  const next = new URLSearchParams({
    result: resultId,
    vista: "ruta",
    direction,
    depth
  });
  if (endpoint === "from") next.set("from", key);
  else next.set("to", key);
  const other = endpoint === "from" ? "to" : "from";
  if (params.has(other)) next.set(other, params.get(other));
  return knowledgeRouteLink(label, next);
}

function documentKnowledgeRouteNavigate(params) {
  const target = knowledgeRoute(params);
  if (location.hash !== target) {
    location.hash = target;
    return;
  }
  loadDocumentKnowledge(new URLSearchParams(params));
}

function documentKnowledgeRouteHeaderIsValid(header, resultId) {
  return header && typeof header === "object"
    && typeof header.version === "string"
    && header.resultId === resultId
    && typeof header.contextResultId === "string"
    && typeof header.modelSha256 === "string"
    && header.current === true
    && typeof header.limitedContext === "boolean"
    && Number.isInteger(header.unknownFields) && header.unknownFields >= 0
    && Number.isInteger(header.uncitedFields) && header.uncitedFields >= 0
    && Array.isArray(header.corpora)
    && header.corpora.every(corpus => corpus && typeof corpus.resultId === "string"
      && typeof corpus.sourceId === "string" && typeof corpus.snapshotId === "string"
      && typeof corpus.profileId === "string" && typeof corpus.generation === "number"
      && Number.isFinite(corpus.generation) && typeof corpus.complete === "boolean")
    && typeof header.scopeStatement === "string";
}

function documentKnowledgeRouteValidate(report, expected) {
  if (!report || typeof report !== "object") return "La respuesta no tiene el objeto esperado de ruta.";
  const selection = report.selection;
  if (!selection || typeof selection !== "object"
    || selection.resultId !== expected.resultId
    || selection.from !== expected.from
    || selection.to !== expected.to
    || selection.direction !== expected.direction
    || selection.depth !== expected.depth
    || selection.maxNodes !== documentKnowledgeRouteMaxNodes
    || selection.maxEdges !== documentKnowledgeRouteMaxEdges)
    return "La respuesta no confirma el expediente, las claves exactas, la dirección y los presupuestos seleccionados.";
  if (report.direction !== expected.direction
    || !documentKnowledgeRouteHeaderIsValid(report.header, expected.resultId))
    return "La cabecera o dirección de la respuesta no coincide con el expediente vigente seleccionado.";
  if (report.reachable !== true && report.reachable !== false && report.reachable !== null)
    return "La respuesta no contiene un valor válido de alcanzabilidad.";
  if (typeof report.completeSearch !== "boolean"
    || !Array.isArray(report.nodes) || !Array.isArray(report.edges) || !Array.isArray(report.frontier))
    return "La respuesta no respeta la estructura de ruta documental.";
  if (report.nodes.length > documentKnowledgeRouteMaxNodes || report.edges.length > documentKnowledgeRouteMaxEdges)
    return "La respuesta excede los presupuestos de nodos o aristas seleccionados.";
  if (report.completeSearch !== (report.frontier.length === 0))
    return "La respuesta combina una frontera incompatible con el indicador de búsqueda completa.";
  if (report.reachable === false && !report.completeSearch)
    return "La respuesta marca como inalcanzable un destino sin completar la búsqueda.";
  if (report.reachable === null && report.completeSearch)
    return "La respuesta deja la alcanzabilidad indeterminada aunque la búsqueda está completa.";

  const nodeIds = new Set();
  for (const node of report.nodes) {
    if (!node || typeof node.id !== "string" || typeof node.key !== "string" || typeof node.concept !== "string"
      || !Array.isArray(node.aliases) || !node.aliases.every(alias => typeof alias === "string")
      || !Array.isArray(node.fields) || !node.fields.every(field => field
        && typeof field.kind === "string"
        && (field.proposal === null || typeof field.proposal === "string")
        && typeof field.state === "string" && Array.isArray(field.quotes))
      || !Array.isArray(node.dependsOnConceptIds) || !node.dependsOnConceptIds.every(id => typeof id === "string")
      || typeof node.attestation !== "string" || nodeIds.has(node.id))
      return "La respuesta contiene un nodo incompleto o repetido.";
    nodeIds.add(node.id);
  }
  const edgeIds = new Set();
  for (const edge of report.edges) {
    if (!edge || typeof edge.id !== "string" || typeof edge.fromConceptId !== "string"
      || typeof edge.toConceptId !== "string" || typeof edge.kind !== "string" || edgeIds.has(edge.id))
      return "La respuesta contiene una arista incompleta.";
    edgeIds.add(edge.id);
  }
  for (const boundary of report.frontier) {
    if (!boundary || typeof boundary.nextConceptId !== "string"
      || !["DepthBudget", "NodeBudget", "EdgeBudget"].includes(boundary.reason)
      || !boundary.edge || typeof boundary.edge.id !== "string"
      || typeof boundary.edge.fromConceptId !== "string" || typeof boundary.edge.toConceptId !== "string"
      || typeof boundary.edge.kind !== "string")
      return "La respuesta contiene una frontera incompleta.";
    const expectedNext = expected.direction === "dependencies"
      ? boundary.edge.toConceptId : boundary.edge.fromConceptId;
    if (boundary.nextConceptId !== expectedNext)
      return "La frontera no conserva el extremo siguiente según la dirección elegida.";
  }
  if (report.reachable !== true) {
    if (report.nodes.length || report.edges.length)
      return "La respuesta incluye nodos o aristas sin declarar una ruta encontrada.";
    return null;
  }
  if (!report.nodes.length || report.nodes[0].key !== expected.from
    || report.nodes[report.nodes.length - 1].key !== expected.to
    || report.edges.length !== report.nodes.length - 1)
    return "Los extremos u orden de la ruta no coinciden con las claves seleccionadas.";
  for (let index = 0; index < report.edges.length; index++) {
    const edge = report.edges[index];
    const current = report.nodes[index];
    const next = report.nodes[index + 1];
    const originalFrom = expected.direction === "dependencies" ? current.id : next.id;
    const originalTo = expected.direction === "dependencies" ? next.id : current.id;
    if (edge.fromConceptId !== originalFrom || edge.toConceptId !== originalTo)
      return "Una arista no enlaza los nodos consecutivos en la dirección seleccionada.";
  }
  return null;
}

function documentKnowledgeRouteBoundaryReason(reason) {
  return ({
    DepthBudget: "Se alcanzó la profundidad máxima elegida.",
    NodeBudget: "Se alcanzó el límite de nodos.",
    EdgeBudget: "Se alcanzó el límite de aristas."
  })[reason] ?? "La búsqueda quedó limitada.";
}

function documentKnowledgeRouteStatus(report, expected) {
  const partialRecord = report.header.limitedContext;
  let text;
  let tone;
  if (report.reachable === true) {
    text = report.completeSearch
      ? "Se encontró una ruta entre las claves exactas y la búsqueda terminó sin fronteras pendientes."
      : "Se encontró una ruta entre las claves exactas, pero la búsqueda quedó parcial por sus presupuestos.";
    tone = report.completeSearch ? "good" : "warning";
  } else if (report.reachable === false) {
    text = "No se halló una ruta en el registro consultado y la búsqueda terminó sin fronteras pendientes.";
    tone = "warning";
  } else {
    text = "No se pudo determinar si hay una ruta porque quedaron fronteras de búsqueda.";
    tone = "warning";
  }
  if (partialRecord) {
    text += " El expediente ya está marcado como parcial: este resultado solo describe lo registrado en él y no establece ausencia general.";
    tone = "warning";
  } else if (report.reachable === false) {
    text += " La ausencia se limita a este registro; no demuestra que la relación no exista fuera de él.";
  }
  const status = element("p", text, "alert " + tone);
  status.setAttribute("role", "status");
  status.append(document.createTextNode(" Dirección: " +
    (expected.direction === "dependencies" ? "hacia dependencias" : "hacia dependientes") + "."));
  return status;
}

function documentKnowledgeRouteRender(host, report, expected, params) {
  const result = element("section", null, "panel");
  result.append(element("h3", "Resultado de la ruta"), documentKnowledgeRouteStatus(report, expected));
  result.append(element("p", "Origen, clave exacta: " + expected.from, "compact"),
    element("p", "Destino, clave exacta: " + expected.to, "compact"),
    codeTable(["Presupuesto", "Seleccionado"], [
      ["Dirección", expected.direction === "dependencies" ? "Dependencias" : "Dependientes"],
      ["Profundidad máxima", expected.depth],
      ["Nodos máximos", expected.maxNodes],
      ["Aristas máximas", expected.maxEdges]
    ], ""));
  result.append(knowledgeComparisonHeaderCard("Procedencia del expediente", report.header, null));

  if (report.reachable === true) {
    result.append(element("h4", "Nodos en orden de recorrido"));
    const byId = new Map(report.nodes.map(node => [node.id, node]));
    report.nodes.forEach((node, index) => {
      const card = element("article", null, "panel");
      card.append(element("h5", (index + 1) + ". " + knowledgeConceptTitle(node)),
        element("p", "Clave literal: " + node.key, "compact"));
      card.append(knowledgeDictionaryLink(expected.resultId, node.key, params),
        documentKnowledgeRouteActionLink("Usar como origen", expected.resultId, node.key, params, "from"),
        documentKnowledgeRouteActionLink("Usar como destino", expected.resultId, node.key, params, "to"));
      result.append(card);
    });
    result.append(element("h4", "Aristas declaradas en orden de recorrido"));
    report.edges.forEach((edge, index) => {
      const stepFrom = report.nodes[index];
      const stepTo = report.nodes[index + 1];
      const declaredFrom = byId.get(edge.fromConceptId);
      const declaredTo = byId.get(edge.toConceptId);
      const card = element("article", null, "panel");
      card.append(element("h5", "Paso " + (index + 1) + ": " + knowledgeValue(stepFrom?.key) + " → " + knowledgeValue(stepTo?.key)),
        element("p", "Arista original declarada: " + knowledgeValue(declaredFrom?.key) + " → " +
          knowledgeValue(declaredTo?.key) + " · " + knowledgeEdgeKind(edge.kind), "compact"));
      result.append(card);
    });
    result.append(element("p", "Las aristas representan dependencias declaradas y no incluyen citas propias. Abre la ficha de cada nodo para consultar las citas asociadas a sus campos.", "muted compact"));
  } else {
    result.append(element("p", "No hay nodos ni aristas de ruta para mostrar. Las fronteras describen lo que quedó pendiente de explorar.", "compact"));
  }

  if (report.frontier.length) {
    result.append(element("h4", "Frontera de búsqueda"));
    const byId = new Map(report.nodes.map(node => [node.id, node]));
    report.frontier.forEach((boundary, index) => {
      const from = byId.get(boundary.edge.fromConceptId);
      const to = byId.get(boundary.edge.toConceptId);
      const card = element("article", null, "panel alert warning");
      card.append(element("h5", "Frontera " + (index + 1) + " · " + documentKnowledgeRouteBoundaryReason(boundary.reason)),
        element("p", "Siguiente concepto, ID registrado: " + boundary.nextConceptId, "compact"),
        element("p", "Arista declarada (IDs): " + boundary.edge.fromConceptId + " → " + boundary.edge.toConceptId +
          (from && to ? " · claves: " + from.key + " → " + to.key : "") + " · " +
          knowledgeEdgeKind(boundary.edge.kind), "compact"));
      result.append(card);
    });
  }
  host.append(result);
}

async function loadDocumentKnowledgeRoute(host, resultId, params, selected, signal, generation) {
  const section = element("section", null, "panel");
  section.append(element("h2", "Ruta entre conceptos"),
    element("p", "Consulta una ruta entre dos claves literales del mismo expediente vigente. Los alias no resuelven extremos por sí solos.", "muted compact"),
    element("p", "La vigencia mostrada corresponde al registro lógico: esta ruta no comprueba que los archivos fuente sigan presentes. Abre las fichas y sus citas para usar la verificación existente del original.", "alert warning"));
  const form = element("form", null, "judgment-form");
  const from = element("input");
  from.type = "search";
  from.name = "from";
  from.maxLength = 256;
  from.required = true;
  from.value = params.get("from") ?? "";
  from.placeholder = "Clave exacta de origen";
  const fromLabel = element("label", "Origen, clave exacta");
  fromLabel.append(from);
  const to = element("input");
  to.type = "search";
  to.name = "to";
  to.maxLength = 256;
  to.required = true;
  to.value = params.get("to") ?? "";
  to.placeholder = "Clave exacta de destino";
  const toLabel = element("label", "Destino, clave exacta");
  toLabel.append(to);
  const direction = element("select");
  direction.append(option("", "Selecciona dirección"),
    option("dependencies", "Hacia dependencias"), option("dependents", "Hacia dependientes"));
  const requestedDirection = params.has("direction") ? params.get("direction") : "dependencies";
  if (["dependencies", "dependents"].includes(requestedDirection)) direction.value = requestedDirection;
  const directionLabel = element("label", "Dirección");
  directionLabel.append(direction);
  const depth = element("select");
  depth.append(option("", "Selecciona profundidad"));
  for (let value = 0; value <= 5; value++)
    depth.append(option(String(value), String(value) + (value === 1 ? " nivel" : " niveles")));
  const requestedDepth = params.has("depth") ? params.get("depth") : "2";
  if (/^[0-5]$/.test(requestedDepth)) depth.value = requestedDepth;
  const depthLabel = element("label", "Profundidad máxima");
  depthLabel.append(depth);
  const submit = element("button", "Consultar ruta", "secondary");
  submit.type = "submit";
  form.append(fromLabel, toLabel, directionLabel, depthLabel,
    element("p", "Presupuestos fijos por consulta: 25 nodos y 100 aristas.", "muted compact"), submit);
  form.addEventListener("submit", event => {
    event.preventDefault();
    if (!from.value || !to.value) return;
    if (from.value.length > 256 || to.value.length > 256) return;
    if (!resultId || selected?.current !== true) return;
    if (!["dependencies", "dependents"].includes(direction.value) || !/^[0-5]$/.test(depth.value)) return;
    documentKnowledgeRouteNavigate(new URLSearchParams({
      result: resultId,
      vista: "ruta",
      from: from.value,
      to: to.value,
      direction: direction.value,
      depth: depth.value
    }));
  });
  host.append(section, form);

  if (!resultId || selected?.current !== true) {
    section.append(element("p", resultId
      ? "El expediente seleccionado no está vigente. Elige uno vigente antes de consultar rutas."
      : "Elige un expediente vigente antes de consultar rutas.", "alert warning"));
    return;
  }
  if (!params.has("from") || !params.has("to")) {
    section.append(element("p", "Completa origen y destino con sus claves exactas para consultar la ruta.", "muted compact"));
    return;
  }
  const fromKey = params.get("from");
  const toKey = params.get("to");
  if (!fromKey || !toKey || fromKey.length > 256 || toKey.length > 256) {
    section.append(element("p", "Cada extremo debe contener de 1 a 256 caracteres por parámetro HTTP. No se recortaron ni sustituyeron las claves del enlace; la coincidencia literal la valida el expediente.", "alert error"));
    return;
  }
  if (!params.has("direction") || !params.has("depth")) {
    section.append(element("p", "Confirma la dirección y la profundidad para que el enlace guarde la selección completa.", "muted compact"));
    return;
  }
  const routeDirection = params.get("direction");
  const routeDepth = params.get("depth");
  if (!["dependencies", "dependents"].includes(routeDirection) || !/^[0-5]$/.test(routeDepth)) {
    section.append(element("p", "La dirección o profundidad del enlace no es válida. Corrige la selección antes de consultar; no se aplicó un valor alternativo.", "alert error"));
    return;
  }
  const expected = {
    resultId,
    from: fromKey,
    to: toKey,
    direction: routeDirection,
    depth: Number(routeDepth),
    maxNodes: documentKnowledgeRouteMaxNodes,
    maxEdges: documentKnowledgeRouteMaxEdges
  };
  const pending = element("p", "Consultando las dependencias declaradas en el expediente.", "muted compact");
  section.append(pending);
  try {
    const query = new URLSearchParams({
      from: fromKey,
      to: toKey,
      direction: expected.direction,
      depth: String(expected.depth)
    });
    const report = await api("/api/document-knowledge/" + encodeURIComponent(resultId) + "/route?" + query, { signal });
    if (signal.aborted || generation !== documentKnowledgeGeneration) return;
    pending.remove();
    const invalid = documentKnowledgeRouteValidate(report, expected);
    if (invalid) {
      section.append(element("p", invalid + " No se mostrará una ruta que no confirme la selección.", "alert error"));
      return;
    }
    documentKnowledgeRouteRender(section, report, expected, params);
  } catch (error) {
    if (error.name !== "AbortError" && generation === documentKnowledgeGeneration && !signal.aborted) {
      pending.remove();
      section.append(element("p", "No se pudo consultar la ruta: " + error.message, "alert"));
    }
  }
}
