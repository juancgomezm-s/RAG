"use strict";

// Mantenimientos → Inferencia: proveedor de embeddings y de generación, editable, probado y aplicado desde la UI.
// No pide claves: solo el NOMBRE de una variable de entorno. La inferencia remota se habilita fuera de la UI.
const inferenceApi = "/api/inference";
const inferenceProviders = {
  embeddings: [["openai-compatible", "Servicio compatible con OpenAI (OmniIk/llama-server, Ollama /v1, vLLM, LM Studio…)"],
    ["omniik", "OmniIk supervisado por el RAG"], ["omniik-auto", "OmniIk supervisado, backend automático"], ["ollama", "Ollama (protocolo nativo)"]],
  generation: [["openai-compatible", "Servicio compatible con OpenAI (OmniIk/llama-server, Ollama /v1, vLLM, LM Studio…)"],
    ["omniik", "OmniIk supervisado por el RAG"], ["ollama", "Ollama (protocolo nativo)"]]
};
const inferenceKindNames = { embeddings: "Embeddings (indexación y búsqueda)", generation: "Generación (respuesta y síntesis)" };
let inferenceController = null;

function clearInferenceMaintenance() {
  inferenceController?.abort();
  inferenceController = null;
  document.getElementById("inference-maintenance")?.replaceChildren();
}

async function loadInferenceMaintenance() {
  inferenceController?.abort();
  const controller = new AbortController();
  inferenceController = controller;
  const host = document.getElementById("inference-maintenance");
  if (!host) return;
  if (!host.childElementCount) host.replaceChildren(element("p", "Cargando configuración de inferencia…", "muted"));
  try {
    const settings = await api(inferenceApi, { signal: controller.signal });
    if (!controller.signal.aborted) renderInference(host, settings);
  } catch (error) {
    if (!controller.signal.aborted) host.replaceChildren(element("p", "No se pudo cargar la configuración de inferencia. " + (error.message ?? ""), "results-status"));
  }
}

