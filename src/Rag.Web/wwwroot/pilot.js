"use strict";
// F6-H2/H3: operación del piloto. La pantalla no decide nada: muestra lo que mide el servidor, registra lo que acuerdan las personas
// y deja visible por qué la promoción está bloqueada. «Sin bloqueos observados» nunca se presenta como aceptación.
function pEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
async function pRequest(path, body) {
  let r;
  try { r = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }); }
  catch { return { status: 0, value: {}, message: "No se sabe si la operación llegó al servidor; recarga antes de repetirla." }; }
  const value = await r.json().catch(() => ({}));
  return { status: r.status, value, message: r.ok ? "" : (typeof classifyOutcome === "function" ? classifyOutcome(r.status, value).message : value.error) };
}
const pilotStateText = { correcto: "Correcto", ausente: "Ausente", incompatible: "Incompatible", bloqueado: "Bloqueado" };
/** Texto de una fila de medición: objetivo, medida, muestra y resultado; nada pendiente se muestra como cumplido. */
function measurementText(m) {
  const objective = m.objective === null || m.objective === undefined ? "sin objetivo" : `objetivo ${m.objective} ${m.unit}`;
  const measured = m.measured === null || m.measured === undefined ? "sin medición" : `medido ${m.measured} ${m.unit}`;
  return `${m.name}: ${measured}; ${objective}; muestra ${m.sample} → ${m.outcome}`;
}
/** Valores del formulario de objetivos: vacío = pendiente (null), nunca cero. */
function objectivesFromForm(v) {
  const n = (x) => x === "" || x === null || x === undefined ? null : Number(x);
  return { rpoMinutes: n(v.rpo), rtoMinutes: n(v.rto), queryP95Ms: n(v.p95), maxStateMegabytes: n(v.capacity), owner: v.owner, users: v.users,
    backupDirectory: v.backups || null, agreedBy: v.agreedBy };
}
function gateLabel(decision) { return decision === "bloqueado" ? "Promoción bloqueada" : "Sin bloqueos observados (no es una aceptación)"; }

function field(label, control) { const l = pEl("label", label + " "); l.append(control); return l; }
function textInput(value, attrs) { const i = document.createElement("input"); i.type = attrs?.type ?? "text"; i.value = value ?? ""; Object.assign(i, attrs ?? {}); return i; }
function pButton(text, cls) { const b = pEl("button", text, cls ?? "secondary"); b.type = "button"; return b; }

