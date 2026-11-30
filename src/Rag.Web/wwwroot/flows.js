"use strict";
// F5 UX-H7: editor visual de flujos (UX-031) con formularios generados desde el esquema de cada tipo de nodo (UX-032), prueba con
// eventos en vivo y reconexión (UX-033) y respuesta a solicitudes de dato intermedio (UX-044). La validación local es una ayuda:
// el servidor aplica las mismas reglas y es quien decide.

/** Valida un valor contra el subconjunto de esquema que usa el servidor (tipos, obligatorios, rangos, enumeraciones, $ref). */
function validateSchemaValue(schema, value, path, definitions, out, nodeId) {
  if (schema && schema.$ref) schema = definitions[schema.$ref.replace("#/definitions/", "")];
  const add = (p, code, message) => out.push({ path: p, code, message, nodeId });
  const type = schema?.type;
  if (type === "object") {
    if (value === null || typeof value !== "object" || Array.isArray(value)) { add(path, "type", "Debe ser un objeto."); return; }
    const props = schema.properties ?? {};
    for (const k of Object.keys(value)) if (!(k in props)) add(`${path}.${k}`, "unknown", `Parámetro desconocido «${k}»: no se acepta en silencio.`);
    for (const r of schema.required ?? []) if (!(r in value)) add(`${path}.${r}`, "required", `Falta el parámetro obligatorio «${r}».`);
    for (const [k, sub] of Object.entries(props)) if (k in value) validateSchemaValue(sub, value[k], `${path}.${k}`, definitions, out, nodeId);
  } else if (type === "array") {
    if (!Array.isArray(value)) { add(path, "type", "Debe ser una lista."); return; }
    if (schema.minItems !== undefined && value.length < schema.minItems) add(path, "minItems", `Necesita al menos ${schema.minItems} elementos.`);
    if (schema.maxItems !== undefined && value.length > schema.maxItems) add(path, "maxItems", `Admite como máximo ${schema.maxItems} elementos.`);
    value.forEach((item, i) => validateSchemaValue(schema.items, item, `${path}[${i}]`, definitions, out, nodeId));
  } else if (type === "string") {
    if (typeof value !== "string") { add(path, "type", "Debe ser texto."); return; }
    if (schema.minLength !== undefined && value.trim().length < schema.minLength) add(path, "minLength", `Necesita al menos ${schema.minLength} caracteres.`);
    if (schema.maxLength !== undefined && value.length > schema.maxLength) add(path, "maxLength", `Admite como máximo ${schema.maxLength} caracteres.`);
    if (schema.enum && !schema.enum.includes(value)) add(path, "enum", `Valor no permitido; opciones: ${schema.enum.join(", ")}.`);
  } else if (type === "integer" || type === "number") {
    if (typeof value !== "number" || !Number.isFinite(value) || (type === "integer" && !Number.isInteger(value))) { add(path, "type", type === "integer" ? "Debe ser un número entero." : "Debe ser un número."); return; }
    if (schema.minimum !== undefined && value < schema.minimum) add(path, "minimum", `Debe ser al menos ${schema.minimum}.`);
    if (schema.maximum !== undefined && value > schema.maximum) add(path, "maximum", `Debe ser como máximo ${schema.maximum}.`);
  } else if (type === "boolean" && typeof value !== "boolean") add(path, "type", "Debe ser verdadero o falso.");
}

function endpoint(text) { const i = typeof text === "string" ? text.lastIndexOf(".") : -1; return i <= 0 || i === text.length - 1 ? null : { node: text.slice(0, i), port: text.slice(i + 1) }; }

