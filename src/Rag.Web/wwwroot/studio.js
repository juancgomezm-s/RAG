"use strict";
// F5 UX-H5/H6: agentes (UX-006, UX-023) y experiencias internas (UX-025, UX-026, UX-027). La UI no decide nada: el servidor valida
// capacidades, revisiones y efectos; aquí solo se presentan y se piden confirmaciones.
function studioEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
async function studioRequest(path, body) {
  let response;
  try {
    response = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  } catch { return { status: 0, value: {}, message: "No se sabe si la operación llegó al servidor. Recarga antes de repetirla." }; }
  const value = await response.json().catch(() => ({}));
  const outcome = typeof classifyOutcome === "function" ? classifyOutcome(response.status, value) : { message: value.error ?? "" };
  return { status: response.status, value, message: response.ok ? "" : outcome.message };
}

const studioRoles = [["planning", "Planificación"], ["execution", "Ejecución"], ["reformulation", "Reformulación"], ["summary", "Resumen"]];

/** Opciones de un papel o modo con su disponibilidad real, tal como las declara el servidor. */
function capabilityOptions(capabilities, role) {
  return (capabilities ?? []).filter(c => c.role === role).map(c => ({ value: c.value, label: capabilityValueLabel(c.value), available: c.available, detail: c.detail }));
}
/** Nombres legibles de papeles y valores; el valor técnico sigue siendo el que se envía al servidor. */
const studioRoleText = { source: "Fuente", mode: "Modo", planning: "Planificación", execution: "Ejecución", reformulation: "Reformulación", summary: "Resumen" };
const studioValueText = { lexical: "Por palabras", hybrid: "Híbrido (palabras y embeddings)", answer: "Respuesta generada", ninguno: "Ninguno", generacion: "Modelo de generación" };
function capabilityValueLabel(value) { return studioValueText[value] ?? value; }
function capabilityNote(c) { return `${studioRoleText[c.role] ?? c.role} · ${capabilityValueLabel(c.value)}: ${c.detail}`; }
/** Publicar solo tiene sentido con un borrador válido y distinto de lo publicado. */
function canPublish(item) { return !(item.diagnostics ?? []).length && item.state !== "Retired" && !(item.published && item.draftChanged === false) && !(item.state === "Published" && item.draftChanged === false); }
/** Convierte los valores del formulario en la configuración del agente; los límites vacíos quedan sin fijar. */
function agentConfigFromForm(values) {
  const number = (v) => v === "" || v === null || v === undefined ? null : Number(v);
  return {
    mode: values.mode, topK: number(values.topK), maxResources: number(values.maxResources), minCosine: number(values.minCosine),
    neighborRadius: number(values.neighborRadius), sources: values.source ? [values.source] : [],
    roles: { planning: values.planning || "ninguno", execution: values.execution || "ninguno", reformulation: values.reformulation || "ninguno", summary: values.summary || "ninguno" }
  };
}
function diagnosticText(d) { return `${d.path}: ${d.message}`; }
/** Texto de la confirmación de borrado: efectos concretos antes de aceptar. */
function deleteConfirmText(preview) {
  const e = preview.effects ?? {};
  const uses = (e.experiences ?? []).length ? `Se retirarán estas experiencias: ${e.experiences.join(", ")}.` : "Ninguna experiencia lo usa.";
  return `Eliminar «${preview.agent?.name}» y sus ${e.versions ?? 0} versiones. ${uses} ${e.notice ?? ""}`.trim();
}
/** Resumen legible de lo usado en una ejecución. */
function executionSummary(x) {
  if (!x) return "";
  const models = [x.models?.embeddings ? `embeddings ${x.models.embeddings}` : null, x.models?.generation ? `generación ${x.models.generation}` : null].filter(Boolean).join(", ") || "ningún modelo";
  const l = x.limits ?? {};
  return `Agente ${x.agentName} v${x.version} · modo ${capabilityValueLabel(x.mode)} · fuentes ${(x.sources ?? []).map(s => s.space).join(", ")} · ${models} · ` +
    `límites: ${l.topK} pasajes, ${l.maxResources} recursos${l.minCosine !== null && l.minCosine !== undefined ? `, coseno ≥ ${l.minCosine}` : ""}, vecinos ${l.neighborRadius} (${l.origin})`;
}

