"use strict";

const remoteDatabaseApi = "/api/remote-database";
let remoteDatabaseController;

function clearRemoteDatabaseMaintenance() {
  remoteDatabaseController?.abort();
  remoteDatabaseController = null;
  document.getElementById("remote-database-maintenance")?.replaceChildren();
}

async function loadRemoteDatabaseMaintenance() {
  remoteDatabaseController?.abort();
  const controller = new AbortController();
  remoteDatabaseController = controller;
  const host = document.getElementById("remote-database-maintenance");
  if (!host) return;
  host.replaceChildren(element("p", "Cargando perfiles locales…", "muted"));
  try {
    const request = { signal: controller.signal };
    const [resultResponse, executionResponse, catalogResponse] = await Promise.allSettled([
      api(remoteDatabaseApi + "/profiles", request),
      api(remoteDatabaseApi + "/execution/status", request),
      api(remoteDatabaseApi + "/catalogs", request)
    ]);
    if (resultResponse.status === "rejected" || executionResponse.status === "rejected")
      throw resultResponse.reason ?? executionResponse.reason;
    const result = resultResponse.value;
    const execution = executionResponse.value;
    const catalogResult = catalogResponse.status === "fulfilled"
      ? catalogResponse.value : { enabled: false, catalogs: [], unavailable: true };
    if (!controller.signal.aborted) renderRemoteDatabaseAdministration(host, result.profiles ?? [], execution, catalogResult, controller.signal, navigationRoute().params);
  } catch {
    if (!controller.signal.aborted) host.replaceChildren(element("p", "No se pudieron cargar los perfiles locales. Revisa el almacenamiento del espacio.", "results-status"));
  }
}

function remoteDbLooksSecret(value, credentialReference = false) {
  const text = String(value ?? "");
  const obvious = /:\/\//.test(text)
    || /(?:password|passwd|pwd|user\s*id|uid|accountkey|access[_ -]?token|bearer|secret)\s*[=:]/i.test(text)
    || /^[^/\s:]+:[^/\s]+@/.test(text)
    || /(?:gh[pousr]_[A-Za-z0-9_]{20,}|sk-(?:proj-)?[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16}|eyJ[A-Za-z0-9_-]{8,}\.eyJ)/.test(text);
  if (obvious) return true;
  const reference = /^secret-ref:([A-Za-z0-9][A-Za-z0-9._-]{0,127})$/.exec(text);
  const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(reference?.[1] ?? "");
  if (credentialReference && reference && guid) return false;
  if (credentialReference && reference && !/[A-Za-z0-9_+/=-]{32,}/.test(reference[1])) return false;
  return /[A-Za-z0-9_+/=-]{32,}/.test(text);
}

function remoteDbField(label, name, type = "text", options = {}) {
  const group = element("label", label, "code-field");
  const input = element("input");
  input.name = name;
  input.type = type;
  input.autocomplete = "off";
  if (options.maxLength) input.maxLength = options.maxLength;
  if (options.min !== undefined) input.min = String(options.min);
  if (options.max !== undefined) input.max = String(options.max);
  if (options.step !== undefined) input.step = String(options.step);
  if (options.placeholder) input.placeholder = options.placeholder;
  group.append(input);
  return { group, input };
}

function remoteDbOperationCard(key, title, enabled, limits) {
  const card = element("section", null, "remote-db-operation");
  const heading = element("h3", title);
  const toggle = element("input");
  toggle.type = "checkbox";
  toggle.checked = enabled === true;
  toggle.name = key + "Enabled";
  const toggleLabel = element("label", null, "check-label");
  toggleLabel.append(toggle, document.createTextNode(" Habilitar por separado"));
  const catalog = remoteDbField("ID del catálogo de lecturas aprobado", key + "CatalogId", "text", { maxLength: 128, placeholder: "Pendiente de elegir" });
  const fields = element("div", null, "remote-db-operation-fields");
  const controls = {
    maxRows: remoteDbField("Filas máximas", key + "MaxRows", "number", { min: 1, max: 100000, step: 1 }),
    maxBytes: remoteDbField("Bytes máximos", key + "MaxBytes", "number", { min: 1, max: 100000000, step: 1 }),
    timeoutSeconds: remoteDbField("Tiempo (s)", key + "TimeoutSeconds", "number", { min: 1, max: 600, step: 1 }),
    maxConcurrency: remoteDbField("Concurrencia", key + "MaxConcurrency", "number", { min: 1, max: 64, step: 1 })
  };
  for (const [name, control] of Object.entries(controls)) {
    control.input.value = limits?.[name] ?? ({ maxRows: 100, maxBytes: 1048576, timeoutSeconds: 30, maxConcurrency: 1 })[name];
    fields.append(control.group);
  }
  card.append(heading, toggleLabel, catalog.group, fields);
  return { card, toggle, controls, catalog };
}