/** Validación estructural equivalente a la del servidor: raíz, tipos, puertos, compatibilidad, obligatorios, ciclos y alcance. */
function validateFlow(def, registry) {
  const d = [], types = Object.fromEntries((registry.types ?? []).map(t => [t.type, t])), nodes = def?.nodes ?? [], connections = def?.connections ?? [];
  if (!nodes.length || nodes.length > 30) d.push({ path: "nodes", code: "count", message: "Un flujo tiene de 1 a 30 nodos." });
  const byId = new Map();
  nodes.forEach((n, i) => {
    if (typeof n.id !== "string" || !/^[a-z0-9_-]{1,32}$/.test(n.id)) { d.push({ path: `nodes[${i}].id`, code: "invalid", message: "Identificador inválido: 1-32 minúsculas, dígitos, guion o guion bajo.", nodeId: n.id }); return; }
    if (byId.has(n.id)) { d.push({ path: `nodes[${i}].id`, code: "duplicate", message: `El identificador «${n.id}» está repetido.`, nodeId: n.id }); return; }
    const type = types[n.type];
    if (!type) { d.push({ path: `nodes[${i}].type`, code: "unknown", message: `Tipo de nodo desconocido «${n.type}».`, nodeId: n.id }); return; }
    byId.set(n.id, { node: n, type, index: i });
    validateSchemaValue(type.params, n.params ?? {}, `nodes[${i}].params`, registry.definitions ?? {}, d, n.id);
  });
  const root = byId.get(def?.root);
  if (!root) d.push({ path: "root", code: "missing", message: "La raíz no apunta a un nodo existente." });
  else if (!root.type.root) d.push({ path: "root", code: "type", message: `La raíz «${def.root}» debe ser un nodo de entrada.`, nodeId: def.root });
  for (const v of byId.values()) if (v.type.root && v.node.id !== def?.root) d.push({ path: "root", code: "multiple", message: `Sobra el nodo de entrada «${v.node.id}»: solo hay una raíz.`, nodeId: v.node.id });
  const incoming = new Map(), edges = [];
  connections.forEach((c, i) => {
    const p = `connections[${i}]`, from = endpoint(c.from), to = endpoint(c.to);
    if (!from || !to) { d.push({ path: p, code: "format", message: "Cada conexión va de «nodo.puerto» a «nodo.puerto».", connection: i }); return; }
    const s = byId.get(from.node), t = byId.get(to.node);
    if (!s) { d.push({ path: p + ".from", code: "unknown", message: `El nodo de origen «${from.node}» no existe.`, connection: i }); return; }
    if (!t) { d.push({ path: p + ".to", code: "unknown", message: `El nodo de destino «${to.node}» no existe.`, connection: i }); return; }
    const out = s.type.outputs.find(x => x.name === from.port), inp = t.type.inputs.find(x => x.name === to.port);
    if (!out) { d.push({ path: p + ".from", code: "port", message: `«${s.type.title}» no tiene la salida «${from.port}».`, nodeId: from.node, connection: i }); return; }
    if (!inp) { d.push({ path: p + ".to", code: "port", message: `«${t.type.title}» no tiene la entrada «${to.port}».`, nodeId: to.node, connection: i }); return; }
    if (from.node === to.node) { d.push({ path: p, code: "self", message: "Un nodo no se conecta consigo mismo.", nodeId: from.node, connection: i }); return; }
    if (out.type !== inp.type) { d.push({ path: p, code: "incompatible", message: `Conexión incompatible: sale «${out.type}» y la entrada espera «${inp.type}».`, nodeId: to.node, connection: i }); return; }
    if (incoming.has(c.to)) { d.push({ path: p + ".to", code: "multiple", message: `La entrada «${c.to}» ya está conectada.`, nodeId: to.node, connection: i }); return; }
    incoming.set(c.to, c.from); edges.push([from.node, to.node]);
  });
  if (root && edges.some(e => e[1] === def.root)) d.push({ path: "root", code: "incoming", message: "La raíz no puede recibir conexiones.", nodeId: def.root });
  for (const [id, v] of byId) for (const port of v.type.inputs) if (port.required !== false && !incoming.has(`${id}.${port.name}`))
    d.push({ path: `nodes[${v.index}].inputs.${port.name}`, code: "unconnected", message: `La entrada obligatoria «${port.name}» de «${id}» no está conectada.`, nodeId: id });
  const indegree = new Map([...byId.keys()].map(k => [k, edges.filter(e => e[1] === k).length])), queue = [...indegree].filter(([, n]) => n === 0).map(([k]) => k);
  while (queue.length) { const next = queue.shift(); for (const e of edges.filter(e => e[0] === next)) { indegree.set(e[1], indegree.get(e[1]) - 1); if (indegree.get(e[1]) === 0) queue.push(e[1]); } }
  for (const [k, n] of indegree) if (n > 0) d.push({ path: `nodes[${byId.get(k).index}]`, code: "cycle", message: `«${k}» forma parte de un ciclo.`, nodeId: k });
  if (root) {
    const reached = new Set([def.root]), stack = [def.root];
    while (stack.length) { const at = stack.pop(); for (const e of edges.filter(e => e[0] === at)) if (!reached.has(e[1])) { reached.add(e[1]); stack.push(e[1]); } }
    for (const [k, v] of byId) if (!reached.has(k)) d.push({ path: `nodes[${v.index}]`, code: "unreachable", message: `«${k}» no es alcanzable desde la raíz.`, nodeId: k });
    if (![...reached].some(k => byId.get(k)?.type.type === "responder")) d.push({ path: "nodes", code: "no_answer", message: "Ningún nodo «Responder» es alcanzable desde la raíz." });
  }
  return d;
}