function labeled(label, control) { const l = studioEl("label", label + " "); l.append(control); return l; }
function select(options, value) {
  const s = document.createElement("select");
  for (const o of options) {
    const opt = studioEl("option", o.available === false ? `${o.label ?? o.value} — no disponible` : (o.label ?? o.value));
    opt.value = o.value; opt.disabled = o.available === false; if (o.detail) opt.title = o.detail; if (o.value === value) opt.selected = true; s.append(opt);
  }
  return s;
}
function input(type, value, attrs) { const i = document.createElement("input"); i.type = type; i.value = value ?? ""; Object.assign(i, attrs ?? {}); return i; }
function button(text, cls) { const b = studioEl("button", text, cls ?? "secondary"); b.type = "button"; return b; }

async function startStudio(root) {
  const status = studioEl("p", "", "compact"); status.setAttribute("role", "status"); root.append(status);
  // UX-043: el botón pulsado se deshabilita y la lista se redibuja; el foco vuelve al botón ante un error o al estado ante un éxito.
  let lastAction = null; root.addEventListener("click", e => { const b = e.target.closest?.("button"); if (b) lastAction = b; });
  status.tabIndex = -1;
  const say = (text, warn) => {
    status.textContent = text; status.className = warn ? "badge warning" : "compact";
    if (warn && lastAction?.isConnected && !lastAction.disabled) lastAction.focus(); else status.focus();
  };
  const agentsPanel = studioEl("section", null, "panel"), expPanel = studioEl("section", null, "panel");
  agentsPanel.append(studioEl("h2", "Agentes")); expPanel.append(studioEl("h2", "Experiencias"));
  root.append(agentsPanel, expPanel);
  let agents = { items: [], capabilities: [] }, experiences = { items: [] };

  async function load() {
    const a = await studioRequest("/api/agents"), e = await studioRequest("/api/experiences");
    if (a.status !== 200) { say(a.message || "No se pudieron leer los agentes.", true); return; }
    agents = a.value; experiences = e.status === 200 ? e.value : { items: [] };
    renderAgents(); renderExperiences();
  }

  function agentForm(agent) {
    const caps = agents.capabilities ?? [], d = agent?.draft ?? {};
    const form = studioEl("form", null, "studio-form");
    const name = input("text", agent?.name, { required: true, maxLength: 80 }), description = input("text", agent?.description, { maxLength: 500 });
    const source = select(capabilityOptions(caps, "source"), (d.sources ?? [])[0]);
    const mode = select(capabilityOptions(caps, "mode"), d.mode ?? "lexical");
    const topK = input("number", d.topK, { min: 1, max: 20 }), maxResources = input("number", d.maxResources, { min: 1, max: 10 });
    const minCosine = input("number", d.minCosine, { min: 0, max: 1, step: 0.01 }), neighborRadius = input("number", d.neighborRadius, { min: 0, max: 3 });
    const roles = Object.fromEntries(studioRoles.map(([key]) => [key, select(capabilityOptions(caps, key), d.roles?.[key] ?? "ninguno")]));
    const notes = studioEl("ul", null, "compact");
    const refreshNotes = () => {
      notes.replaceChildren();
      for (const c of caps.filter(c => !c.available)) notes.append(studioEl("li", capabilityNote(c), "muted"));
    };
    refreshNotes();
    form.append(labeled("Nombre", name), labeled("Descripción", description), labeled("Fuente", source), labeled("Modo", mode),
      studioEl("p", "Límites (vacío = fijos del servidor):", "compact"), labeled("Pasajes", topK), labeled("Recursos", maxResources), labeled("Coseno mínimo", minCosine), labeled("Vecinos", neighborRadius),
      ...studioRoles.map(([key, label]) => labeled(label, roles[key])), studioEl("p", "Opciones que este servidor no ofrece:", "compact"), notes);
    form.values = () => ({ name: name.value, description: description.value, config: agentConfigFromForm({ mode: mode.value, topK: topK.value, maxResources: maxResources.value,
      minCosine: minCosine.value, neighborRadius: neighborRadius.value, source: source.value, ...Object.fromEntries(Object.entries(roles).map(([k, s]) => [k, s.value])) }) });
    return form;
  }

  function renderAgents() {
    agentsPanel.replaceChildren(studioEl("h2", "Agentes"));
    const create = button("Nuevo agente", "primary");
    create.addEventListener("click", () => {
      const form = agentForm(null), save = button("Crear borrador", "primary");
      save.addEventListener("click", async () => {
        save.disabled = true;
        const r = await studioRequest("/api/agents/create", form.values());
        save.disabled = false;
        if (r.status !== 200) { say(r.message, true); return; }
        say(r.value.diagnostics.length ? "Borrador creado con observaciones; corrígelas antes de publicar." : "Borrador creado."); await load();
      });
      agentsPanel.append(form, save); form.querySelector("input")?.focus();
    });
    agentsPanel.append(create);
    for (const a of agents.items) agentsPanel.append(agentCard(a));
  }

  function agentCard(a) {
    const card = studioEl("article", null, "code-card");
    card.append(studioEl("h3", a.name), studioEl("p", a.published ? `Publicado v${a.published.version}${a.draftChanged ? " · borrador con cambios" : ""}` : "Sin publicar", "compact muted"));
    const diag = studioEl("ul", null, "compact"); for (const d of a.diagnostics ?? []) diag.append(studioEl("li", diagnosticText(d), "badge warning"));
    const edit = button("Editar"), publish = button("Publicar", "primary"), remove = button("Eliminar…"), sessions = button("Conversaciones"), test = button("Probar");
    publish.disabled = !canPublish(a); if (a.published && !a.draftChanged) publish.title = "No hay cambios sin publicar.";
    card.append(diag, edit, publish, test, sessions, remove);
    edit.addEventListener("click", () => {
      const form = agentForm(a), save = button("Guardar borrador", "primary");
      save.addEventListener("click", async () => {
        save.disabled = true;
        const r = await studioRequest(`/api/agents/${a.id}/update`, { expectedRevision: a.revision, ...form.values() });
        save.disabled = false;
        if (r.status !== 200) { say(r.message, true); return; }
        say("Borrador guardado."); await load();
      });
      card.append(form, save);
    });
    publish.addEventListener("click", async () => {
      publish.disabled = true;
      const r = await studioRequest(`/api/agents/${a.id}/publish`, { expectedRevision: a.revision });
      if (r.status !== 200) { say(r.value.detail?.diagnostics?.map(diagnosticText).join(" · ") || r.message, true); publish.disabled = false; return; }
      say(`Publicada la versión ${r.value.published.version}.`); await load();
    });
    test.addEventListener("click", () => {
      const q = input("text", "", { maxLength: 2048 }), go = button("Preguntar", "primary"), out = studioEl("div");
      go.addEventListener("click", async () => {
        go.disabled = true; out.textContent = "Consultando…";
        const r = await studioRequest(`/api/agents/${a.id}/ask`, { question: q.value });
        go.disabled = false; out.replaceChildren();
        if (r.status !== 200) { out.append(studioEl("p", r.value.detail?.diagnostics?.map(diagnosticText).join(" · ") || r.message, "badge warning")); return; }
        out.append(studioEl("p", executionSummary(r.value.execution), "compact"), studioEl("p", r.value.result.message || r.value.result.status));
        for (const c of r.value.result.citations ?? []) out.append(studioEl("p", `${c.unitPath}: ${c.text.slice(0, 240)}`, "compact muted"));
      });
      card.append(labeled("Pregunta", q), go, out);
    });
    sessions.addEventListener("click", async () => {
      const r = await studioRequest(`/api/agents/${a.id}/sessions`);
      const list = studioEl("ul", null, "compact");
      for (const s of r.value.items ?? []) { const li = studioEl("li"); const link = studioEl("a", `${s.title} (${s.turns} preguntas)`); link.href = "/reader.html#" + s.id; li.append(link); list.append(li); }
      if (!list.childElementCount) list.append(studioEl("li", "No tienes conversaciones con este agente.", "muted"));
      card.append(list);
    });
    remove.addEventListener("click", async () => {
      const p = await studioRequest(`/api/agents/${a.id}/delete/preview`, {});
      if (p.status !== 200) { say(p.message, true); return; }
      const box = studioEl("div", null, "badge warning"), confirm = button("Sí, eliminar", "danger"), cancel = button("No");
      box.append(studioEl("p", deleteConfirmText(p.value)), confirm, cancel); card.append(box); confirm.focus();
      cancel.addEventListener("click", () => { box.remove(); remove.focus(); });
      confirm.addEventListener("click", async () => {
        confirm.disabled = true;
        const r = await studioRequest(`/api/agents/${a.id}/delete`, { previewId: p.value.previewId });
        if (r.status !== 200) { say(r.message, true); box.remove(); return; }
        say(r.value.notice); await load();
      });
    });
    return card;
  }

  function experienceForm(e) {
    const d = e?.draft ?? {}, ap = d.appearance ?? {}, voice = d.voice ?? {};
    const form = studioEl("form", null, "studio-form");
    const name = input("text", e?.name, { required: true, maxLength: 80 });
    const published = agents.items.filter(a => (a.versions ?? []).length);
    const agentOptions = published.flatMap(a => a.versions.map(v => ({ value: `${a.id}@${v.version}`, label: `${a.name} · v${v.version}` })));
    const agent = select([{ value: "", label: "— elige agente y versión —" }, ...agentOptions], d.agentId ? `${d.agentId}@${d.agentVersion}` : "");
    const language = select([{ value: "es", label: "Español" }, { value: "en", label: "English" }], ap.language ?? "es");
    const theme = select([{ value: "system", label: "Según el sistema" }, { value: "light", label: "Claro" }, { value: "dark", label: "Oscuro" }], ap.theme ?? "system");
    const size = select([{ value: "compact", label: "Compacto" }, { value: "normal", label: "Normal" }, { value: "wide", label: "Ancho" }], ap.size ?? "normal");
    const message = document.createElement("textarea"); message.maxLength = 280; message.value = ap.insufficientMessage ?? ""; message.rows = 2;
    const readAloud = input("checkbox", "", { checked: !!voice.readAloud }), dictation = input("checkbox", "", { checked: !!voice.dictation });
    form.append(labeled("Nombre", name), labeled("Agente", agent), labeled("Idioma", language), labeled("Tema", theme), labeled("Tamaño", size),
      labeled("Mensaje si faltan datos (no oculta fallos técnicos)", message), labeled("Lectura en voz alta con voces del equipo", readAloud),
      labeled("Dictado solo si el navegador reconoce la voz en el equipo", dictation));
    form.values = () => {
      const [agentId, version] = agent.value ? agent.value.split("@") : [null, null];
      return { name: name.value, settings: { agentId, agentVersion: version ? Number(version) : null,
        appearance: { language: language.value, theme: theme.value, size: size.value, insufficientMessage: message.value.trim() || null },
        voice: { readAloud: readAloud.checked, dictation: dictation.checked } } };
    };
    return form;
  }

  function renderExperiences() {
    expPanel.replaceChildren(studioEl("h2", "Experiencias"));
    const create = button("Nueva experiencia", "primary");
    create.addEventListener("click", () => {
      const form = experienceForm(null), save = button("Crear borrador", "primary");
      save.addEventListener("click", async () => {
        save.disabled = true;
        const v = form.values(); const r = await studioRequest("/api/experiences/create", v);
        save.disabled = false;
        if (r.status !== 200) { say(r.message, true); return; }
        say("Borrador de experiencia creado; ábrelo en vista previa antes de publicar."); await load();
      });
      expPanel.append(form, save);
    });
    expPanel.append(create);
    for (const e of experiences.items) expPanel.append(experienceCard(e));
  }

  function experienceCard(e) {
    const card = studioEl("article", null, "code-card");
    const stateText = { Draft: "Borrador sin publicar", Published: `Publicada v${e.publishedVersion}`, Retired: `Retirada${e.retiredReason ? ": " + e.retiredReason : ""}` }[e.state];
    card.append(studioEl("h3", e.name), studioEl("p", stateText + (e.draftChanged ? " · borrador con cambios" : "") + (e.duplicatedFrom ? " · duplicada" : ""), "compact muted"));
    for (const d of e.diagnostics ?? []) card.append(studioEl("p", diagnosticText(d), "badge warning"));
    const preview = studioEl("a", "Vista previa (no publica)"); preview.href = `/experience.html?id=${encodeURIComponent(e.id)}&preview=1`; preview.target = "_blank"; preview.rel = "noopener";
    const open = studioEl("a", "Abrir publicada"); open.href = `/experience.html?id=${encodeURIComponent(e.id)}`; open.hidden = e.state !== "Published";
    const edit = button("Editar"), publish = button("Publicar", "primary"), rename = button("Renombrar"), duplicate = button("Duplicar"), retire = button(e.state === "Retired" ? "Restaurar" : "Retirar");
    publish.disabled = !canPublish(e); if (e.state === "Published" && !e.draftChanged) publish.title = "No hay cambios sin publicar.";
    card.append(preview, " ", open, studioEl("br"), edit, publish, rename, duplicate, retire);
    const act = async (path, body, done) => { const r = await studioRequest(path, body); if (r.status !== 200) { say(r.value.detail?.diagnostics?.map(diagnosticText).join(" · ") || r.message, true); return; } say(done); await load(); };
    edit.addEventListener("click", () => {
      const form = experienceForm(e), save = button("Guardar borrador", "primary");
      save.addEventListener("click", () => act(`/api/experiences/${e.id}/update`, { expectedRevision: e.revision, settings: form.values().settings }, "Borrador guardado; la versión publicada no cambia hasta publicar."));
      card.append(form, save);
    });
    publish.addEventListener("click", () => act(`/api/experiences/${e.id}/publish`, { expectedRevision: e.revision }, "Experiencia publicada."));
    rename.addEventListener("click", () => {
      const name = input("text", e.name, { maxLength: 80 }), ok = button("Guardar nombre", "primary");
      ok.addEventListener("click", () => act(`/api/experiences/${e.id}/rename`, { expectedRevision: e.revision, name: name.value }, "Nombre cambiado."));
      card.append(labeled("Nombre nuevo", name), ok); name.focus();
    });
    duplicate.addEventListener("click", () => act(`/api/experiences/${e.id}/duplicate`, { name: "Copia de " + e.name }, "Duplicada como borrador: copia las opciones, no el historial ni la publicación."));
    retire.addEventListener("click", () => act(`/api/experiences/${e.id}/${e.state === "Retired" ? "restore" : "retire"}`, { expectedRevision: e.revision },
      e.state === "Retired" ? "Experiencia restaurada." : "Experiencia retirada: deja de estar disponible, sin borrar nada."));
    return card;
  }

  await load();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("studio-root")) void startStudio(document.getElementById("studio-root"));
if (typeof module !== "undefined") module.exports = { capabilityOptions, capabilityNote, canPublish, agentConfigFromForm, diagnosticText, deleteConfirmText, executionSummary };