function inferencePost(path, body) {
  return api(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
}

function inferenceProviderLabel(status) {
  if (!status) return "Sin configurar";
  const names = { "openai-compatible": "Servicio compatible con OpenAI", omniik: "OmniIk supervisado", "omniik-auto": "OmniIk automático", ollama: "Ollama" };
  return (names[status.provider] ?? status.provider) + " · " + status.model;
}

function renderInference(host, settings) {
  const root = element("div", null, "inference");
  const status = element("p", "", "connectors-status");
  status.id = "inference-status";
  status.setAttribute("role", "status");
  status.setAttribute("aria-live", "polite");
  for (const warning of settings.warnings ?? []) root.append(element("p", warning, "results-status"));
  const notes = element("section", null, "panel inference-notes");
  notes.append(element("p", settings.remoteAllowed
    ? "La inferencia remota está habilitada en este proceso (" + settings.remoteVariable + "=true). Un perfil remoto debe declarar \"remote\": true y usar https."
    : "Solo se admiten servicios locales (loopback). Para usar un servicio remoto, el proceso debe iniciarse con " + settings.remoteVariable
      + "=true; esta pantalla no puede habilitarlo.", "muted compact"));
  notes.append(element("p", settings.canReindex
    ? "Cambiar el proveedor de embeddings reindexa la biblioteca «" + settings.libraryId + "» y solo se aplica si la reindexación termina bien."
    : "Esta Web no administra su biblioteca: el cambio de embeddings no se puede reindexar desde aquí.", "muted compact"));
  root.append(notes, status);
  const grid = element("div", null, "inference-grid");
  const formHost = element("div");
  for (const kind of ["embeddings", "generation"]) grid.append(inferenceCard(kind, settings, formHost, status));
  root.append(grid, formHost, inferenceHistory(settings));
  host.replaceChildren(root);
}

function inferenceCard(kind, settings, formHost, status) {
  const current = settings[kind];
  const card = element("article", null, "panel connectors-card");
  card.dataset.inferenceKind = kind;
  const heading = element("div", null, "connectors-card-heading");
  heading.append(element("h3", inferenceKindNames[kind]), badge(current.source === "interfaz" ? "Configurado aquí" : current.source === "arranque" ? "Perfil de arranque" : "Sin configurar",
    current.source === "interfaz" ? "good" : current.source === "arranque" ? "" : "warning"));
  card.append(heading);
  const facts = element("dl", null, "connectors-facts");
  const fact = (label, value) => { if (value !== undefined && value !== null && value !== "") facts.append(element("dt", label), element("dd", String(value))); };
  fact("Proveedor", inferenceProviderLabel(current.status));
  fact("Ejecución", [current.status?.backend, current.status?.device].filter(Boolean).join(" · "));
  if (kind === "embeddings" && current.space) fact("Espacio vectorial", current.space.model + " · " + current.space.dimensions + " dim · " + current.space.revision.slice(0, 12));
  fact("Ruta", current.status?.routingReason);
  fact("Aplicado", current.appliedUtc ? connectorDate(current.appliedUtc) : null);
  card.append(facts);
  const actions = element("div", null, "connectors-actions");
  const change = element("button", "Cambiar");
  change.type = "button";
  change.addEventListener("click", () => renderInferenceForm(formHost, kind, settings, status));
  actions.append(change);
  if (current.source === "interfaz" && current.startupProfile) {
    const reset = element("button", "Volver al perfil de arranque", "secondary");
    reset.type = "button";
    reset.addEventListener("click", async () => {
      if (kind === "embeddings" && !confirm("Se reindexará la biblioteca con el perfil de arranque. ¿Continuar?")) return;
      reset.disabled = true;
      status.textContent = "Aplicando el perfil de arranque…";
      try {
        await inferencePost(inferenceApi + "/reset", { kind, expectedRevision: settings.revision });
        status.textContent = "Se restauró el perfil de arranque.";
        void loadInferenceMaintenance();
      } catch (error) { status.textContent = error.message; reset.disabled = false; }
    });
    actions.append(reset);
  }
  card.append(actions);
  return card;
}

function inferenceField(label, name, value, options = {}) {
  const group = element("label", label, "code-field");
  let input;
  if (options.choices) {
    input = element("select");
    for (const [optionValue, optionLabel] of options.choices) input.append(option(optionValue, optionLabel));
    input.value = value ?? options.choices[0][0];
  } else if (options.checkbox) {
    group.className = "check-label";
    input = element("input");
    input.type = "checkbox";
    input.checked = value === true;
    group.textContent = "";
    group.append(input, document.createTextNode(" " + label));
  } else {
    input = element(options.multiline ? "textarea" : "input");
    if (!options.multiline) input.type = options.type ?? "text";
    if (options.rows) input.rows = options.rows;
    input.value = value ?? "";
    if (options.placeholder) input.placeholder = options.placeholder;
  }
  input.name = name;
  input.autocomplete = "off";
  input.spellcheck = false;
  if (!options.checkbox) group.append(input);
  if (options.hint) group.append(element("small", options.hint, "muted"));
  return group;
}

function renderInferenceForm(host, kind, settings, status) {
  const current = settings[kind].profile ?? {};
  const form = element("form", null, "panel connectors-form inference-form");
  form.id = "inference-form";
  form.noValidate = true;
  form.append(element("h3", "Cambiar " + inferenceKindNames[kind].toLowerCase()));
  const providerGroup = inferenceField("Proveedor", "provider", current.provider ?? "ollama", { choices: inferenceProviders[kind] });
  const provider = providerGroup.querySelector("select");
  const guided = element("fieldset", null, "connectors-kind");
  const jsonGroup = inferenceField("Perfil JSON", "profileJson", JSON.stringify(current, null, 2), { multiline: true, rows: 14,
    hint: "Perfil completo. Para OmniIk incluye manifiesto, modelo y huellas; se valida en el servidor." });
  const advanced = inferenceField("Editar como JSON (avanzado)", "advanced", false, { checkbox: true });
  const advancedToggle = advanced.querySelector("input");
  form.append(providerGroup, advanced, guided, jsonGroup);

  const fields = () => {
    const p = provider.value;
    const same = (current.provider ?? "ollama") === p ? current : {};
    guided.replaceChildren(element("legend", "Datos del servicio"));
    if (p === "openai-compatible") {
      guided.append(
        inferenceField("Endpoint", "endpoint", same.endpoint ?? "http://127.0.0.1:8080/", { hint: "Raíz del servicio (con o sin /v1). Local por omisión." }),
        inferenceField("Modelo", "model", same.model ?? "", { hint: "Nombre exacto del modelo en el servicio." }),
        inferenceField("Revisión del modelo", "modelRevision", same.modelRevision ?? "", { hint: "Huella SHA-256 o versión de los pesos. Si cambia, cambia el espacio vectorial." }));
      if (kind === "embeddings") guided.append(
        inferenceField("Dimensiones", "dimensions", same.dimensions ?? 1024, { type: "number" }),
        inferenceField("Lote", "batchSize", same.batchSize ?? 16, { type: "number" }),
        inferenceField("Prefijo de documentos", "documentPrefix", same.documentPrefix ?? ""),
        inferenceField("Prefijo de consultas", "queryPrefix", same.queryPrefix ?? ""));
      else guided.append(
        inferenceField("Tokens de salida máximos", "maxOutputTokens", same.maxOutputTokens ?? 512, { type: "number" }),
        inferenceField("Bytes de entrada máximos", "maxPromptUtf8Bytes", same.maxPromptUtf8Bytes ?? 12288, { type: "number" }),
        inferenceField("Salida estructurada", "structuredOutput", same.structuredOutput ?? "json_schema",
          { choices: [["json_schema", "json_schema (recomendado)"], ["json_object", "json_object (servicios sin esquema)"]] }));
      guided.append(
        inferenceField("Tiempo límite (s)", "timeoutSeconds", same.timeoutSeconds ?? (kind === "embeddings" ? 120 : 240), { type: "number" }),
        inferenceField("Variable de entorno con la clave (opcional)", "apiKeyVariable", same.apiKeyVariable ?? "",
          { placeholder: "MI_PROVEEDOR_API_KEY", hint: "Escribe el NOMBRE de la variable, nunca la clave." }),
        inferenceField("Servicio remoto (requiere https y habilitación del proceso)", "remote", same.remote === true, { checkbox: true }),
        inferenceField("Verificar que el servicio anuncia el modelo", "verifyModel", same.verifyModel !== false, { checkbox: true }));
      if (kind === "generation") guided.append(inferenceField("Verificar el modelo de cada respuesta", "verifyResponseModel", same.verifyResponseModel !== false, { checkbox: true }));
    } else if (p === "ollama") {
      guided.append(
        inferenceField("Endpoint", "endpoint", same.endpoint ?? "http://127.0.0.1:11434/"),
        inferenceField("Modelo", "model", same.model ?? "", { placeholder: "bge-m3:latest" }),
        inferenceField("Huella del modelo (digest)", "digest", same.digest ?? "", { hint: "64 caracteres hexadecimales, de «ollama list» o /api/tags." }));
      if (kind === "embeddings") guided.append(inferenceField("Dimensiones", "dimensions", same.dimensions ?? 1024, { type: "number" }),
        inferenceField("Lote", "batchSize", same.batchSize ?? 16, { type: "number" }));
      else guided.append(inferenceField("Tokens de salida máximos", "maxOutputTokens", same.maxOutputTokens ?? 512, { type: "number" }),
        inferenceField("Bytes de entrada máximos", "maxPromptUtf8Bytes", same.maxPromptUtf8Bytes ?? 12288, { type: "number" }));
      guided.append(inferenceField("Tiempo límite (s)", "timeoutSeconds", same.timeoutSeconds ?? 240, { type: "number" }));
    } else {
      guided.append(element("p", "OmniIk necesita manifiesto de runtime, ruta y huella del modelo, puerto y dispositivo: edítalo como JSON.", "muted compact"));
    }
    const omniik = p === "omniik" || p === "omniik-auto";
    if (omniik) advancedToggle.checked = true;
    advanced.hidden = omniik;
    guided.hidden = advancedToggle.checked;
    jsonGroup.hidden = !advancedToggle.checked;
    if (advancedToggle.checked && omniik && (current.provider ?? "ollama") !== p) {
      const startup = settings[kind].startupProfile;
      jsonGroup.querySelector("textarea").value = JSON.stringify(startup?.provider === p ? startup : { provider: p }, null, 2);
    }
  };
  const guidedProfile = () => {
    const value = name => form.querySelector("[name=" + name + "]");
    const text = name => value(name)?.value?.trim() ?? "";
    const number = name => Number(text(name));
    const p = provider.value;
    if (p === "openai-compatible") {
      const profile = { provider: p, endpoint: text("endpoint"), model: text("model"), modelRevision: text("modelRevision"), timeoutSeconds: number("timeoutSeconds") };
      if (kind === "embeddings") Object.assign(profile, { dimensions: number("dimensions"), batchSize: number("batchSize"),
        documentPrefix: value("documentPrefix").value, queryPrefix: value("queryPrefix").value });
      else Object.assign(profile, { maxOutputTokens: number("maxOutputTokens"), maxPromptUtf8Bytes: number("maxPromptUtf8Bytes"),
        structuredOutput: text("structuredOutput"), verifyResponseModel: value("verifyResponseModel").checked });
      if (text("apiKeyVariable")) profile.apiKeyVariable = text("apiKeyVariable");
      if (value("remote").checked) profile.remote = true;
      if (!value("verifyModel").checked) profile.verifyModel = false;
      return profile;
    }
    const profile = { provider: "ollama", endpoint: text("endpoint"), model: text("model"), digest: text("digest"), timeoutSeconds: number("timeoutSeconds") };
    if (kind === "embeddings") Object.assign(profile, { dimensions: number("dimensions"), batchSize: number("batchSize") });
    else Object.assign(profile, { maxOutputTokens: number("maxOutputTokens"), maxPromptUtf8Bytes: number("maxPromptUtf8Bytes") });
    return profile;
  };
  const composed = () => advancedToggle.checked ? JSON.parse(form.querySelector("[name=profileJson]").value) : guidedProfile();
  provider.addEventListener("change", fields);
  advancedToggle.addEventListener("change", () => {
    if (advancedToggle.checked) {
      try { jsonGroup.querySelector("textarea").value = JSON.stringify(guidedProfile(), null, 2); } catch { /* keep text */ }
    }
    guided.hidden = advancedToggle.checked;
    jsonGroup.hidden = !advancedToggle.checked;
  });
  fields();

  const result = element("div", null, "inference-probe");
  result.setAttribute("role", "status");
  const actions = element("div", null, "connectors-actions");
  const test = element("button", "Probar", "secondary");
  test.type = "button";
  const apply = element("button", kind === "embeddings" ? "Aplicar y reindexar" : "Aplicar");
  apply.type = "submit";
  const cancel = element("button", "Cancelar", "secondary");
  cancel.type = "button";
  cancel.addEventListener("click", () => host.replaceChildren());
  actions.append(test, apply, cancel);
  form.append(actions, result);

  const profileOrError = () => {
    try {
      const profile = composed();
      if (profile.apiKeyVariable && !/^[A-Z_][A-Z0-9_]{0,63}$/.test(profile.apiKeyVariable)) throw new Error("La clave se indica por el NOMBRE de una variable de entorno (A-Z, 0-9, _).");
      return profile;
    } catch (error) { result.replaceChildren(element("p", error.message, "results-status")); return null; }
  };
  test.addEventListener("click", async () => {
    const profile = profileOrError();
    if (!profile) return;
    test.disabled = true;
    result.replaceChildren(element("p", "Probando el servicio…", "muted"));
    try {
      const probe = await inferencePost(inferenceApi + "/test", { kind, profile });
      result.replaceChildren(badge(probe.result.ok ? "Prueba correcta" : "La prueba falló", probe.result.ok ? "good" : "bad"),
        element("p", probe.result.summary, "compact"));
      if (probe.requiresReindex) result.append(element("p", "Este proveedor genera otro espacio vectorial: aplicarlo reindexará la biblioteca.", "muted compact"));
    } catch (error) { result.replaceChildren(element("p", error.message, "results-status")); }
    finally { test.disabled = false; }
  });
  form.addEventListener("submit", async event => {
    event.preventDefault();
    const profile = profileOrError();
    if (!profile) return;
    if (kind === "embeddings" && settings.libraryId && !confirm("Se probará el proveedor y se reindexará la biblioteca «" + settings.libraryId
      + "». Si algo falla, se mantiene el proveedor actual. ¿Continuar?")) return;
    apply.disabled = true;
    result.replaceChildren(element("p", kind === "embeddings" ? "Probando y reindexando la biblioteca…" : "Probando y aplicando…", "muted"));
    try {
      const applied = await inferencePost(inferenceApi + "/apply", { kind, profile, expectedRevision: settings.revision });
      host.replaceChildren();
      status.textContent = "Aplicado (revisión " + applied.revision + "): " + inferenceProviderLabel(applied.status)
        + (applied.reindex ? " · biblioteca reindexada (" + applied.reindex.publishedDocuments + " documentos)." : ".");
      void loadInferenceMaintenance();
    } catch (error) { result.replaceChildren(element("p", error.message, "results-status")); apply.disabled = false; }
  });
  host.replaceChildren(form);
}

function inferenceHistory(settings) {
  const section = element("section", null, "panel connectors-block");
  section.append(element("h3", "Historial de cambios"));
  if (!settings.history?.length) { section.append(element("p", "Sin cambios desde la interfaz.", "muted")); return section; }
  const list = element("ol", null, "connectors-history");
  for (const change of settings.history)
    list.append(element("li", "Revisión " + change.revision + " · " + connectorDate(change.atUtc) + " · " + (change.kind === "embeddings" ? "Embeddings" : "Generación")
      + " · " + change.action + " · " + change.provider + " · " + change.model + " · " + change.summary));
  section.append(list);
  return section;
}