/** Parámetros iniciales: solo los obligatorios con un valor válido por defecto. */
function defaultParams(schema, definitions) {
  if (schema?.$ref) schema = definitions[schema.$ref.replace("#/definitions/", "")];
  if (schema?.type === "object") { const o = {}; for (const r of schema.required ?? []) o[r] = defaultParams(schema.properties[r], definitions); return o; }
  if (schema?.type === "string") return schema.enum ? schema.enum[0] : "Escribe aquí";
  if (schema?.type === "integer" || schema?.type === "number") return schema.minimum ?? 1;
  if (schema?.type === "array") return [];
  if (schema?.type === "boolean") return false;
  return null;
}

const flowTerminalEvents = ["run-completed", "run-failed", "run-cancelled", "run-expired"];
/** Nombres legibles de estados y eventos de ejecución; un valor desconocido se muestra tal cual. */
const flowStateText = { Running: "En curso", WaitingForInput: "Esperando un dato", Completed: "Terminado", Failed: "Falló", Cancelled: "Cancelado", Expired: "Caducado" };
const flowEventText = { "run-started": "Inicio", "stage-started": "Etapa iniciada", "stage-completed": "Etapa terminada", "stage-failed": "Etapa fallida",
  "feedback-requested": "Dato solicitado", "feedback-received": "Dato recibido", "feedback-expired": "Dato caducado", "run-completed": "Fin",
  "run-failed": "Fallo", "run-cancelled": "Cancelación", "run-expired": "Caducidad" };
function flowStateLabel(state) { return flowStateText[state] ?? state ?? "desconocido"; }
function flowEventLine(e) { return `${e.seq}. ${flowEventText[e.kind] ?? e.kind}${e.nodeId ? " · " + e.nodeId : ""}: ${e.message}`; }
/** Una transmisión que no termina en un evento final se considera interrumpida, no terminada. */
function streamOutcome(events) {
  const last = events[events.length - 1];
  return last && flowTerminalEvents.includes(last.kind) ? { finished: true, kind: last.kind, message: last.message }
    : { finished: false, kind: "interrupted", message: "La conexión se cortó antes del final: la ejecución sigue en el servidor. Reconecta o consulta su estado; no repitas la prueba." };
}
/** Separa líneas NDJSON completas y devuelve el resto pendiente. */
function splitNdjson(buffer) {
  const lines = buffer.split("\n"), rest = lines.pop();
  return { events: lines.filter(l => l.trim()).map(l => JSON.parse(l)), rest };
}
/** Validación local del dato pedido; el servidor vuelve a validarlo. */
function feedbackProblem(pending, value) {
  const v = String(value ?? "").trim();
  if (!pending) return "No hay ninguna solicitud pendiente.";
  if (new Date(pending.expiresUtc) <= new Date()) return "La solicitud ya caducó.";
  if (pending.kind === "texto") return v.length >= 1 && v.length <= 500 ? null : "Escribe de 1 a 500 caracteres.";
  return (pending.options ?? []).includes(v) ? null : `Elige una de las opciones: ${(pending.options ?? []).join(", ")}.`;
}

function fEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
function fSvg(tag, attrs) { const n = document.createElementNS("http://www.w3.org/2000/svg", tag); for (const [k, v] of Object.entries(attrs ?? {})) n.setAttribute(k, v); return n; }
function fButton(text, cls) { const b = fEl("button", text, cls ?? "secondary"); b.type = "button"; return b; }
async function fRequest(path, body) {
  let r;
  try { r = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }); }
  catch { return { status: 0, value: {}, message: "No se sabe si la operación llegó al servidor; comprueba el estado antes de repetirla." }; }
  const value = await r.json().catch(() => ({}));
  return { status: r.status, value, message: r.ok ? "" : (typeof classifyOutcome === "function" ? classifyOutcome(r.status, value).message : value.error) };
}
const NODE_W = 170, NODE_H = 64;