async function startPilot(root) {
  const status = pEl("p", "", "compact"); status.setAttribute("role", "status"); root.append(status);
  // Each request owns its origin. A later user focus movement always wins over a response.
  let focusEpoch = 0;
  document.addEventListener("focusin", () => { focusEpoch++; });
  status.tabIndex = -1; status.setAttribute("aria-atomic", "true");
  const feedback = name => {
    const p = pEl("p", "", "compact"); p.setAttribute("role", "status"); p.setAttribute("aria-atomic", "true");
    p.setAttribute("aria-label", "Estado de " + name); p.tabIndex = -1; return p;
  };
  const say = (text, warn, action, output = status) => {
    output.textContent = text; output.className = warn ? "badge warning" : "compact";
    if (!action?.ownedFocus || action.focusEpoch !== focusEpoch) return;
    if (warn && action.button.isConnected && !action.button.disabled) action.button.focus();
    else if (output.isConnected) output.focus();
  };
  async function perform(button, output, label, route, body, success = () => {}, notice = "Operación registrada.") {
    if (button.disabled) return;
    const action = { button, focusEpoch, ownedFocus: document.activeElement === button };
    button.disabled = true;
    const result = await pRequest(route, body); button.disabled = false;
    if (result.status !== 200) { say(label + ": " + result.message, true, action, output); return; }
    const draftNotice = success(result.value) || "";
    say(label + ": " + (result.value.notice || notice) + draftNotice, false, action, output);
    await refresh();
  }
  let objectivesUI, incidentsUI, walkthroughUI;
  let objectivesRead = 0, incidentsRead = 0, walkthroughRead = 0;
  const panels = Object.fromEntries(["gate", "health", "measure", "objectives", "incidents", "walkthroughs", "retention", "export"].map(k => [k, pEl("section", null, "panel")]));
  root.append(...Object.values(panels));

  async function gate() {
    const r = await pRequest("/api/admin/pilot/gate"); panels.gate.replaceChildren(pEl("h2", "Puerta de promoción"));
    if (r.status !== 200) { panels.gate.append(pEl("p", r.message, "badge warning")); return false; }
    panels.gate.append(pEl("p", gateLabel(r.value.decision), r.value.decision === "bloqueado" ? "badge warning" : "compact"), pEl("p", r.value.notice, "compact muted"));
    const ul = pEl("ul", null, "compact");
    for (const i of r.value.items) ul.append(pEl("li", `${i.outcome === "bloquea" ? "Bloquea" : "Correcto"} · ${i.check}: ${i.detail}`, i.outcome === "bloquea" ? "badge warning" : null));
    panels.gate.append(ul); return true;
  }
  async function health() {
    const r = await pRequest("/api/admin/pilot/status"); panels.health.replaceChildren(pEl("h2", "Salud y versiones"));
    if (r.status !== 200) { panels.health.append(pEl("p", r.message, "badge warning")); return; }
    const v = r.value.versions;
    panels.health.append(pEl("p", `Aplicación ${v.application} · ${v.runtime} · ${v.os}`, "compact muted"), pEl("p", `Responsable: ${r.value.owner}`, "compact"));
    const ul = pEl("ul", null, "compact");
    for (const c of r.value.components) ul.append(pEl("li", `${pilotStateText[c.state] ?? c.state} · ${c.name}: ${c.detail}${c.state === "correcto" ? "" : ` Recuperación: ${c.recovery}`}`, c.state === "correcto" ? null : "badge warning"));
    panels.health.append(ul, pEl("p", r.value.blockedJobs.length ? `${r.value.blockedJobs.length} trabajos bloqueados o fallidos.` : "Sin trabajos bloqueados.", "compact"), pEl("p", r.value.notice, "compact muted"));
  }
  async function measure() {
    const r = await pRequest("/api/admin/pilot/measurements"); panels.measure.replaceChildren(pEl("h2", "Mediciones"));
    if (r.status !== 200) { panels.measure.append(pEl("p", r.message, "badge warning")); return; }
    const ul = pEl("ul", null, "compact");
    for (const m of r.value.rows) { const li = pEl("li", measurementText(m), m.outcome === "cumple" ? null : "badge warning"); li.append(pEl("span", " " + m.detail, "muted")); ul.append(li); }
    panels.measure.append(ul, pEl("p", r.value.notice, "compact muted"));
  }
  function objectiveValues(o) {
    return { rpo: o.rpoMinutes, rto: o.rtoMinutes, p95: o.queryP95Ms, capacity: o.maxStateMegabytes,
      owner: o.owner, users: o.users, backups: o.backupDirectory, agreedBy: o.agreedBy };
  }
  function updateObjectives(o, submitted) {
    const values = objectiveValues(o), ui = objectivesUI;
    for (const [key, input] of Object.entries(ui.f)) {
      const next = String(values[key] ?? ""), expected = submitted ? submitted[key] : ui.saved[key];
      if (input.value === expected && document.activeElement !== input) input.value = next;
      ui.saved[key] = next;
    }
  }
  async function objectives() {
    const version = ++objectivesRead, r = await pRequest("/api/admin/pilot/objectives");
    if (version !== objectivesRead) return;
    if (r.status !== 200) {
      if (objectivesUI) { objectivesUI.load.hidden = false; objectivesUI.load.textContent = r.message; }
      else panels.objectives.replaceChildren(pEl("h2", "Objetivos acordados"), pEl("p", r.message, "badge warning"));
      return;
    }
    const o = r.value.objectives ?? {};
    if (objectivesUI) { objectivesUI.load.textContent = ""; objectivesUI.load.hidden = true; if (!objectivesUI.save.disabled) updateObjectives(o); return; }
    panels.objectives.replaceChildren(pEl("h2", "Objetivos acordados"), pEl("p", "Deja vacío lo que no se haya acordado: queda pendiente. El servidor no propone cifras.", "compact"));
    const form = pEl("form", null, "studio-form");
    const f = { rpo: textInput(o.rpoMinutes, { type: "number", min: 1 }), rto: textInput(o.rtoMinutes, { type: "number", min: 1 }), p95: textInput(o.queryP95Ms, { type: "number", min: 1 }),
      capacity: textInput(o.maxStateMegabytes, { type: "number", min: 1 }), owner: textInput(o.owner, { maxLength: 120 }), users: textInput(o.users, { maxLength: 500 }),
      backups: textInput(o.backupDirectory, { maxLength: 260 }), agreedBy: textInput(o.agreedBy, { maxLength: 120 }) };
    form.append(field("RPO máximo (minutos)", f.rpo), field("Restauración máxima (minutos)", f.rto), field("Latencia p95 de consulta (ms)", f.p95), field("Capacidad máxima del estado (MiB)", f.capacity),
      field("Responsable de operación", f.owner), field("Usuarios del piloto", f.users), field("Carpeta de respaldos (ruta absoluta)", f.backups), field("Acordado por", f.agreedBy));
    const save = pButton("Guardar objetivos", "primary"), output = feedback("objetivos"), load = pEl("p", "", "badge warning");
    load.hidden = true;
    objectivesUI = { f, save, load, saved: Object.fromEntries(Object.entries(f).map(([k, i]) => [k, i.value])) };
    save.addEventListener("click", () => {
      const submitted = Object.fromEntries(Object.entries(f).map(([k, i]) => [k, i.value]));
      ++objectivesRead; // Older reads cannot overwrite this request's result or the user's draft.
      void perform(save, output, "Objetivos", "/api/admin/pilot/objectives", objectivesFromForm(submitted), value => {
        const changed = Object.entries(f).some(([k, i]) => i.value !== submitted[k]);
        ++objectivesRead; updateObjectives(value.objectives, submitted);
        return changed ? " Hay cambios posteriores sin guardar." : "";
      });
    });
    panels.objectives.append(form, save, output, load);
  }
  function renderIncidents(items) {
    const ui = incidentsUI, visible = new Set();
    for (const i of items) {
      visible.add(i.id); let row = ui.cards.get(i.id);
      if (!row) {
        row = { card: pEl("article", null, "code-card"), text: pEl("p"), resolution: pEl("p", "", "compact muted"), actions: pEl("div") };
        row.card.append(row.text, row.resolution, row.actions); ui.cards.set(i.id, row); ui.list.append(row.card);
      }
      row.text.textContent = `${i.kind} · ${i.state} · ${new Date(i.reportedUtc).toLocaleString()} · ${i.description}`;
      row.resolution.textContent = i.resolution ? "Resolución: " + i.resolution : "";
      if (row.state === i.state) continue;
      row.state = i.state; row.actions.replaceChildren();
      if (i.state !== "abierto") continue;
      const close = pButton("Cerrar.");
      close.addEventListener("click", () => {
        const resolution = document.createElement("textarea"); resolution.maxLength = 1000; resolution.rows = 2;
        const ok = pButton("Cerrar con esta resolución", "primary"), cancel = pButton("Cancelar"), box = pEl("div");
        cancel.addEventListener("click", () => { box.remove(); close.disabled = false; close.focus(); });
        ok.addEventListener("click", () => { void perform(ok, ui.output, "Incidentes", `/api/admin/pilot/incidents/${i.id}/close`, { resolution: resolution.value }, () => {}, "Incidente cerrado."); });
        box.append(field("Resolución y cómo se verificó", resolution), ok, cancel); row.actions.append(box); close.disabled = true; resolution.focus();
      });
      row.actions.append(close);
    }
    for (const [id, row] of ui.cards) if (!visible.has(id)) { row.card.remove(); ui.cards.delete(id); }
  }
  async function incidents() {
    const version = ++incidentsRead, r = await pRequest("/api/admin/pilot/incidents");
    if (version !== incidentsRead) return;
    if (r.status !== 200) {
      if (incidentsUI) { incidentsUI.load.hidden = false; incidentsUI.load.textContent = r.message; }
      else panels.incidents.replaceChildren(pEl("h2", "Incidentes"), pEl("p", r.message, "badge warning"));
      return;
    }
    if (!incidentsUI) {
      panels.incidents.replaceChildren(pEl("h2", "Incidentes"));
      const kind = document.createElement("select");
      for (const k of r.value.kinds) { const o = pEl("option", { fuga: "Fuga de datos", "mezcla-sesiones": "Mezcla de sesiones", otro: "Otro" }[k] ?? k); o.value = k; kind.append(o); }
      const description = document.createElement("textarea"); description.maxLength = 1000; description.rows = 2;
      const report = pButton("Registrar incidente", "primary"), output = feedback("incidentes"), load = pEl("p", "", "badge warning"), list = pEl("div");
      report.addEventListener("click", () => {
        const submitted = description.value;
        void perform(report, output, "Incidentes", "/api/admin/pilot/incidents", { kind: kind.value, description: submitted }, () => {
          if (description.value === submitted) description.value = "";
          else return " El texto nuevo queda pendiente de registrar.";
        });
      });
      load.hidden = true;
    incidentsUI = { output, load, list, cards: new Map() };
      panels.incidents.append(field("Tipo", kind), field("Qué se observó", description), report, output, load, list);
    }
    incidentsUI.load.textContent = ""; incidentsUI.load.hidden = true; renderIncidents(r.value.items);
  }
  async function walkthroughs() {
    const version = ++walkthroughRead, r = await pRequest("/api/admin/pilot/walkthroughs");
    if (version !== walkthroughRead) return;
    if (r.status !== 200) {
      if (walkthroughUI) { walkthroughUI.load.hidden = false; walkthroughUI.load.textContent = r.message; }
      else panels.walkthroughs.replaceChildren(pEl("h2", "Recorridos de accesibilidad por rol"), pEl("p", r.message, "badge warning"));
      return;
    }
    if (!walkthroughUI) {
      panels.walkthroughs.replaceChildren(pEl("h2", "Recorridos de accesibilidad por rol"), pEl("p", "Registra un recorrido real: completar la tarea solo con teclado, en pantalla reducida y pasando por un error y una cancelación.", "compact"));
      const role = document.createElement("select"); for (const k of r.value.roles) { const o = pEl("option", k === "lector" ? "Lector" : "Administrador"); o.value = k; role.append(o); }
      const page = textInput("/", { maxLength: 120 });
      const check = label => { const c = textInput("", { type: "checkbox" }); return [c, field(label, c)]; };
      const [kb, kbl] = check("Completado solo con teclado"), [sm, sml] = check("Completado en pantalla reducida"), [er, erl] = check("Errores y cancelación comprensibles");
      const notes = document.createElement("textarea"); notes.maxLength = 1000; notes.rows = 2;
      const save = pButton("Registrar recorrido", "primary"), output = feedback("recorridos"), load = pEl("p", "", "badge warning"), list = pEl("ul", null, "compact");
      save.addEventListener("click", () => {
        const submitted = notes.value;
        void perform(save, output, "Recorridos", "/api/admin/pilot/walkthroughs", { role: role.value, page: page.value, keyboard: kb.checked, smallScreen: sm.checked, errorsAndCancel: er.checked, notes: submitted || null }, () => {
          if (notes.value === submitted) notes.value = "";
          else return " Las notas posteriores quedan pendientes de registrar.";
        }, "Recorrido registrado.");
      });
      load.hidden = true;
    walkthroughUI = { load, list };
      panels.walkthroughs.append(field("Rol", role), field("Página", page), kbl, sml, erl, field("Notas", notes), save, output, load, list);
    }
    walkthroughUI.load.textContent = ""; walkthroughUI.load.hidden = true;
    walkthroughUI.list.replaceChildren(...r.value.items.map(w => pEl("li", `${w.role} · ${w.page} · teclado ${w.keyboard ? "sí" : "no"} · pantalla reducida ${w.smallScreen ? "sí" : "no"} · errores y cancelación ${w.errorsAndCancel ? "sí" : "no"}${w.notes ? " · " + w.notes : ""}`)));
  }
  async function retention() {
    const r = await pRequest("/api/admin/retention"); panels.retention.replaceChildren(pEl("h2", "Retención por almacén"));
    if (r.status !== 200) { panels.retention.append(pEl("p", r.message, "badge warning")); return; }
    panels.retention.append(pEl("p", `Política: ${r.value.policy}. ${r.value.notice}`, "compact"));
    for (const s of r.value.stores) {
      const card = pEl("article", null, "code-card");
      card.append(pEl("h3", s.label), pEl("p", `Retención: ${s.retention} · Propietario: ${s.owner} · Acceso: ${s.access}`, "compact"),
        pEl("p", `Borrado: ${s.deletion} · Restauración: ${s.restoration}`, "compact"), pEl("p", `Qué permanece: ${s.remains}`, "compact muted"),
        pEl("p", `${s.location}${s.files ? ` · ${s.files} archivos, ${s.bytes} bytes` : ""}`, "compact muted"));
      panels.retention.append(card);
    }
  }
  function exportLinks() {
    if (panels.export.childNodes.length) return; // Static links must not lose focus during a background refresh.
    panels.export.replaceChildren(pEl("h2", "Exportar registros"), pEl("p", "Páginas de hasta 1000 registros redactados. La cabecera X-Activity-Next da el cursor de la siguiente página. La copia descargada queda bajo tu custodia.", "compact"));
    for (const [format, label] of [["ndjson", "Descargar NDJSON"], ["csv", "Descargar CSV"]]) { const a = pEl("a", label, "button secondary"); a.href = `/api/admin/activity/export?format=${format}`; panels.export.append(a, " "); }
  }
  async function refresh() { if (await gate()) await Promise.all([health(), measure(), objectives(), incidents(), walkthroughs(), retention()]); exportLinks(); }
  await refresh();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("pilot-root")) void startPilot(document.getElementById("pilot-root"));
if (typeof module !== "undefined") module.exports = { measurementText, objectivesFromForm, gateLabel };