function remoteDbPublicationPanel(catalogResult, execution, providers, signal, onPublicationChanged, route) {
  const card = element("section", null, "remote-db-card remote-db-publication");
  card.append(element("h3", "Publicación de catálogos aprobados por el host"));
  card.append(element("p", catalogResult?.unavailable
    ? "No se pudo cargar el catálogo de publicación. Los perfiles locales siguen disponibles; actualiza el espacio para volver a intentarlo."
    : catalogResult?.enabled
    ? "El host define las consultas aprobadas y sus versiones. Elige una versión para publicarla, cambiar la activa o retirar la publicación."
    : "La publicación está deshabilitada por el host. Aquí no se crean consultas ni se configura una conexión.", "muted compact"));
  const controls = element("div", null, "remote-db-publication-controls");
  const provider = element("select"); provider.id = "remote-db-publication-provider";
  const operation = element("select"); operation.id = "remote-db-publication-operation";
  const catalog = element("select"); catalog.id = "remote-db-publication-catalog";
  const version = element("select"); version.id = "remote-db-publication-version";
  const versionDetail = element("p", "", "muted compact remote-db-publication-version-detail");
  const labeled = (label, select) => { const group = element("label", label, "code-field"); group.append(select); return group; };
  controls.append(labeled("Proveedor", provider), labeled("Operación", operation), labeled("Catálogo", catalog), labeled("Versión aprobada por el host", version));
  const publish = element("button", "Publicar versión"); publish.id = "remote-db-publication-publish"; publish.type = "button";
  const retire = element("button", "Retirar publicación", "secondary"); retire.id = "remote-db-publication-retire"; retire.type = "button";
  const actions = element("div", null, "remote-db-actions"); actions.append(publish, retire);
  const status = element("p", catalogResult?.unavailable ? "Publicación no disponible." : catalogResult?.enabled ? "Selecciona un catálogo del host." : "Sin cambios disponibles.", "remote-db-status");
  status.id = "remote-db-publication-status"; status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
  const history = element("ol", null, "remote-db-publication-history"); history.id = "remote-db-publication-history";
  const confirmation = element("div", null, "remote-db-publication-confirmation");
  const confirmText = element("p", "", "compact");
  const confirm = element("button", "Confirmar cambio"); confirm.id = "remote-db-publication-confirm"; confirm.type = "button"; confirm.hidden = true;
  const cancel = element("button", "Cancelar", "secondary"); cancel.type = "button"; cancel.hidden = true;
  confirmation.append(confirmText, confirm, cancel);
  let catalogs = catalogResult?.catalogs ?? [];
  const operationNames = { SchemaRead: "Esquema", DataRead: "Datos" };
  let busy = false;
  const grantsForProvider = id => new Set(providers.find(entry => entry.providerId === id)?.grantedOperations
    ?? (providers.length ? [] : execution?.grantedOperations ?? []));
  const selected = () => catalogs.find(item => item.providerId === provider.value && item.operation === operation.value && item.catalogId === catalog.value);
  function rebuildVersions(preserveStatus = false, preferActive = false) {
    const item = selected();
    const previousVersion = version.value;
    version.replaceChildren(...(item?.approvedVersions ?? []).map(entry => option(entry.version,
      `${entry.label} · ${String(entry.version).slice(0, 12)}`)));
    const hasPrevious = [...version.options].some(entry => entry.value === previousVersion);
    if (item?.activeVersion && (preferActive || !hasPrevious)) version.value = item.activeVersion;
    else if (hasPrevious) version.value = previousVersion;
    history.replaceChildren(...(item?.history ?? []).map(entry => {
      const row = element("li", `Revisión ${entry.revision} · ${entry.version ? String(entry.version).slice(0, 12) : "sin versión activa"} · ${new Date(entry.atUtc).toLocaleString("es-MX")}`);
      row.dataset.catalogRevision = String(entry.revision);
      if (entry.version) row.title = entry.version;
      return row;
    }));
    const canManage = !!item && grantsForProvider(item.providerId).has(item.operation);
    const available = catalogResult?.enabled === true && canManage && !busy && !!item.approvedVersions?.length;
    publish.disabled = version.disabled = !available;
    retire.disabled = !available || !item.activeVersion;
    for (const select of [provider, operation, catalog, version]) select.disabled = busy || (select !== version && !catalogResult?.enabled);
    confirm.disabled = busy;
    const picked = (item?.approvedVersions ?? []).find(entry => entry.version === version.value);
    versionDetail.textContent = picked ? `Versión completa: ${picked.version}` : "";
    if (!preserveStatus) status.textContent = item?.activeVersion
      ? `Activa: ${String(item.activeVersion).slice(0, 12)} · revisión ${item.revision}${canManage ? "" : " · sin permiso del host"}.`
      : item ? `Sin versión activa · revisión ${item.revision}${canManage ? "" : " · sin permiso del host"}.` : "Selecciona un catálogo del host.";
  }
  const providerIds = [...new Set(catalogs.map(item => item.providerId))];
  provider.replaceChildren(option("", "Seleccionar proveedor"), ...providerIds.map(id => option(id, id)));
  function rebuildCatalogs() {
    const matches = catalogs.filter(item => item.providerId === provider.value && item.operation === operation.value);
    const granted = grantsForProvider(provider.value);
    catalog.replaceChildren(...matches.map(item => option(item.catalogId,
      `${item.catalogId}${granted.has(item.operation) ? "" : " · sin permiso del host"}`)));
    rebuildVersions();
  }
  function rebuildOperations() {
    const matches = catalogs.filter(item => item.providerId === provider.value);
    const granted = grantsForProvider(provider.value);
    operation.replaceChildren(...[...new Set(matches.map(item => item.operation))].map(value => option(value,
      `${operationNames[value] ?? value}${granted.has(value) ? "" : " · sin permiso del host"}`)));
    rebuildCatalogs();
  }
  provider.addEventListener("change", rebuildOperations);
  operation.addEventListener("change", rebuildCatalogs);
  catalog.addEventListener("change", () => { clearConfirmation(); rebuildVersions(false, true); });
  provider.addEventListener("change", () => clearConfirmation());
  operation.addEventListener("change", () => clearConfirmation());
  version.addEventListener("change", () => { clearConfirmation(); rebuildVersions(); });
  let pending = null;
  function clearConfirmation() { pending = null; confirm.hidden = cancel.hidden = true; confirmText.textContent = ""; }
  cancel.addEventListener("click", clearConfirmation);
  for (const button of [publish, retire]) button.addEventListener("click", () => {
    const item = selected();
    if (busy || !item || signal.aborted) return;
    const action = button === publish ? "Publish" : "Retire";
    const chosenVersion = action === "Retire" ? null : version.value;
    if (action === "Publish" && !chosenVersion) return;
    const scope = `${operationNames[item.operation] ?? item.operation} · ${item.providerId} · ${item.catalogId}`
      + (chosenVersion ? ` · versión ${chosenVersion}` : ` · versión activa ${item.activeVersion}`);
    pending = { item, action, version: chosenVersion };
    confirmText.textContent = `${action === "Publish" ? "Publicar" : "Retirar"} la publicación? ${scope}. Esta acción invalida la selección y las revisiones actuales.`;
    confirm.hidden = cancel.hidden = false;
  });
  confirm.addEventListener("click", async () => {
    if (!pending || busy || signal.aborted) return;
    const { item, action, version: chosenVersion } = pending;
    busy = true; rebuildVersions(true);
    status.textContent = action === "Publish" ? "Publicando versión aprobada…" : "Retirando publicación…";
    try {
      const updated = await api(remoteDatabaseApi + "/catalogs/publication", { method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ providerId: item.providerId, operation: item.operation, catalogId: item.catalogId,
          expectedRevision: item.revision, action, version: chosenVersion }), signal });
      if (updated.providerId !== item.providerId || updated.operation !== item.operation || updated.catalogId !== item.catalogId
          || !Number.isInteger(updated.revision) || updated.revision <= item.revision)
        throw new Error("La confirmación no devolvió la nueva revisión del catálogo.");
      catalogs = catalogs.map(entry => entry.providerId === item.providerId && entry.operation === item.operation && entry.catalogId === item.catalogId ? updated : entry);
      onPublicationChanged?.();
      status.textContent = "Cambio guardado. Vuelve a revisar las consultas de este catálogo.";
    } catch (error) {
      status.textContent = error.status === 409 ? "El catálogo cambió en el host. Recarga el espacio antes de volver a elegir." : error.message;
    } finally {
      busy = false;
      clearConfirmation();
      if (!signal.aborted) rebuildVersions(true, true);
    }
  });
  if (providerIds.length) rebuildOperations();
  else { for (const select of [provider, operation, catalog, version]) select.disabled = true; publish.disabled = retire.disabled = true; }
  card.append(controls, versionDetail, actions, confirmation, status, element("h4", "Historial de publicación"), history);
  if (route.has("revisionCatalogo")) {
    const target = catalogs.find(item => item.providerId === route.get("proveedor")
      && item.operation === route.get("operacion") && item.catalogId === route.get("catalogo"));
    if (target) {
      provider.value = target.providerId;
      rebuildOperations();
      operation.value = target.operation;
      rebuildCatalogs();
      catalog.value = target.catalogId;
      rebuildVersions();
    }
    const row = target && [...history.children].find(item => item.dataset.catalogRevision === route.get("revisionCatalogo"));
    if (row) {
      row.classList.add("operation-audit-target");
      row.tabIndex = -1;
      queueMicrotask(() => { if (!signal.aborted && row.isConnected) row.focus(); });
    } else {
      status.textContent = "La revisión de catálogo solicitada no está disponible en esta instancia.";
    }
  }
  return { card };
}