/** Formulario generado desde el esquema: objetos anidados, listas y referencias. onChange recibe el valor nuevo. */
function schemaForm(schema, value, definitions, onChange, label) {
  if (schema?.$ref) schema = definitions[schema.$ref.replace("#/definitions/", "")];
  const wrap = fEl("div", null, "schema-form");
  if (schema.type === "object") {
    const set = fEl("fieldset"); if (label) set.append(fEl("legend", label));
    const current = value && typeof value === "object" ? { ...value } : {};
    for (const [key, sub] of Object.entries(schema.properties ?? {})) {
      const required = (schema.required ?? []).includes(key), title = `${sub.title ?? key}${required ? " *" : ""}`;
      const resolved = sub.$ref ? definitions[sub.$ref.replace("#/definitions/", "")] : sub;
      if (!required && !(key in current)) {
        const add = fButton(`Añadir ${sub.title ?? resolved.title ?? key}`);
        add.addEventListener("click", () => { current[key] = defaultParams(sub, definitions); onChange({ ...current }, true); });
        set.append(add); continue;
      }
      const field = schemaForm(sub, current[key], definitions, (v, rerender) => { current[key] = v; onChange({ ...current }, rerender); }, title);
      if (!required) { const remove = fButton(`Quitar ${key}`); remove.addEventListener("click", () => { delete current[key]; onChange({ ...current }, true); }); field.append(remove); }
      set.append(field);
    }
    wrap.append(set);
  } else if (schema.type === "array") {
    const set = fEl("fieldset"); set.append(fEl("legend", label ?? "Lista"));
    const items = Array.isArray(value) ? [...value] : [];
    items.forEach((item, i) => {
      const row = schemaForm(schema.items, item, definitions, (v) => { items[i] = v; onChange([...items]); }, `${i + 1}`);
      const remove = fButton("Quitar"); remove.addEventListener("click", () => { items.splice(i, 1); onChange([...items], true); }); row.append(remove); set.append(row);
    });
    const add = fButton("Añadir elemento"); add.addEventListener("click", () => { items.push(defaultParams(schema.items, definitions)); onChange([...items], true); }); set.append(add);
    wrap.append(set);
  } else {
    const l = fEl("label", (label ?? "") + " ");
    let control;
    if (schema.enum) { control = document.createElement("select"); for (const o of schema.enum) { const opt = fEl("option", o); opt.value = o; opt.selected = o === value; control.append(opt); } }
    else if (schema.type === "boolean") { control = document.createElement("input"); control.type = "checkbox"; control.checked = !!value; }
    else { control = document.createElement("input"); control.type = schema.type === "string" ? "text" : "number"; control.value = value ?? ""; if (schema.maxLength) control.maxLength = schema.maxLength; if (schema.minimum !== undefined) control.min = schema.minimum; if (schema.maximum !== undefined) control.max = schema.maximum; }
    control.addEventListener("change", () => onChange(schema.type === "boolean" ? control.checked : schema.type === "string" || schema.enum ? control.value : control.value === "" ? null : Number(control.value)));
    l.append(control); wrap.append(l);
  }
  return wrap;
}

async function startFlows(root) {
  const registryResponse = await fRequest("/api/flows/node-types"), registry = registryResponse.value;
  const status = fEl("p", "", "compact"); status.setAttribute("role", "status"); root.append(status);
  const say = (t, warn) => { status.textContent = t; status.className = warn ? "badge warning" : "compact"; };
  const layout = fEl("div", null, "flows-layout"), listPanel = fEl("section", null, "panel flows-list"), canvasPanel = fEl("section", null, "panel"), sidePanel = fEl("section", null, "panel flows-side");
  layout.append(listPanel, canvasPanel, sidePanel); root.append(layout);
  let flows = [], flow = null, def = null, selected = null, selectedEdge = null, armed = null, diagnostics = [];
  const svg = fSvg("svg", { class: "flows-canvas", viewBox: "0 0 900 520", role: "application", "aria-label": "Lienzo del flujo: Tab recorre nodos, flechas los mueven, Supr borra lo seleccionado" });
  const palette = fEl("div"), toolbar = fEl("div"), diagList = fEl("ul", null, "flows-diagnostics compact");
  canvasPanel.append(fEl("h2", "Lienzo"), palette, svg, toolbar, fEl("h3", "Diagnósticos"), diagList);

  async function loadList() {
    const r = await fRequest("/api/flows"); flows = r.value.items ?? [];
    listPanel.replaceChildren(fEl("h2", "Flujos"));
    const name = document.createElement("input"); name.placeholder = "Nombre del flujo nuevo"; name.maxLength = 80; name.setAttribute("aria-label", "Nombre del flujo nuevo");
    const create = fButton("Crear", "primary");
    create.addEventListener("click", async () => { const c = await fRequest("/api/flows/create", { name: name.value }); if (c.status !== 200) { say(c.message, true); return; } await loadList(); open(c.value); });
    listPanel.append(name, create);
    const ul = fEl("ul", null, "compact");
    for (const f of flows) { const li = fEl("li"), b = fButton(`${f.name}${f.published ? ` · v${f.published}` : " · sin publicar"}`); b.addEventListener("click", () => open(f)); li.append(b); ul.append(li); }
    listPanel.append(ul);
  }

  function open(f) { flow = f; def = structuredClone(f.draft ?? f.definition); selected = null; selectedEdge = null; armed = null; render(); }

  function revalidate() { diagnostics = validateFlow(def, registry); renderDiagnostics(); }
  function renderDiagnostics() {
    diagList.replaceChildren();
    if (!diagnostics.length) diagList.append(fEl("li", "Sin errores locales. El servidor valida de nuevo al guardar y publicar.", "muted"));
    for (const d of diagnostics) {
      const li = fEl("li"), b = fButton(`${d.path}: ${d.message}`, "link");
      b.addEventListener("click", () => { if (d.nodeId && def.nodes.some(n => n.id === d.nodeId)) { selected = d.nodeId; render(); svg.querySelector(`[data-node="${CSS.escape(d.nodeId)}"]`)?.focus(); } else if (d.connection !== undefined) { selectedEdge = d.connection; render(); } });
      li.append(b); diagList.append(li);
    }
  }

  function portPosition(node, type, port, output) {
    const ports = output ? type.outputs : type.inputs, i = ports.findIndex(p => p.name === port);
    return { x: (node.ui?.x ?? 20) + (output ? NODE_W : 0), y: (node.ui?.y ?? 20) + (NODE_H / (ports.length + 1)) * (i + 1) };
  }

  function render() {
    if (!def) return;
    revalidate();
    const types = Object.fromEntries(registry.types.map(t => [t.type, t])), invalid = new Set(diagnostics.map(d => d.nodeId).filter(Boolean));
    svg.replaceChildren();
    def.connections.forEach((c, i) => {
      const from = endpoint(c.from), to = endpoint(c.to), a = def.nodes.find(n => n.id === from?.node), b = def.nodes.find(n => n.id === to?.node);
      if (!a || !b || !types[a.type] || !types[b.type]) return;
      const p = portPosition(a, types[a.type], from.port, true), q = portPosition(b, types[b.type], to.port, false);
      const edge = fSvg("path", { d: `M${p.x},${p.y} C${p.x + 60},${p.y} ${q.x - 60},${q.y} ${q.x},${q.y}`, class: "edge" + (selectedEdge === i ? " selected" : ""), tabindex: "0", "aria-label": `Conexión ${c.from} → ${c.to}` });
      edge.addEventListener("click", () => { selectedEdge = i; selected = null; render(); });
      edge.addEventListener("keydown", (e) => { if (e.key === "Delete" || e.key === "Backspace") { def.connections.splice(i, 1); selectedEdge = null; render(); } });
      svg.append(edge);
    });
    for (const n of def.nodes) {
      const type = types[n.type]; if (!type) continue;
      const g = fSvg("g", { class: "node" + (selected === n.id ? " selected" : "") + (invalid.has(n.id) ? " invalid" : ""), tabindex: "0", "data-node": n.id,
        transform: `translate(${n.ui?.x ?? 20},${n.ui?.y ?? 20})`, role: "button", "aria-label": `${type.title} ${n.id}${n.id === def.root ? " (raíz)" : ""}${invalid.has(n.id) ? ", con errores" : ""}` });
      g.append(fSvg("rect", { width: NODE_W, height: NODE_H, rx: 8 }));
      const title = fSvg("text", { x: 10, y: 22 }); title.textContent = `${n.id === def.root ? "◆ " : ""}${type.title}`; g.append(title);
      const sub = fSvg("text", { x: 10, y: 42 }); sub.textContent = n.id; g.append(sub);
      type.inputs.forEach((p, i) => { const c = fSvg("circle", { cx: 0, cy: (NODE_H / (type.inputs.length + 1)) * (i + 1), r: 7, class: "port" }); c.append(fSvg("title")); c.firstChild.textContent = `entrada ${p.name} (${p.type})`;
        c.addEventListener("click", (e) => { e.stopPropagation(); if (armed) { def.connections.push({ from: armed, to: `${n.id}.${p.name}` }); armed = null; render(); } }); g.append(c); });
      type.outputs.forEach((p, i) => { const c = fSvg("circle", { cx: NODE_W, cy: (NODE_H / (type.outputs.length + 1)) * (i + 1), r: 7, class: "port" + (armed === `${n.id}.${p.name}` ? " armed" : "") }); c.append(fSvg("title")); c.firstChild.textContent = `salida ${p.name} (${p.type}): pulsa y luego una entrada`;
        c.addEventListener("click", (e) => { e.stopPropagation(); armed = `${n.id}.${p.name}`; render(); say(`Conectando desde ${armed}: pulsa una entrada (Esc cancela).`); }); g.append(c); });
      let drag = null;
      g.addEventListener("pointerdown", (e) => { if (e.target.classList?.contains("port")) return; selected = n.id; selectedEdge = null; const pt = toSvg(e); drag = { dx: pt.x - (n.ui?.x ?? 0), dy: pt.y - (n.ui?.y ?? 0) }; g.setPointerCapture(e.pointerId); });
      g.addEventListener("pointermove", (e) => { if (!drag) return; const pt = toSvg(e); n.ui = { x: clamp(pt.x - drag.dx), y: clamp(pt.y - drag.dy) }; g.setAttribute("transform", `translate(${n.ui.x},${n.ui.y})`); });
      g.addEventListener("pointerup", () => { if (drag) { drag = null; render(); svg.querySelector(`[data-node="${CSS.escape(n.id)}"]`)?.focus(); } });
      g.addEventListener("keydown", (e) => {
        const step = e.shiftKey ? 40 : 10, moves = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] };
        if (moves[e.key]) { e.preventDefault(); n.ui = { x: clamp((n.ui?.x ?? 0) + moves[e.key][0]), y: clamp((n.ui?.y ?? 0) + moves[e.key][1]) }; selected = n.id; render(); svg.querySelector(`[data-node="${CSS.escape(n.id)}"]`)?.focus(); }
        else if (e.key === "Enter" || e.key === " ") { e.preventDefault(); selected = n.id; render(); sidePanel.querySelector("input,select")?.focus(); }
        else if (e.key === "Delete") { removeNode(n.id); }
        else if (e.key === "Escape") { armed = null; render(); }
      });
      svg.append(g);
    }
    renderSide();
    renderToolbar();
  }
  const clamp = (v) => Math.max(0, Math.min(4000, Math.round(v)));
  function toSvg(e) { const p = svg.createSVGPoint(); p.x = e.clientX; p.y = e.clientY; return p.matrixTransform(svg.getScreenCTM().inverse()); }
  function removeNode(id) { def.nodes = def.nodes.filter(n => n.id !== id); def.connections = def.connections.filter(c => endpoint(c.from)?.node !== id && endpoint(c.to)?.node !== id); selected = null; render(); }

  function renderToolbar() {
    palette.replaceChildren(fEl("span", "Añadir: ", "compact"));
    for (const t of registry.types) {
      const b = fButton(t.title); b.title = t.description;
      b.addEventListener("click", () => {
        let i = 1; while (def.nodes.some(n => n.id === `${t.type}-${i}`)) i++;
        def.nodes.push({ id: `${t.type}-${i}`, type: t.type, params: defaultParams(t.params, registry.definitions), ui: { x: 40 + 30 * (def.nodes.length % 10), y: 300 } });
        selected = `${t.type}-${i}`; render();
      });
      palette.append(b);
    }
    toolbar.replaceChildren();
    const save = fButton("Guardar borrador", "primary"), publish = fButton("Publicar"), check = fButton("Validar en servidor");
    publish.disabled = diagnostics.length > 0;
    save.addEventListener("click", async () => {
      save.disabled = true; const r = await fRequest(`/api/flows/${flow.id}/update`, { expectedRevision: flow.revision, definition: def }); save.disabled = false;
      if (r.status !== 200) { say(r.message, true); return; }
      flow = r.value; say(r.value.diagnostics.length ? `Borrador guardado con ${r.value.diagnostics.length} diagnósticos; no se puede publicar así.` : "Borrador guardado."); void loadList(); render();
    });
    check.addEventListener("click", async () => { const r = await fRequest("/api/flows/validate", { definition: def }); diagnostics = r.value.diagnostics ?? []; renderDiagnostics(); say(diagnostics.length ? "El servidor encontró errores." : "El servidor no encontró errores."); });
    publish.addEventListener("click", async () => {
      const r = await fRequest(`/api/flows/${flow.id}/publish`, { expectedRevision: flow.revision });
      if (r.status !== 200) { diagnostics = r.value.detail?.diagnostics ?? diagnostics; renderDiagnostics(); say(r.message, true); return; }
      flow = r.value; say(`Publicada la versión ${r.value.published}.`); void loadList(); render();
    });
    toolbar.append(save, check, publish);
  }

  function renderSide() {
    sidePanel.replaceChildren(fEl("h2", "Detalle"));
    const rootSelect = document.createElement("select");
    for (const n of def.nodes) { const o = fEl("option", n.id); o.value = n.id; o.selected = n.id === def.root; rootSelect.append(o); }
    rootSelect.addEventListener("change", () => { def.root = rootSelect.value; render(); });
    const rootLabel = fEl("label", "Raíz "); rootLabel.append(rootSelect); sidePanel.append(rootLabel);
    const node = def.nodes.find(n => n.id === selected);
    if (node) {
      const type = registry.types.find(t => t.type === node.type);
      sidePanel.append(fEl("h3", `${type.title} · ${node.id}`), fEl("p", type.description, "compact muted"));
      sidePanel.append(schemaForm(type.params, node.params ?? {}, registry.definitions, (v, rerender) => { node.params = v; if (rerender) render(); else revalidate(); }, "Parámetros"));
      const remove = fButton("Borrar nodo"); remove.addEventListener("click", () => removeNode(node.id)); sidePanel.append(remove);
    } else if (selectedEdge !== null && def.connections[selectedEdge]) {
      const c = def.connections[selectedEdge], remove = fButton("Borrar conexión");
      remove.addEventListener("click", () => { def.connections.splice(selectedEdge, 1); selectedEdge = null; render(); });
      sidePanel.append(fEl("p", `${c.from} → ${c.to}`), remove);
    }
    const json = document.createElement("textarea"); json.className = "flows-json"; json.value = JSON.stringify(def, null, 2); json.setAttribute("aria-label", "Definición JSON inspeccionable");
    const apply = fButton("Aplicar JSON");
    apply.addEventListener("click", () => { try { def = JSON.parse(json.value); def.nodes ??= []; def.connections ??= []; selected = null; selectedEdge = null; render(); say("JSON aplicado al borrador local."); } catch (e) { say("JSON inválido: " + e.message, true); } });
    sidePanel.append(fEl("h3", "Representación"), json, apply);
    renderTester();
  }

  function renderTester() {
    const box = fEl("div"); box.append(fEl("h3", "Probar"));
    const q = document.createElement("textarea"); q.rows = 2; q.maxLength = 2048; q.setAttribute("aria-label", "Pregunta de prueba");
    const draft = document.createElement("input"); draft.type = "checkbox"; draft.checked = true; const dl = fEl("label", " Probar el borrador guardado"); dl.prepend(draft);
    const go = fButton("Iniciar prueba", "primary"), cancel = fButton("Cancelar"), reconnect = fButton("Reconectar"); cancel.disabled = true; reconnect.hidden = true;
    const state = fEl("p", "", "compact"), events = fEl("ol", null, "flows-events"), feedback = fEl("div"), result = fEl("div", null, "flows-result");
    state.setAttribute("aria-live", "polite");
    box.append(q, dl, go, cancel, reconnect, state, feedback, events, result); sidePanel.append(box);
    let run = null, seen = [];
    const show = (e) => { seen.push(e); events.append(fEl("li", flowEventLine(e))); if (e.kind === "feedback-requested") renderFeedback(e.data); if (["feedback-received", "feedback-expired"].includes(e.kind) || flowTerminalEvents.includes(e.kind)) feedback.replaceChildren(); };
    function renderFeedback(p) {
      feedback.replaceChildren(fEl("p", `El flujo pide: ${p.prompt} (caduca ${new Date(p.expiresUtc).toLocaleTimeString()})`, "badge warning"));
      let control;
      if (p.kind === "texto") { control = document.createElement("input"); control.maxLength = 500; }
      else { control = document.createElement("select"); for (const o of p.options) { const opt = fEl("option", o); opt.value = o; control.append(opt); } }
      const send = fButton("Enviar dato", "primary");
      send.addEventListener("click", async () => {
        const problem = feedbackProblem(p, control.value); if (problem) { say(problem, true); return; }
        send.disabled = true; const r = await fRequest(`/api/flows/runs/${run.id}/feedback`, { feedbackId: p.feedbackId, value: control.value });
        if (r.status !== 200) { say(r.message, true); send.disabled = r.status !== 400; return; }
        say(r.value.notice);
      });
      control.setAttribute("aria-label", p.prompt); feedback.append(control, send); control.focus();
    }
    async function follow() {
      reconnect.hidden = true; const after = seen.length ? seen[seen.length - 1].seq : 0;
      try {
        const r = await fetch(`/api/flows/runs/${run.id}/events?after=${after}`, { cache: "no-store" });
        if (!r.ok) throw new Error(String(r.status));
        const reader = r.body.getReader(), decoder = new TextDecoder(); let buffer = "";
        for (;;) { const { value, done } = await reader.read(); if (done) break; buffer += decoder.decode(value, { stream: true }); const s = splitNdjson(buffer); buffer = s.rest; s.events.forEach(show); }
      } catch { /* se trata abajo como corte */ }
      const outcome = streamOutcome(seen);
      if (outcome.finished) { cancel.disabled = true; go.disabled = false; const s = await fRequest(`/api/flows/runs/${run.id}`); state.textContent = `Intento ${s.value.attempt} · ${flowStateLabel(s.value.state)}: ${outcome.message}`; renderResult(s.value.result); return; }
      const s = await fRequest(`/api/flows/runs/${run.id}`);
      state.textContent = `${outcome.message} Estado en el servidor: ${s.status === 200 ? flowStateLabel(s.value.state) : "desconocido"} (intento ${run.attempt}, ejecución ${run.id}).`;
      reconnect.hidden = false; reconnect.focus();
    }
    function renderResult(r) {
      result.replaceChildren(); if (!r) return;
      result.append(fEl("h4", r.status === "InsufficientEvidence" ? "Sin evidencias suficientes" : "Respuesta"), fEl("pre", r.text), fEl("p", r.notice, "compact muted"));
    }
    reconnect.addEventListener("click", () => void follow());
    cancel.addEventListener("click", async () => { cancel.disabled = true; state.textContent = "Cancelación solicitada…"; const r = await fRequest(`/api/flows/runs/${run.id}/cancel`, {}); state.textContent = r.value.notice ?? r.message; });
    go.addEventListener("click", async () => {
      go.disabled = true; seen = []; events.replaceChildren(); result.replaceChildren(); feedback.replaceChildren();
      const requestId = (crypto.randomUUID?.() ?? String(Date.now()) + Math.random().toString(16).slice(2)).replace(/[^a-zA-Z0-9-]/g, "");
      const r = await fRequest(`/api/flows/${flow.id}/runs`, { requestId, question: q.value, draft: draft.checked });
      if (r.status !== 200) { go.disabled = false; state.textContent = r.value.detail?.diagnostics?.map(d => `${d.path}: ${d.message}`).join(" · ") || r.message; return; }
      run = r.value.run; cancel.disabled = false; state.textContent = `Intento ${run.attempt} · ejecución ${run.id}`;
      await follow();
    });
  }

  await loadList();
  if (flows[0]) open(flows[0]);
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("flows-root")) void startFlows(document.getElementById("flows-root"));
if (typeof module !== "undefined") module.exports = { validateSchemaValue, validateFlow, defaultParams, streamOutcome, splitNdjson, feedbackProblem, endpoint, flowStateLabel, flowEventLine };