function renderRemoteDatabaseAdministration(host, profiles, execution, catalogResult, signal, route) {
  host.replaceChildren();
  let currentId = null;
  let savedId = null;
  let busy = false;
  let publicationEpoch = 0;
  const byProfileId = new Map(profiles.map(profile => [profile.id, profile]));
  const notice = element("div", null, "remote-db-notice");
  notice.setAttribute("role", "note");
  const providers = execution.providers?.length ? execution.providers : (execution.fixture ? [{
    providerId: execution.fixture.providerId ?? "legacy-fixture", label: execution.fixture.providerId ?? "Fixture local",
    grantedOperations: execution.grantedOperations ?? [], fixture: execution.fixture
  }] : []);
  const providersById = new Map(providers.map(provider => [provider.providerId, provider]));
  const fixture = execution.enabled && providers.length > 0 && providers.every(provider => provider.fixture);
  if (execution.enabled) notice.append(element("strong", fixture ? "Ensayo local de lecturas" : "Lecturas autorizadas"),
    element("p", execution.notice));
  else notice.append(element("strong", "Preflight local, sin conexión"),
    element("p", "Aquí solo se guardan borradores y se comprueban campos locales. No se contacta una base remota ni se valida TLS, identidad, permisos o datos."),
    element("p", "No hay proveedor/driver, almacén seguro, destino autorizado ni catálogo de consultas elegidos. En el campo de credenciales solo se acepta un ID `secret-ref:…`; no pegues contraseñas ni cadenas de conexión."));

  const layout = element("div", null, "remote-db-layout");
  layout.append(remoteDbPublicationPanel(catalogResult, execution, providers, signal, () => {
    publicationEpoch++;
    readinessSnapshot = null;
    results.replaceChildren();
    resetReading(savedId ? byProfileId.get(savedId) : null);
    readStatus.textContent = "El catálogo cambió. Vuelve a cargar sus consultas y revisa de nuevo.";
  }, route).card);
  const profileCard = element("section", null, "remote-db-card");
  const profileHeading = element("h3", "Perfiles locales");
  const selectLabel = element("label", "Perfil", "code-field");
  const select = element("select");
  select.setAttribute("aria-label", "Seleccionar perfil local");
  const profileList = element("ul", null, "remote-db-profile-list");
  const status = element("p", "", "remote-db-status");
  status.setAttribute("role", "status");
  status.setAttribute("aria-live", "polite");
  selectLabel.append(select);
  profileCard.append(profileHeading, selectLabel, profileList, status);

  const editorCard = element("section", null, "remote-db-card");
  const form = element("form", null, "remote-db-form");
  const profileFields = {
    id: remoteDbField("ID local", "id", "text", { maxLength: 48, placeholder: "ej. ventas-prod" }),
    name: remoteDbField("Nombre", "name", "text", { maxLength: 100, placeholder: "Ventas, lectura" }),
    providerId: remoteDbField("Proveedor / driver", "providerId", "text", { maxLength: 128, placeholder: "Selecciona un proveedor" }),
    host: remoteDbField("Host", "host", "text", { maxLength: 253, placeholder: "Sin completar" }),
    port: remoteDbField("Puerto", "port", "number", { min: 1, max: 65535, step: 1, placeholder: "Sin completar" }),
    database: remoteDbField("Base", "database", "text", { maxLength: 128, placeholder: "Sin completar" }),
    tlsServerName: remoteDbField("Nombre esperado del certificado TLS", "tlsServerName", "text", { maxLength: 253, placeholder: "Sin completar" })
  };
  const providerInput = profileFields.providerId.input;
  providerInput.id = "remote-db-provider-select";
  providerInput.setAttribute("aria-label", "Proveedor del perfil");
  if (providers.length) {
    const providerOptions = element("datalist");
    providerOptions.id = "remote-db-known-providers";
    providerOptions.append(...providers.map(provider => option(provider.providerId, provider.label)));
    providerInput.setAttribute("list", providerOptions.id);
    profileFields.providerId.group.append(providerOptions);
  }
  const providerNotice = element("p", "Selecciona un proveedor para ver su alcance.", "muted compact");
  providerNotice.id = "remote-db-profile-provider-notice";
  const registry = element("section", null, "remote-db-card remote-db-provider-registry");
  registry.id = "remote-db-provider-registry";
  registry.append(element("h3", "Proveedores y capacidades"));
  if (!providers.length) registry.append(element("p", "No hay adaptadores registrados en este entorno.", "muted compact"));
  for (const provider of providers) {
    const card = element("article", null, "remote-db-provider-card");
    card.dataset.providerId = provider.providerId;
    card.append(element("h4", provider.label), element("p", provider.providerId, "muted compact"));
    const operations = provider.grantedOperations ?? [];
    card.append(element("p", operations.length
      ? `Operaciones concedidas por el host: ${operations.map(value => value === "SchemaRead" ? "lectura de esquema" : value === "DataRead" ? "lectura de datos" : value).join(", ")}.`
      : "Sin operaciones concedidas por el host.", "compact"));
    if (provider.fixture) card.append(element("p", `Muestra sintética: ${provider.fixture.host}:${provider.fixture.port} · ${provider.fixture.database} · TLS ${provider.fixture.tlsServerName}.`, "muted compact"));
    registry.append(card);
  }
  layout.append(registry);
  const credentialReference = remoteDbField("Referencia opaca al almacén seguro (opcional)", "credentialReference", "password", { maxLength: 140, placeholder: "secret-ref:identificador" });
  credentialReference.input.autocomplete = "new-password";
  const credentialHint = element("p", "Solo se acepta una referencia `secret-ref:…`, nunca una contraseña. Se guarda el identificador opaco en el estado local y no se devuelve en la interfaz. Vacío conserva una referencia ya guardada.", "muted compact");
  const clearCredentialLabel = element("label", null, "check-label");
  const clearCredential = element("input");
  clearCredential.type = "checkbox";
  clearCredential.disabled = true;
  clearCredentialLabel.append(clearCredential, document.createTextNode(" Quitar la referencia guardada"));
  let referencePresent = false;
  const profileGrid = element("div", null, "remote-db-fields");
  for (const item of Object.values(profileFields)) profileGrid.append(item.group);
  profileGrid.append(providerNotice);
  profileGrid.append(credentialReference.group, credentialHint, clearCredentialLabel);

  const tlsNote = element("p", "TLS obligatorio; la validación del certificado no se puede desactivar. Un proveedor real debe comprobar el certificado y el nombre esperado al abrir la conexión.", "muted compact");
  const operationGrid = element("div", null, "remote-db-operations");
  const schema = remoteDbOperationCard("schemaRead", "Lectura de esquema", false, null);
  const data = remoteDbOperationCard("dataRead", "Lectura de datos", false, null);
  operationGrid.append(schema.card, data.card);

  const save = element("button", "Guardar borrador local");
  save.type = "submit";
  const newDraft = element("button", "Nuevo perfil", "secondary");
  newDraft.type = "button";
  const reloadDraft = element("button", "Recargar versión guardada", "secondary");
  reloadDraft.type = "button";
  reloadDraft.hidden = true;
  const preflight = element("button", "Revisar disponibilidad", "secondary");
  preflight.type = "button";
  preflight.disabled = true;
  const actions = element("div", null, "remote-db-actions");
  actions.append(save, newDraft, preflight, reloadDraft);
  const results = element("div", null, "remote-db-results");
  results.setAttribute("aria-live", "polite");
  form.append(profileGrid, tlsNote, operationGrid, actions, results);
  editorCard.append(element("h3", "Configuración de borrador"), form);
  layout.append(profileCard, editorCard);
  host.append(notice, layout);

  const readCard = element("section", null, "remote-db-card remote-db-read");
  const readStatus = element("p", "", "remote-db-status");
  readStatus.setAttribute("role", "status");
  const sample = element("button", "Preparar perfil de ejemplo", "secondary");
  const sampleProvider = element("select");
  sampleProvider.id = "remote-db-sample-provider-select";
  const sampleProviders = providers.filter(provider => provider.fixture);
  sampleProvider.append(option("", "Selecciona proveedor de muestra"), ...sampleProviders.map(provider => option(provider.providerId, `${provider.label} · ${provider.providerId}`)));
  const loadQueries = element("button", "Ver consultas autorizadas", "secondary");
  const execute = element("button", "Ejecutar lectura");
  const cancelExecute = element("button", "Solicitar cancelación", "secondary");
  cancelExecute.id = "remote-db-cancel-execute";
  cancelExecute.hidden = true;
  const review = element("button", "Revisar consulta", "secondary");
  review.id = "remote-db-review";
  execute.id = "remote-db-execute";
  for (const button of [sample, loadQueries, review, execute, cancelExecute]) button.type = "button";
  const operationName = { SchemaRead: "Esquema", DataRead: "Datos" };
  const operationSelect = element("select");
  const querySelect = element("select");
  const operationLabel = element("label", "Operación", "code-field");
  const queryLabel = element("label", "Consulta", "code-field");
  operationLabel.append(operationSelect);
  queryLabel.append(querySelect);
  const parameters = element("div", null, "remote-db-fields");
  parameters.id = "remote-db-parameters";
  const catalogVersion = element("p", "Proveedor, catálogo y versión: sin revisar", "muted compact");
  catalogVersion.id = "remote-db-catalog-version";
  const effectiveLimits = element("p", "", "muted compact");
  const reviewedSummary = element("div", null, "remote-db-notice");
  const readResult = element("div", null, "remote-db-read-result");
  const readActions = element("div", null, "remote-db-actions");
  readActions.append(operationLabel, loadQueries, queryLabel, review, execute, cancelExecute);
  execute.disabled = true;
  readCard.append(element("h3", fixture ? "Ensayo en fixture local" : "Lectura autorizada"), catalogVersion, effectiveLimits, reviewedSummary);
  if (sampleProviders.length) {
    const sampleProviderLabel = element("label", "Proveedor de muestra", "code-field");
    sampleProviderLabel.append(sampleProvider);
    readCard.append(sampleProviderLabel, sample);
  }
  readCard.append(readActions, parameters, readStatus, readResult);
  if (execution.enabled) host.append(readCard);
  let queries = [];
  let parameterInputs = [];
  let catalogGrant = null;
  let reviewed = null;
  let readinessSnapshot = null;
  let activeExecution = null;

  const textInputs = Object.values(profileFields).map(item => item.input).filter(Boolean);
  textInputs.push(credentialReference.input);
  for (const operation of [schema, data]) {
    textInputs.push(operation.catalog.input);
    textInputs.push(...Object.values(operation.controls).map(item => item.input));
  }
  function renderControls() {
    form.setAttribute("aria-busy", String(busy));
    select.disabled = busy;
    for (const button of profileList.querySelectorAll("button")) button.disabled = busy;
    for (const input of textInputs) input.disabled = busy;
    profileFields.id.input.readOnly = currentId !== null;
    clearCredential.disabled = busy || !referencePresent;
    for (const operation of [schema, data]) {
      operation.toggle.disabled = busy;
      for (const field of Object.values(operation.controls)) field.input.disabled = busy || !operation.toggle.checked;
    }
    save.disabled = newDraft.disabled = reloadDraft.disabled = busy;
    preflight.disabled = busy || !savedId;
    if (execution.enabled) {
      readCard.setAttribute("aria-busy", String(busy));
      sample.disabled = busy;
      sampleProvider.disabled = busy;
      operationSelect.disabled = busy || !savedId || !operationSelect.value;
      loadQueries.disabled = operationSelect.disabled;
      querySelect.disabled = busy || queries.length === 0;
      review.disabled = busy || !savedId || !querySelect.value || !catalogGrant;
      execute.disabled = busy || !reviewed || !reviewed.reviewToken;
      cancelExecute.hidden = activeExecution === null;
      cancelExecute.disabled = activeExecution === null || activeExecution.controller.signal.aborted;
      for (const { input } of parameterInputs) input.disabled = busy;
    }
  }

  function invalidatePreflight() {
    savedId = null;
    readinessSnapshot = null;
    results.replaceChildren();
    resetReading();
    renderControls();
  }
  for (const input of textInputs) input.addEventListener("input", () => {
    if (remoteDbLooksSecret(input.value, input === credentialReference.input) || input !== credentialReference.input && /^secret-ref:/i.test(input.value.trim())) {
      input.value = "";
      status.textContent = "Se detectó texto que parece una credencial. El campo se limpió y no se guardará.";
    }
    invalidatePreflight();
  });
  for (const toggle of [schema.toggle, data.toggle]) toggle.addEventListener("change", invalidatePreflight);

  function refreshProfiles(selectedId = "") {
    select.replaceChildren(option("", "Nuevo perfil"));
    profileList.replaceChildren();
    for (const profile of profiles) {
      select.append(option(profile.id, profile.name));
      const item = element("li");
      const button = element("button", profile.name, "secondary");
      button.type = "button";
      button.addEventListener("click", () => {
        if (busy) return;
        select.value = profile.id;
        loadSelected(profile.id);
      });
      item.append(button);
      profileList.append(item);
    }
    select.value = selectedId;
  }

  function resetEditor(profile = null) {
    readinessSnapshot = null;
    currentId = profile?.id ?? null;
    savedId = profile?.id ?? null;
    for (const [key, field] of Object.entries(profileFields)) if (field.input) field.input.value = profile?.[key] ?? "";
    sampleProvider.value = "";
    updateProviderNotice();
    credentialReference.input.value = "";
    referencePresent = profile?.hasCredentialReference === true;
    clearCredential.checked = false;
    schema.toggle.checked = profile?.schemaReadEnabled === true;
    data.toggle.checked = profile?.dataReadEnabled === true;
    schema.catalog.input.value = profile?.schemaCatalogId ?? "";
    data.catalog.input.value = profile?.dataCatalogId ?? "";
    for (const [control, field] of Object.entries(schema.controls)) field.input.value = profile?.schemaReadLimits?.[control] ?? ({ maxRows: 100, maxBytes: 1048576, timeoutSeconds: 30, maxConcurrency: 1 })[control];
    for (const [control, field] of Object.entries(data.controls)) field.input.value = profile?.dataReadLimits?.[control] ?? ({ maxRows: 100, maxBytes: 1048576, timeoutSeconds: 30, maxConcurrency: 1 })[control];
    reloadDraft.hidden = true;
    resetReading(profile);
    renderControls();
    results.replaceChildren();
    status.textContent = profile ? (referencePresent ? "Perfil local cargado. Tiene una referencia opaca oculta." : "Perfil local cargado sin referencia de credencial.")
      : "Nuevo borrador sin guardar.";
  }

  function loadSelected(id) {
    const profile = byProfileId.get(id) ?? null;
    resetEditor(profile);
  }

  function operationInput(control) {
    const values = Object.fromEntries(Object.entries(control.controls).map(([key, field]) => [key, field.input.value.trim() ? Number(field.input.value) : null]));
    if (Object.values(values).some(value => !Number.isInteger(value) || value < 1)) return null;
    return { enabled: control.toggle.checked, ...values };
  }

  function inputBody() {
    const schemaInput = operationInput(schema);
    const dataInput = operationInput(data);
    if (!schemaInput || !dataInput) return null;
    const values = Object.fromEntries(Object.entries(profileFields).filter(([, field]) => field.input).map(([key, field]) => [key, field.input.value.trim()]));
    const referenceValue = credentialReference.input.value.trim();
    const catalogValues = [schema.catalog.input.value.trim(), data.catalog.input.value.trim()];
    if (Object.values(values).some(value => remoteDbLooksSecret(value) || /^secret-ref:/i.test(value))
        || catalogValues.some(value => remoteDbLooksSecret(value) || /^secret-ref:/i.test(value)) || remoteDbLooksSecret(referenceValue, true)
        || clearCredential.checked && referenceValue) return null;
    if (referenceValue && !/^secret-ref:[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(referenceValue)) return null;
    const portValue = values.port === "" ? null : Number(values.port);
    return { ...values, id: currentId ?? values.id, expectedRevision: currentId ? byProfileId.get(currentId).revision : 0,
      port: portValue, credentialReferenceMode: referenceValue ? "Replace" : clearCredential.checked ? "Clear" : "Keep",
      credentialReference: referenceValue ? { id: referenceValue } : null,
      schemaCatalogId: schema.catalog.input.value.trim() || null, dataCatalogId: data.catalog.input.value.trim() || null,
      schemaRead: schemaInput, dataRead: dataInput };
  }

  function renderReadiness(report) {
    results.replaceChildren();
    const titles = { SchemaRead: "Lectura de esquema", DataRead: "Lectura de datos" };
    for (const operation of report.operations ?? []) {
      const card = element("section", null, "remote-db-card remote-db-result");
      card.dataset.status = operation.status;
      card.append(element("h3", titles[operation.operation] ?? operation.operation));
      const statusText = operation.status === "disabled" ? "Deshabilitada en este perfil"
        : operation.status === "blocked" ? "Bloqueada por requisitos pendientes"
          : operation.status === "fixture-ready" ? "Ensayo local disponible"
          : operation.status === "provider-ready" ? "Lectura autorizada para este perfil"
            : "Lista para validación del proveedor, no conectada";
      card.append(badge(statusText, operation.status === "blocked" ? "warning" : ""));
      if (operation.checks?.length) {
        const list = element("ul", null, "remote-db-checks");
        for (const check of operation.checks) list.append(element("li", (check.passed ? "✓ " : "• ") + check.message));
        card.append(list);
      }
      if (operation.catalog?.length) {
        card.append(element("h4", "Lecturas autorizadas disponibles"));
        const catalog = element("ul", null, "remote-db-checks");
        for (const query of operation.catalog) catalog.append(element("li", `${query.id} · máximo ${query.maxRows} filas / ${query.maxBytes} bytes`));
        card.append(catalog);
        if (operation.catalogVersion) card.append(element("p",
          `${operation.catalogId} · versión ${operation.catalogVersion.slice(0, 12)}`, "compact muted"));
        if (["fixture-ready", "provider-ready"].includes(operation.status) && operation.catalogVersion) {
          const selectReads = element("button", operation.operation === "SchemaRead"
            ? "Seleccionar lecturas de esquema" : "Seleccionar lecturas de datos", "secondary");
          selectReads.type = "button";
          selectReads.addEventListener("click", () => {
            if (busy || savedId !== report.profileId || byProfileId.get(savedId)?.revision !== report.profileRevision) return;
            operationSelect.value = operation.operation;
            renderControls();
            loadQueries.click();
            readCard.scrollIntoView({ block: "start" });
          });
          card.append(selectReads);
        }
      }
      results.append(card);
    }
    if (report.remainingRequirements?.length) {
      const remaining = element("section", null, "remote-db-card remote-db-result");
      remaining.append(element("h3", "Pendiente para una base remota real"));
      const list = element("ul", null, "remote-db-checks");
      for (const item of report.remainingRequirements) list.append(element("li", item));
      remaining.append(list);
      results.append(remaining);
    }
    results.prepend(element("p", report.notice, "remote-db-notice"));
  }

  function showQuery() {
    invalidateReview();
    parameters.replaceChildren();
    readResult.replaceChildren();
    const query = queries.find(item => item.id === querySelect.value);
    parameterInputs = (query?.parameters ?? []).map(parameter => {
      const { kind, name, maxLength, minimum, maximum } = parameter;
      if (kind === "Boolean") {
        const input = element("select");
        input.append(option("true", "Sí"), option("false", "No"));
        const group = element("label", name, "code-field");
        group.append(input);
        parameters.append(group);
        return { kind, name, input };
      }
      const field = remoteDbField(name === "region" ? "Región" : name, name, kind === "Integer" ? "number" : "text",
        { maxLength, min: minimum ?? undefined, max: maximum ?? undefined, step: kind === "Integer" ? 1 : undefined });
      parameters.append(field.group);
      return { kind, name, input: field.input };
    });
    effectiveLimits.textContent = query ? `Límites efectivos: ${query.maxRows} filas, ${query.maxBytes} bytes, ${query.timeoutSeconds} s y ${query.maxConcurrency} lecturas simultáneas.` : "";
    renderControls();
  }

  function invalidateReview() {
    reviewed = null;
    reviewedSummary.replaceChildren();
    readResult.replaceChildren();
  }

  function clearQueries() {
    queries = [];
    catalogGrant = null;
    catalogVersion.textContent = "";
    querySelect.replaceChildren(option("", "Seleccionar consulta"));
    showQuery();
  }

  function resetReading(profile) {
    if (!execution.enabled) return;
    const provider = profile?.providerId ? providersById.get(profile.providerId) : null;
    const grants = provider?.grantedOperations ?? (!providers.length ? execution.grantedOperations ?? [] : []);
    const allowed = [profile?.schemaReadEnabled && "SchemaRead", profile?.dataReadEnabled && "DataRead"]
      .filter(operation => operation && grants.includes(operation));
    operationSelect.replaceChildren(...allowed.map(operation => option(operation, operationName[operation])));
    if (!allowed.length) operationSelect.append(option("", "Sin operaciones disponibles"));
    readStatus.textContent = !profile ? "Guarda el perfil para consultar sus operaciones."
      : allowed.length ? "Selecciona una operación para ver sus consultas."
        : "El perfil no tiene operaciones de lectura autorizadas.";
    clearQueries();
  }
  function updateProviderNotice() {
    const id = providerInput.value.trim();
    const provider = providersById.get(id);
    providerNotice.textContent = provider
      ? `${provider.label} · ${provider.grantedOperations?.map(value => operationName[value]).join(", ") || "sin operaciones concedidas por el host"}.`
      : id ? "Proveedor pendiente de registrar. Sus lecturas están deshabilitadas."
        : "Proveedor por definir.";
  }
  providerInput.addEventListener("input", updateProviderNotice);

  function renderReadResult(report) {
    const rows = report.rows ?? [];
    readResult.replaceChildren(element("p", `${rows.length} filas · ${report.bytesRead} bytes`, "muted"));
    if (rows.length === 0) return;
    const columns = [...new Set(rows.flatMap(row => Object.keys(row.values)))];
    const scroll = element("div", null, "remote-db-table-scroll");
    scroll.tabIndex = 0;
    scroll.setAttribute("role", "region");
    scroll.setAttribute("aria-label", "Resultados de la consulta");
    const table = element("table");
    const heading = element("tr");
    for (const column of columns) {
      const cell = element("th", column);
      cell.scope = "col";
      heading.append(cell);
    }
    table.append(element("thead"), element("tbody"));
    table.tHead.append(heading);
    for (const row of rows) {
      const line = element("tr");
      for (const column of columns) line.append(element("td", row.values[column] == null ? "—" : String(row.values[column])));
      table.tBodies[0].append(line);
    }
    scroll.append(table);
    readResult.append(scroll);
  }

  sample.addEventListener("click", () => {
    const chosenProvider = providersById.get(sampleProvider.value);
    const chosenFixture = chosenProvider?.fixture;
    if (!chosenFixture || busy) return;
    const existingSample = [...byProfileId.values()].find(profile => profile.id === "ensayo-local" && profile.providerId === chosenProvider.providerId);
    if (existingSample) {
      select.value = existingSample.id;
      loadSelected(existingSample.id);
      return;
    }
    select.value = "";
    resetEditor();
    providerInput.value = chosenProvider.providerId;
    for (const [key, value] of Object.entries(chosenFixture)) {
      if (profileFields[key]) profileFields[key].input.value = value ?? "";
    }
    const sampleId = byProfileId.has("ensayo-local") ? `ensayo-${chosenProvider.providerId}`.replace(/[^A-Za-z0-9_-]/g, "-").slice(0, 48) : "ensayo-local";
    profileFields.id.input.value = sampleId;
    profileFields.name.input.value = `Base de ejemplo · ${chosenProvider.label}`;
    updateProviderNotice();
    schema.catalog.input.value = chosenFixture.schemaCatalogId ?? "";
    data.catalog.input.value = chosenFixture.dataCatalogId ?? "";
    schema.toggle.checked = (chosenProvider.grantedOperations ?? []).includes("SchemaRead");
    data.toggle.checked = (chosenProvider.grantedOperations ?? []).includes("DataRead");
    renderControls();
    status.textContent = "Perfil de ejemplo preparado. Guarda el borrador para continuar.";
  });
  operationSelect.addEventListener("change", () => {
    clearQueries();
    readStatus.textContent = "Carga las consultas de la operación seleccionada.";
  });
  querySelect.addEventListener("change", showQuery);
  loadQueries.addEventListener("click", async () => {
    if (busy || !savedId || !operationSelect.value || signal.aborted) return;
    const id = savedId;
    const expectedRevision = byProfileId.get(id).revision;
    const operation = operationSelect.value;
    const epoch = publicationEpoch;
    const readinessMatches = readinessSnapshot?.profileId === id && readinessSnapshot.profileRevision === expectedRevision;
    const readyOperation = readinessMatches ? readinessSnapshot.operations?.find(item => item.operation === operation) : null;
    const query = new URLSearchParams({ operation, expectedRevision });
    busy = true;
    clearQueries();
    readStatus.textContent = "Cargando consultas autorizadas…";
    try {
      const report = await api(remoteDatabaseApi + "/profiles/" + encodeURIComponent(id) + "/queries?" + query, { signal });
      if (signal.aborted || savedId !== id || publicationEpoch !== epoch) return;
      if (report.profileId !== id || report.profileRevision !== expectedRevision || report.operation !== operation
          || report.providerId !== byProfileId.get(id)?.providerId
          || !Number.isInteger(report.catalogRevision) || report.catalogRevision < 0)
        throw new Error("La respuesta no corresponde al perfil y revisión solicitados.");
      if (readinessMatches && (!readyOperation || readyOperation.catalogRevision !== report.catalogRevision
          || readyOperation.catalogVersion !== report.catalogVersion))
        throw new Error("La revisión del catálogo cambió desde el diagnóstico. Revisa disponibilidad de nuevo.");
      if (report.queries.length) {
        if (!report.providerId || report.providerId !== byProfileId.get(id)?.providerId || !report.catalogId || !report.catalogVersion)
          throw new Error("El catálogo no identificó su proveedor y versión.");
        catalogGrant = { providerId: report.providerId, catalogId: report.catalogId, catalogVersion: report.catalogVersion,
          catalogRevision: report.catalogRevision };
        const details = element("details", null, "remote-db-catalog-details");
        details.append(element("summary", `${catalogGrant.providerId} · ${catalogGrant.catalogId} · versión ${catalogGrant.catalogVersion.slice(0, 12)}`),
          element("p", catalogGrant.catalogVersion, "compact muted"));
        catalogVersion.replaceChildren(details);
      }
      queries = report.queries;
      querySelect.replaceChildren(...queries.map(item => option(item.id, item.title ?? item.id)));
      showQuery();
      readStatus.textContent = queries.length ? "Selecciona una consulta y revisa los parámetros antes de autorizar la lectura." : "No hay consultas autorizadas.";
    } catch (error) {
      if (!signal.aborted && publicationEpoch === epoch) handleReadError(error);
    } finally {
      busy = false;
      if (!signal.aborted) renderControls();
    }
  });
  function readArguments() {
    const args = {};
    for (const { name, kind, input } of parameterInputs) {
      if (kind !== "Boolean" && (!input.value.trim() || !input.checkValidity())) throw new Error("Completa los parámetros dentro de sus límites.");
      const raw = input.value.trim();
      if (remoteDbLooksSecret(raw)) { input.value = ""; throw new Error("El parámetro parecía contener una credencial. Se limpió y no se envió."); }
      if (kind === "Integer" && !Number.isSafeInteger(Number(raw))) throw new Error("Indica un entero dentro del rango permitido.");
      args[name] = kind === "Integer" ? Number(raw) : kind === "Boolean" ? raw === "true" : raw;
    }
    return args;
  }
  function parametersChanged() {
    invalidateReview();
    renderControls();
    readStatus.textContent = "Revisa la consulta con los parámetros actuales.";
  }
  parameters.addEventListener("input", parametersChanged);
  parameters.addEventListener("change", parametersChanged);
  review.addEventListener("click", async () => {
    if (busy || !savedId || !querySelect.value || !catalogGrant || signal.aborted) return;
    const id = savedId;
    const expectedRevision = byProfileId.get(id).revision;
    const operation = operationSelect.value;
    const epoch = publicationEpoch;
    const queryId = querySelect.value;
    let args;
    try { args = readArguments(); } catch (error) { readStatus.textContent = error.message; return; }
    const catalogVersionValue = catalogGrant.catalogVersion;
    busy = true; invalidateReview(); renderControls();
    readStatus.textContent = "Revisando esta consulta y sus parámetros; aún no se ejecuta ni se abre conexión.";
    try {
      const report = await api(remoteDatabaseApi + "/profiles/" + encodeURIComponent(id) + "/review", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedRevision, operation, queryId, parameters: args, catalogVersion: catalogVersionValue, catalogRevision: catalogGrant.catalogRevision }), signal
      });
      if (signal.aborted || savedId !== id || publicationEpoch !== epoch) return;
      if (report.profileId !== id || report.profileRevision !== expectedRevision || report.operation !== operation
          || report.providerId !== catalogGrant.providerId || report.catalogId !== catalogGrant.catalogId
          || report.query?.id !== queryId || report.catalogVersion !== catalogVersionValue
          || !Number.isInteger(report.catalogRevision) || report.catalogRevision < 0
          || report.catalogRevision !== catalogGrant.catalogRevision)
        throw new Error("La revisión no corresponde exactamente a esta consulta.");
      reviewed = { ...report, queryId, parameters: args, catalogRevision: catalogGrant.catalogRevision };
      reviewedSummary.replaceChildren(badge("Consulta revisada", "good"));
      readStatus.textContent = "La revisión está lista para ejecutar.";
    } catch (error) { if (!signal.aborted && publicationEpoch === epoch) handleReadError(error); }
    finally { busy = false; if (!signal.aborted) renderControls(); }
  });
  execute.addEventListener("click", async () => {
    if (busy || !savedId || !querySelect.value || !reviewed?.reviewToken || signal.aborted) return;
    const id = savedId;
    const expectedRevision = byProfileId.get(id).revision;
    const operation = operationSelect.value;
    const epoch = publicationEpoch;
    const queryId = querySelect.value;
    const approved = reviewed;
    let args;
    try { args = readArguments(); } catch (error) { parametersChanged(); readStatus.textContent = error.message; return; }
    if (JSON.stringify(args) !== JSON.stringify(approved.parameters) || approved.profileId !== id
      || approved.profileRevision !== expectedRevision || approved.operation !== operation
      || approved.queryId !== queryId || approved.catalogVersion !== catalogGrant?.catalogVersion
      || approved.catalogRevision !== catalogGrant?.catalogRevision) {
      parametersChanged();
      return;
    }
    const execution = { controller: new AbortController(), cancelRequested: false };
    const abortForNavigation = () => execution.controller.abort();
    activeExecution = execution;
    signal.addEventListener("abort", abortForNavigation, { once: true });
    busy = true;
    renderControls();
    readResult.replaceChildren();
    readStatus.textContent = "Ejecutando lectura; puedes solicitar su cancelación.";
    try {
      const report = await api(remoteDatabaseApi + "/profiles/" + encodeURIComponent(id) + "/execute", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedRevision, operation, queryId, parameters: args, catalogVersion: approved.catalogVersion, catalogRevision: approved.catalogRevision, reviewToken: approved.reviewToken }),
        signal: execution.controller.signal
      });
      if (execution.controller.signal.aborted || signal.aborted || savedId !== id || publicationEpoch !== epoch) return;
      if (report.profileId !== id || report.profileRevision !== expectedRevision || report.operation !== operation || report.queryId !== queryId
          || report.providerId !== approved.providerId || report.catalogId !== approved.catalogId || report.catalogVersion !== approved.catalogVersion
          || !Number.isInteger(report.catalogRevision) || report.catalogRevision < 0
          || report.catalogRevision !== approved.catalogRevision)
        throw new Error("El resultado no corresponde a la consulta solicitada.");
      invalidateReview();
      renderReadResult(report);
      readStatus.textContent = report.notice ?? "Lectura terminada.";
    } catch (error) {
      if (execution.cancelRequested && !signal.aborted) {
        invalidateReview();
        readStatus.textContent = "Se solicitó cancelar la lectura. El driver puede tardar en reaccionar o haber terminado antes de recibir la solicitud; revisa su estado en Auditoría.";
      } else if (!signal.aborted && publicationEpoch === epoch) handleReadError(error);
    } finally {
      signal.removeEventListener("abort", abortForNavigation);
      if (activeExecution === execution) activeExecution = null;
      busy = false;
      if (!signal.aborted) renderControls();
    }
  });
  cancelExecute.addEventListener("click", () => {
    const execution = activeExecution;
    if (!execution || execution.cancelRequested || execution.controller.signal.aborted || signal.aborted) return;
    execution.cancelRequested = true;
    invalidateReview();
    readStatus.textContent = "Se solicitó cancelar la lectura. No se confirma aquí la detención física del driver.";
    cancelExecute.disabled = true;
    execution.controller.abort();
  });

  function handleReadError(error) {
    if (error.status === 409) {
      invalidatePreflight();
      reloadDraft.hidden = false;
      readStatus.textContent = "El perfil o catálogo cambió. La revisión fue descartada; recarga y revisa de nuevo.";
      return;
    }
    if (error.status === 403) clearQueries();
    readStatus.textContent = error.status === 403 ? "Esta operación no está autorizada para el perfil o el host."
      : error.status === 400 ? "La consulta o sus parámetros no cumplen el contrato autorizado."
        : error.status === 503 ? "El servicio de lectura no está disponible en este entorno."
          : error.message;
  }

  select.addEventListener("change", () => { if (!busy) loadSelected(select.value); });
  newDraft.addEventListener("click", () => {
    if (busy) return;
    select.value = "";
    resetEditor(null);
  });
  clearCredential.addEventListener("change", invalidatePreflight);
  reloadDraft.addEventListener("click", async () => {
    if (busy || signal.aborted) return;
    const id = currentId;
    busy = true;
    renderControls();
    try {
      const result = await api(remoteDatabaseApi + "/profiles", { signal });
      if (signal.aborted) return;
      profiles = result.profiles ?? [];
      byProfileId.clear();
      for (const profile of profiles) byProfileId.set(profile.id, profile);
      refreshProfiles(id ?? "");
      loadSelected(id);
    } catch {
      if (!signal.aborted) status.textContent = "No se pudo recargar la versión guardada. El borrador sigue en pantalla.";
    } finally {
      busy = false;
      if (!signal.aborted) renderControls();
    }
  });
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (busy || signal.aborted) return;
    const body = inputBody();
    if (!body) {
      status.textContent = "Revisa los campos. No se enviaron valores que parezcan credenciales ni límites incompletos.";
      return;
    }
    if (clearCredential.checked && !window.confirm("Se quitará solo la referencia guardada. No se revocará ni borrará el secreto del almacén. ¿Continuar?")) return;
    const id = currentId;
    busy = true;
    renderControls();
    status.textContent = "Guardando borrador local…";
    results.replaceChildren();
    try {
      const path = remoteDatabaseApi + "/profiles" + (id ? "/" + encodeURIComponent(id) : "");
      const saved = await api(path, {
        method: id ? "PUT" : "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal
      });
      if (signal.aborted) return;
      byProfileId.set(saved.id, saved);
      profiles = [...byProfileId.values()].sort((left, right) => left.name.localeCompare(right.name, "es"));
      refreshProfiles(saved.id);
      resetEditor(saved);
      status.textContent = "Borrador guardado localmente" + (saved.hasCredentialReference ? "; la referencia quedó oculta." : ". No se abrió una conexión.");
    } catch (error) {
      if (signal.aborted) return;
      if (error.status === 409) {
        status.textContent = id ? "El perfil cambió en otra pestaña. Recarga la versión guardada para volver a editar."
          : "Ya existe un perfil con ese ID. Elige otro para guardar este borrador.";
        reloadDraft.hidden = !id;
      } else status.textContent = "No se guardó el perfil. Revisa los campos y el almacenamiento local.";
    } finally {
      busy = false;
      if (!signal.aborted) renderControls();
    }
  });
  preflight.addEventListener("click", async () => {
    if (busy || !savedId || signal.aborted) return;
    const id = savedId;
    const revision = byProfileId.get(id).revision;
    const epoch = publicationEpoch;
    busy = true;
    renderControls();
    status.textContent = "Revisando configuración local, proveedor, permisos y lecturas disponibles. No se contacta el servidor de base.";
    results.replaceChildren();
    try {
      const report = await api(remoteDatabaseApi + "/profiles/" + encodeURIComponent(id) + "/readiness?expectedRevision=" + revision, {
        signal
      });
      if (signal.aborted || savedId !== id || publicationEpoch !== epoch) return;
      if (report.profileId !== id || report.profileRevision !== revision || report.remoteConnectionAttempted !== false
          || !(report.operations ?? []).every(item => Number.isInteger(item.catalogRevision) && item.catalogRevision >= 0))
        throw new Error("Respuesta de preflight local distinta de la solicitada.");
      readinessSnapshot = report;
      renderReadiness(report);
      status.textContent = "Diagnóstico de disponibilidad terminado.";
    } catch (error) {
      if (signal.aborted || publicationEpoch !== epoch) return;
      if (error.status === 409) {
        savedId = null;
        reloadDraft.hidden = false;
        status.textContent = "El perfil cambió en otra pestaña. Recarga la versión guardada antes de comprobarlo.";
      } else status.textContent = "No se pudo ejecutar el preflight local.";
    } finally {
      busy = false;
      if (!signal.aborted) renderControls();
    }
  });

  refreshProfiles();
  resetEditor(null);
  if (route.has("revisionPerfil")) {
    const profile = byProfileId.get(route.get("perfil"));
    if (profile && String(profile.revision) === route.get("revisionPerfil")) {
      select.value = profile.id;
      loadSelected(profile.id);
      status.textContent = "Revisión " + profile.revision + " del perfil registrado en auditoría.";
      status.classList.add("operation-audit-target");
      status.tabIndex = -1;
      status.focus();
    } else {
      status.textContent = "La revisión solicitada del perfil ya no está disponible. Consulta su registro en Auditoría.";
    }
  }
}
