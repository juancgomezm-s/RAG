"use strict";

const byId = id => document.getElementById(id);
const state = { workspace: null, querying: false, operating: false, evidenceRequest: null,
  reviewRequest: null, reviewPreferred: null, pendingReview: null, libraryFeedbackRoute: null,
  knowledgeEnabled: false, queryGeneration: 0, activeSearch: null, displayedResult: false, federatedSearch: null };
const dateFormat = new Intl.DateTimeFormat("es-MX", { dateStyle: "medium", timeStyle: "short" });
const pages = [...document.querySelectorAll("[data-page]")];
const navigation = [...document.querySelectorAll("[data-nav]")];
const maintenanceNavigation = [...document.querySelectorAll("[data-maintenance-nav]")];
const maintenanceSections = [...document.querySelectorAll("[data-maintenance-section]")];
const modes = { synthesis: "Síntesis con citas", lexical: "Por palabras", hybrid: "Híbrida", answer: "Pasajes seleccionados" };
const statusLabel = {
  Answered: "Respuesta con evidencia", Partial: "Respuesta parcial", InsufficientEvidence: "Evidencia insuficiente",
  Results: "Resultados", NoResults: "Sin resultados", EnCurso: "En curso", Resuelta: "Resuelta",
  Pendiente: "Pendiente", Parcial: "Parcial", Bloqueada: "Bloqueada", Fallida: "Fallida",
  Cancelada: "Cancelada", Obsoleta: "Obsoleta"
};

function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined && text !== null) node.textContent = text;
  if (className) node.className = className;
  return node;
}

function badge(label, tone = "") {
  return element("span", label, tone ? "badge " + tone : "badge");
}

function option(value, label) {
  const node = element("option", label);
  node.value = value;
  return node;
}

function date(value) {
  return value ? dateFormat.format(new Date(value)) : "—";
}

function currentQueryParameters() {
  return { query: byId("query").value.trim(), mode: byId("mode").value, resultId: byId("scope").value || null,
    expandDocxTableRows: !byId("docx-row-label").hidden && byId("docx-row").checked,
    docxRowMaxSegments: !byId("docx-row-label").hidden && byId("docx-row").checked ? Number(byId("docx-row-segments").value) : 3,
    docxRowMaxUtf8Bytes: !byId("docx-row-label").hidden && byId("docx-row").checked ? Number(byId("docx-row-bytes").value) : 6500,
    maxQueryTerms: !byId("docx-row-label").hidden ? Number(byId("query-terms").value) : 16 };
}

function sameQueryParameters(left, right) {
  return left?.query === right?.query && left?.mode === right?.mode && left?.resultId === right?.resultId && left?.expandDocxTableRows === right?.expandDocxTableRows && left?.docxRowMaxSegments === right?.docxRowMaxSegments && left?.docxRowMaxUtf8Bytes === right?.docxRowMaxUtf8Bytes && left?.maxQueryTerms === right?.maxQueryTerms;
}

function invalidateQueryDisplay() {
  if (state.workspace?.mode === "federated") {
    const hasFederatedWork = state.federatedSearch?.hasActiveRequest() || byId("results").childNodes.length > 0;
    if (hasFederatedWork) state.federatedSearch?.invalidate("Cambiaste la consulta o el modo. Vuelve a consultar para ver resultados vigentes.");
    return;
  }
  state.queryGeneration += 1;
  if (state.activeSearch?.kind === "points") {
    state.activeSearch.controller.abort(); state.activeSearch = null; state.querying = false;
  }
  const hasResult = state.displayedResult || byId("results").childNodes.length > 0;
  const hasSearch = state.activeSearch !== null;
  if (!hasResult && !hasSearch) return;
  state.displayedResult = false;
  byId("results").replaceChildren();
  state.evidenceRequest?.abort();
  state.evidenceRequest = null;
  byId("evidence-body").textContent = "Abre una cita para inspeccionar el original.";
  byId("query-status").textContent = hasSearch
    ? "Cambiaste los par\u00e1metros durante la consulta. El resultado anterior se descartar\u00e1; vuelve a consultar cuando termine."
    : "Los par\u00e1metros cambiaron. Consulta de nuevo para ver los pasajes vigentes.";
}

function setKnowledgeEnabled(enabled) {
  state.knowledgeEnabled = enabled === true;
  const nav = byId("knowledge-nav");
  if (nav) nav.hidden = !state.knowledgeEnabled;
  const tools = byId("knowledge-tools");
  if (tools) tools.hidden = !state.knowledgeEnabled;
  if (!state.knowledgeEnabled) {
    clearDocumentKnowledge();
    const context = byId("context-surface");
    const evaluations = byId("evaluations-surface");
    if (context) context.hidden = true;
    if (evaluations) evaluations.hidden = true;
  }
}

function setFederatedShell(enabled) {
  const panel = byId("federated-library-search");
  panel.hidden = !enabled;
  byId("scope-control").hidden = enabled;
  byId("save-review-label").hidden = enabled;
  byId("open-sources").hidden = enabled;
  byId("query-intro-description").textContent = enabled
    ? "Busca en las bibliotecas permitidas por este host. Los resultados quedan separados por biblioteca y publicación; no se genera una síntesis."
    : "Pregunta sobre las fuentes disponibles y abre las citas para comprobar cada respuesta.";
  byId("query").maxLength = enabled ? 512 : 2048;
  byId("query-hint").textContent = enabled
    ? "Escribe una consulta de hasta 512 caracteres. Las posiciones y límites se muestran por biblioteca, sin un ranking combinado."
    : "Usa hasta 16 términos distintos. Conserva los nombres o identificadores relevantes.";
  byId("workspace-kind").textContent = enabled ? "Consulta federada local" : "Espacio local";
  for (const link of navigation) {
    if (enabled) link.hidden = link.dataset.nav !== "consulta";
    else if (link.id !== "knowledge-nav") link.hidden = false;
  }
}

function ensureFederatedSearch() {
  if (state.federatedSearch || !window.federatedLibrarySearch?.create) return state.federatedSearch;
  state.federatedSearch = window.federatedLibrarySearch.create({
    panel: byId("federated-library-search"),
    librarySelect: byId("federated-library-search-list"),
    modeSelect: byId("mode"),
    queryInput: byId("query"),
    submitButton: byId("submit"),
    cancelButton: byId("federated-query-cancel"),
    queryStatus: byId("query-status"),
    results: byId("results"),
    evidenceBody: byId("evidence-body"),
    evidenceTitle: byId("evidence-title"),
    status: byId("federated-library-search-status"),
    requestJson: api,
    onCatalogChanged: () => renderModes()
  });
  return state.federatedSearch;
}

async function api(path, options) {
  const response = await fetch(path, { ...options, headers: { Accept: "application/json", ...options?.headers } });
  if (!response.ok) {
    const problem = await response.json().catch(() => null);
    const error = new Error(problem?.message ?? problem?.error ?? "La solicitud no pudo completarse. Código " + response.status + ".");
    error.status = response.status;
    error.code = problem?.error ?? problem?.code ?? null;
    throw error;
  }
  return response.json();
}

function navigationRoute() {
  const hash = location.hash.slice(1);
  const separator = hash.indexOf("?");
  const page = separator < 0 ? hash : hash.slice(0, separator);
  return { page, params: new URLSearchParams(separator < 0 ? "" : hash.slice(separator + 1)) };
}

function maintenanceType(params) {
  const requested = params.get("tipo");
  return ["documentos", "codigo", "repositorios", "bases-remotas", "conectores", "inferencia", "busqueda-web", "auditoria", "estado"].includes(requested) ? requested : "documentos";
}

function isMaintenanceDocumentView(view) {
  const route = resolveNavigationRoute();
  return route.page === "mantenimientos" && maintenanceType(route.params) === "documentos"
    && route.params.get("vista") === view;
}

function legacyMaintenanceType(page, params) {
  if (page !== "fuentes") return null;
  const requested = params.get("tipo");
  if (["documentos", "codigo", "repositorios"].includes(requested)) return requested;
  if (["repo", "repositorio", "repository", "repositoryId", "repoId"].some(name => params.has(name))) return "repositorios";
  if (/^repo:/i.test(params.get("source") ?? "")) return "repositorios";
  if (["doc", "docrev", "snapshot"].some(name => params.has(name))) return "documentos";
  if (["codigo", "config"].some(name => params.has(name))) return "codigo";
  return null;
}

function resolveNavigationRoute() {
  const route = navigationRoute();
  const type = legacyMaintenanceType(route.page, route.params);
  if (!type) return route;
  const params = new URLSearchParams(route.params);
  params.set("tipo", type);
  const hash = "#mantenimientos?" + params.toString();
  if (location.hash !== hash) {
    history.replaceState(history.state, "", location.pathname + location.search + hash);
  }
  return { page: "mantenimientos", params };
}

function loadRouteModules(page, params) {
  if (state.workspace?.mode === "federated") return;
  const operationsStatusActive = page === "mantenimientos" && maintenanceType(params) === "estado";
  if (!operationsStatusActive) clearOperationsStatus();
  byId("library-feedback").hidden = state.libraryFeedbackRoute !== location.hash;
  renderMaintenanceLibraryAccess();
  renderLibraryControls();
  if (page === "revision") void loadReviews(params);
  else if (state.reviewRequest) {
    state.reviewRequest.abort();
    state.reviewRequest = null;
    clearReview();
  }
  if (page === "campanas") void loadCampaigns(params);
  else clearCampaignPage();
  if (page === "codigo") void loadCode(params);
  else clearCodePage();
  if (page === "conocimiento") void loadDocumentKnowledge(params);
  else clearDocumentKnowledge();
  if (page === "contexto-documental") void loadDocumentContext(params);
  else clearDocumentContext();
  if (page === "evaluaciones-documentales") void loadDocumentEvaluations(params);
  else clearDocumentEvaluations();

  if (!(page === "mantenimientos" && maintenanceType(params) === "conectores")) { clearConnectorsMaintenance(); clearHttpApiMaintenance(); }
  if (!(page === "mantenimientos" && maintenanceType(params) === "inferencia")) clearInferenceMaintenance();
  if (!(page === "mantenimientos" && maintenanceType(params) === "busqueda-web")) clearWebSearchMaintenance();
  if (page === "mantenimientos") {
    const type = maintenanceType(params);
    for (const link of maintenanceNavigation) {
      if (link.dataset.maintenanceNav === type) link.setAttribute("aria-current", "page");
      else link.removeAttribute("aria-current");
    }
    for (const panel of maintenanceSections) {
      panel.hidden = panel.dataset.maintenanceSection !== type;
    }
    if (type === "documentos") {
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearRepositorySources();
      void loadDocumentMaintenance(params);
      void loadSnapshotFixtures(params);
    } else if (type === "codigo") {
      clearRemoteDatabaseMaintenance();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadManagedSources(params);
    } else if (type === "bases-remotas") {
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadRemoteDatabaseMaintenance(params);
    } else if (type === "conectores") {
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadConnectorsMaintenance(params);
      void loadHttpApiMaintenance();
    } else if (type === "inferencia") {
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadInferenceMaintenance();
    } else if (type === "busqueda-web") {
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadWebSearchMaintenance();
    } else if (type === "auditoria") {
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadOperationsAudit();
    } else if (type === "estado") {
      clearOperationsAudit();
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      clearRepositorySources();
      void loadOperationsStatus();
    } else {
      clearRemoteDatabaseMaintenance();
      clearManagedSources();
      clearDocumentMaintenance();
      clearSnapshotFixtures();
      void loadRepositorySources(params, { maintenance: true });
    }
  } else {
    clearOperationsAudit();
    clearRemoteDatabaseMaintenance();
    for (const link of maintenanceNavigation) link.removeAttribute("aria-current");
    clearManagedSources();
    clearDocumentMaintenance();
    clearSnapshotFixtures();
    if (page === "fuentes") {
      void loadManagedSourceInventory();
      void loadRepositorySources(params, { maintenance: false });
    }
    else clearRepositorySources();
  }
}

function switchPage(focus = false) {
  const pendingEvidence = state.evidenceRequest;
  if (pendingEvidence) {
    pendingEvidence.abort();
    if (state.evidenceRequest === pendingEvidence) state.evidenceRequest = null;
  }
  if (state.workspace?.mode === "federated") {
    const route = navigationRoute();
    if (route.page !== "consulta") {
      state.federatedSearch?.cancel("Este host solo expone la consulta federada.");
      history.replaceState(history.state, "", location.pathname + location.search + "#consulta");
    }
    for (const page of pages) page.hidden = page.id !== "consulta";
    for (const link of navigation) link.hidden = link.dataset.nav !== "consulta";
    if (focus) byId("main").focus({ preventScroll: true });
    return;
  }
  const { page: requested, params } = resolveNavigationRoute();
  const section = pages.some(page => page.id === requested) ? requested : "consulta";
  for (const page of pages) page.hidden = page.id !== section;
  for (const link of navigation) {
    if (link.dataset.nav === section) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
  }
  if (focus) byId("main").focus({ preventScroll: true });
  loadRouteModules(section, params);
}

function renderModes() {
  if(state.workspace?.sourcePageQueryMode==="lexical"){
    const list=byId("mode");list.replaceChildren(option("lexical",modes.lexical));list.value="lexical";
    list.disabled=state.querying||state.operating;renderScopes();return;
  }
  if (state.workspace?.mode === "federated") {
    byId("scope-control").hidden = true;
    byId("save-review-label").hidden = true;
    byId("open-sources").hidden = true;
    if (state.federatedSearch) state.federatedSearch.syncModes();
    else {
      const list = byId("mode");
      list.replaceChildren(option("lexical", "Por palabras"));
      list.value = "lexical";
      list.disabled = true;
      byId("submit").disabled = true;
    }
    return;
  }
  const workspace = state.workspace;
  const index = workspace?.index;
  const hasLocal = (workspace?.corpora ?? []).some(corpus => corpus.complete);
  const list = byId("mode");
  const chosen = list.value;
  const available = [];
  if (hasLocal || index?.current) available.push("lexical");
  if (index?.current && index.model && index.embeddingsCompatible !== false) {
    available.push("hybrid");
    if (index.generator) available.push("synthesis", "answer");
  }
  list.replaceChildren(...available.map(value => option(value, modes[value])));
  if (available.includes(chosen)) list.value = chosen;
  else if (available.includes("synthesis")) list.value = "synthesis";
  else if (available.includes("hybrid")) list.value = "hybrid";
  list.disabled = !available.length || state.querying || state.operating;
  renderScopes();
}

function renderScopes() {
  byId("docx-row-label").hidden = !state.workspace?.library || state.workspace?.mode === "federated";
  byId("docx-row").disabled = state.querying || state.operating;
  byId("query-terms").disabled = state.querying || state.operating;
  for (const id of ["docx-row-segments", "docx-row-bytes"]) byId(id).disabled = state.querying || state.operating || !byId("docx-row").checked;
  if (state.workspace?.mode === "federated") {
    byId("scope-control").hidden = true;
    byId("scope").replaceChildren();
    byId("scope").disabled = true;
    byId("save-review-label").hidden = true;
    byId("open-sources").hidden = true;
    return;
  }
  const workspace = state.workspace;
  const index = workspace?.index;
  const list = byId("scope");
  const previous = list.value;
  const mode = byId("mode").value;
  const allowed = [];
  if (index?.current) allowed.push(option("", workspace.library ? workspace.library.id : "Índice configurado"));
  if (mode === "lexical") {
    for (const corpus of workspace?.corpora ?? []) {
      if (!corpus.complete) continue;
      const label = corpus.sourceId + " · " + corpus.documents.length + " documentos";
      allowed.push(option(corpus.id, label));
    }
  }
  list.replaceChildren(...allowed);
  if (allowed.some(item => item.value === previous)) list.value = previous;
  byId("docx-row-label").hidden ||= Boolean(list.value);
  list.disabled = !allowed.length || mode !== "lexical" || state.querying || state.operating;
  const pointsIntent = window.pointsQuery?.matches(byId("query").value);
  byId("submit").disabled = (!allowed.length && !pointsIntent) || state.querying || state.operating;
  byId("query-hint").textContent = pointsIntent
    ? "Consulta por nombre exacto; se pedirá aclaración si hay varias coincidencias autorizadas."
    : "Usa hasta 16 términos distintos. Conserva los nombres o identificadores relevantes.";
  byId("save-review-label").hidden = !(workspace?.library && ["synthesis", "answer"].includes(mode));
  byId("save-review").disabled = state.querying || state.operating;
  const detail = byId("scope-detail");
  byId("open-sources").hidden = Boolean(allowed.length || !workspace?.management);
  if (pointsIntent) detail.textContent = "Saldo, movimientos y pedido se leen de su fuente autorizada, con sus propias citas.";
  else if (!allowed.length) detail.textContent = "La consulta estará disponible cuando exista un corpus completo o una publicación vigente.";
  else if (list.value) detail.textContent = "Búsqueda léxica sobre el corpus seleccionado.";
  else {
    const label = workspace.library ? "Publicación" : "Índice";
    const providerLabel = profile => {
      if (profile?.provider === "omniik") return profile.backend === "Cuda" ? " (OmniIk CUDA)" : " (OmniIk CPU)";
      if (profile?.provider === "openai-compatible")
        return " (" + (profile.backend === "Remoto" ? "servicio remoto" : "servicio local") + " · " + (profile.device ?? "OpenAI-compatible") + ")";
      if (profile?.provider === "ollama") return " (Ollama)";
      if (profile?.provider !== "omniik-auto") return "";
      const backend = { Cpu: "CPU", Cuda: "CUDA", HipBlas: "ROCm", Vulkan: "Vulkan" }[profile.backend];
      return backend ? " (OmniIk automático · " + backend + ")" : " (OmniIk automático)";
    };
    const model = mode === "lexical" ? "" : " · " + index.model + providerLabel(workspace.inference?.embeddings);
    const generator = ["synthesis", "answer"].includes(mode)
      ? " · " + index.generator + providerLabel(workspace.inference?.generation) : "";
    const compatibility = index.embeddingsCompatible === false ? " · El perfil de embeddings requiere un índice propio." : "";
    detail.textContent = label + " " + index.sha256.slice(0, 12) + model + generator + compatibility;
  }
}

function corpusCard(corpus) {
  const block = element("div");
  block.append(badge(corpus.complete ? "Disponible para consulta" : "Ingesta parcial", corpus.complete ? "good" : "warning"));
  const list = element("ul");
  for (const document of corpus.documents) {
    const detail = document.pages ? document.pages + " páginas" : document.fragments + " fragmentos";
    const issue = ["Ready", "Empty"].includes(document.textState) ? "" : " · requiere revisión";
    const row = element("li");
    row.append(element("span", document.unitPath + " · " + detail + issue));
    const diagnostic = window.documentDocxEvidence?.diagnosticMessage(document.diagnosticCode);
    if (diagnostic) row.append(element("p", document.diagnosticCode + ": " + diagnostic, "warning compact"));
    list.append(row);
  }
  block.append(list);
  if (corpus.complete) {
    const action = element("button", "Consultar esta fuente", "secondary");
    action.type = "button";
    action.addEventListener("click", () => {
      byId("mode").value = "lexical";
      renderScopes();
      byId("scope").value = corpus.id;
      renderScopes();
      history.pushState(null, "", "#consulta");
      switchPage();
      byId("query").focus();
    });
    block.append(action);
  }
  return block;
}

function metrics(pairs) {
  byId("counts").replaceChildren(...pairs.map(([label, value]) => {
    const card = element("div", null, "panel");
    card.append(element("strong", value, "metric-value"), element("span", label, "metric-label"));
    return card;
  }));
}

function renderSources() {
  const workspace = state.workspace;
  const box = byId("sources");
  box.replaceChildren();
  if (workspace.library) {
    const info = workspace.library;
    metrics([["Documentos publicados", info.publishedDocuments], ["Disponibles para consulta", info.accessibleDocuments], ["Pendientes de sincronizar", info.remaining]]);
    const card = element("article", null, "panel source-card");
    card.append(element("h2", info.id), badge(info.publishedId ? "Publicación vigente" : "Pendiente de publicar", info.publishedId ? "good" : "warning"));
    const list = element("ul");
    const files = workspace.management?.documents ?? workspace.documents.map(document => ({ document, allowed: true }));
    for (const file of files) {
      const row = element("li");
      const label = element("div");
      label.append(element("strong", file.document.path), element("p",
        "Versión " + file.document.versionId.slice(0, 12) + " · " + new Intl.NumberFormat("es-MX").format(file.document.bytes) + " bytes", "muted compact"));
      row.append(label);
      if (workspace.management) {
        const excluded = { SourceRetired: "Fuente retirada", DocumentRetired: "Documento retirado", HistoricalPath: "Ruta histórica" }[file.exclusion];
        if (excluded) {
          row.append(badge(excluded, "warning"));
        } else {
          row.append(badge(file.allowed ? "Acceso activo" : "Acceso revocado", file.allowed ? "good" : "warning"));
        }
      }
      list.append(row);
    }
    card.append(element("p", info.publishedUtc ? "Publicación " + info.publishedId.slice(0, 12) + " · " + date(info.publishedUtc)
      : "La primera publicación está pendiente.", "muted"), list);
    if (!files.length) card.append(element("p", "La publicación aún no tiene documentos.", "muted"));
    if (info.accessibleDocuments) {
      const consult = element("a", "Consultar esta biblioteca");
      consult.href = "#consulta";
      card.append(consult);
    }
    box.append(card);
    return;
  }
  const { sources, corpora } = workspace;
  metrics([["Fuentes vigentes", sources.length], ["Resultados documentales", corpora.length], ["Trabajos pendientes o bloqueados", (workspace.tasksByState.Pendiente ?? 0) + (workspace.tasksByState.Bloqueada ?? 0)]]);
  if (!sources.length) box.append(element("p", "El espacio aún no tiene fuentes inventariadas.", "panel muted"));
  for (const source of sources) {
    const card = element("article", null, "panel source-card");
    card.append(element("h2", source.sourceId), badge(source.partial ? "Inventario parcial" : "Inventario vigente", source.partial ? "warning" : "good"));
    const details = "Revisión " + source.generation + " · " + source.files + " archivos incluidos · " + source.issues + " incidencias";
    card.append(element("p", details, "muted compact"), element("p", date(source.capturedUtc), "muted compact"));
    const rows = corpora.filter(corpus => corpus.sourceId === source.sourceId);
    for (const corpus of rows) card.append(corpusCard(corpus));
    if (!rows.length) card.append(element("p", "Esta revisión aún no tiene resultados de ingesta documental.", "muted"));
    box.append(card);
  }
}

function renderMaintenanceLibraryAccess() {
  const host = byId("maintenance-library-access");
  if (!host) return;
  host.replaceChildren();
  const workspace = state.workspace;
  const info = workspace?.library;
  const management = workspace?.management;
  host.hidden = !isMaintenanceDocumentView("acceso") || !info || !management;
  if (host.hidden) return;

  host.append(element("h2", "Acceso a documentos"),
    element("p", "Los cambios afectan las consultas y citas de esta biblioteca local.", "muted compact"));
  const files = management.documents ?? [];
  if (!files.length) {
    host.append(element("p", "La publicación aún no tiene documentos.", "muted"));
    return;
  }
  const list = element("ul", null, "access-list maint-list");
  for (const file of files) {
    const row = element("li");
    const label = element("div", null, "maint-source-summary");
    label.append(element("strong", file.document.path), element("p",
      "Versión " + file.document.versionId.slice(0, 12) + " · " + new Intl.NumberFormat("es-MX").format(file.document.bytes) + " bytes", "muted compact maint-source-meta"));
    row.append(label);
    const excluded = { SourceRetired: "Fuente retirada", DocumentRetired: "Documento retirado", HistoricalPath: "Ruta histórica" }[file.exclusion];
    const status = element("div", null, "maint-source-status");
    if (excluded) status.append(badge(excluded, "warning"));
    else {
      status.append(badge(file.allowed ? "Acceso activo" : "Acceso revocado", file.allowed ? "good" : "warning"));
      const audiences = file.audiences ?? [];
      status.append(badge(audiences.length ? "Audiencias: " + audiences.join(", ") : "Todas las audiencias", audiences.length ? "warning" : "good"));
    }
    row.append(status);
    if (!excluded) {
      const action = element("button", file.allowed ? "Revocar acceso" : "Restaurar acceso", "secondary");
      action.type = "button";
      action.disabled = state.operating || state.querying || !info.publishedId;
      action.setAttribute("aria-label", action.textContent + " a " + file.document.path);
      action.addEventListener("click", () => changeLibraryAccess(info.publishedId, file));
      const actions = element("div", null, "code-actions maintenance-actions maint-actions");
      actions.append(action);
      const audienceInput = element("input");
      audienceInput.value = (file.audiences ?? []).join(", ");
      audienceInput.maxLength = 700;
      audienceInput.placeholder = "audiencias, separadas por coma";
      audienceInput.setAttribute("aria-label", "Audiencias que pueden leer " + file.document.path);
      audienceInput.disabled = action.disabled;
      const saveAudiences = element("button", "Guardar audiencias", "secondary");
      saveAudiences.type = "button";
      saveAudiences.disabled = action.disabled;
      saveAudiences.addEventListener("click", () => changeLibraryAudiences(info.publishedId, file, audienceInput.value));
      actions.append(audienceInput, saveAudiences);
      const catalog = element("button", "Catálogo", "secondary");
      catalog.type = "button";
      catalog.setAttribute("aria-label", "Abrir el catálogo de " + file.document.path);
      catalog.addEventListener("click", () => { if (typeof showLibraryCatalog === "function") void showLibraryCatalog(row, file.document.resourceId); });
      actions.append(catalog);
      row.append(actions);
    }
    list.append(row);
  }
  host.append(list);
}

function renderLibraryControls() {
  const controls = byId("library-controls");
  if (!controls) return;
  const workspace = state.workspace;
  const management = workspace?.management;
  const info = workspace?.library;
  controls.hidden = !isMaintenanceDocumentView("publicar") || !management;
  const sync = byId("library-sync");
  if (!sync) return;
  if (!management || !info) {
    sync.hidden = true;
    return;
  }
  sync.hidden = management.maintained || management.snapshotFixture;
  sync.disabled = state.operating || state.querying;
  sync.textContent = info.blocked ? "Reintentar sincronización" : info.pendingId ? "Reanudar sincronización"
    : management.ingestionBudget?.requiresReingestion ? "Revisar perfil pendiente"
      : info.publishedId ? "Buscar cambios y publicar" : "Sincronizar y publicar";
  byId("library-control-title").textContent = management.snapshotFixture ? "Acceso documental del ensayo" : "Sincronización";
  const progress = management.snapshotFixture
    ? "Publica desde la vista previa de Snapshots ficticios. Los controles de acceso se aplican solo a esta biblioteca."
    : info.blocked
    ?? (info.pendingId ? info.completed + " completados · " + info.remaining + " pendientes. La publicación se actualiza al terminar."
      : management.maintained ? "Publica desde la vista previa de Mantenimiento documental."
        : "Los documentos se procesan por lotes y se publican juntos. Mantén esta pestaña abierta hasta que termine.");
  const budget = management.ingestionBudget;
  const budgetStatus = budget?.requiresReingestion
    ? ` Perfil pendiente: configurado ${budget.configured.maxSegmentsPerDocument}, publicado ${budget.published?.maxSegmentsPerDocument ?? "sin perfil"}. Previsualiza y sincroniza explícitamente; guardar el presupuesto no publicó cambios.`
    : "";
  byId("library-progress").textContent = progress + budgetStatus;
}

function postLibrary(path, payload) {
  return api(path, {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(payload)
  });
}

async function syncLibrary(feedback, previewId, signal, structuredPdf = false, pdfPreviewTokens = [], prepareProductCards = false) {
  const sync = () => api("/api/library/sync", {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ maxDocuments: 2, previewId, structuredPdf, pdfPreviewTokens, prepareProductCards }), signal
  });
  let previous = state.workspace.library;
  let result = await sync();
  while (result.outcome === "Pending") {
    const checkpoint = result.library;
    state.workspace.library = checkpoint;
    renderSources();
    renderMaintenanceLibraryAccess();
    renderLibraryControls();
    renderActivity();
    if (!checkpoint.pendingId || checkpoint.remaining < 1 || (checkpoint.pendingId === previous.pendingId && checkpoint.completed <= previous.completed)) {
      throw new Error("La sincronización se detuvo porque el último lote no registró avance. Revisa Actividad antes de reanudar.");
    }
    feedback.textContent = "Se guardaron " + checkpoint.completed + " documentos. Procesando el siguiente lote…";
    previous = checkpoint;
    result = await sync();
    if (result.outcome === "Pending" && result.library.pendingId !== previous.pendingId) {
      throw new Error("La fuente cambió durante la sincronización. Revisa el nuevo estado antes de reanudar.");
    }
  }
  return result;
}

async function operateLibrary(run, message, { start = "Guardando la operación…", accessChanged = false } = {}) {
  if (!state.workspace?.management || state.operating || state.querying) return;
  state.operating = true;
  const feedback = byId("library-feedback");
  state.libraryFeedbackRoute = location.hash;
  feedback.hidden = false;
  feedback.className = "compact";
  feedback.textContent = start;
  renderModes();
  renderSources();
  renderMaintenanceLibraryAccess();
  renderLibraryControls();
  try {
    const result = await run(feedback);
    if (result.outcome === "Published" || accessChanged) {
      state.evidenceRequest?.abort();
      byId("results").replaceChildren();
      byId("query-status").textContent = "La biblioteca cambió. Vuelve a consultar para ver las citas vigentes.";
      byId("evidence-body").textContent = "Abre una cita de la consulta actual.";
      state.reviewRequest?.abort();
      clearReview();
      clearCampaignPage();
    }
    feedback.textContent = message(result);
    if (result.outcome === "Blocked") feedback.className = "alert";
  } catch (error) {
    feedback.textContent = error.name === "AbortError" ? "Se interrumpió la solicitud. Consulta el estado recargado para ver qué se guardó." : error.message;
    feedback.className = "alert";
  } finally {
    await refresh();
    state.operating = false;
    renderModes();
    renderSources();
    renderMaintenanceLibraryAccess();
    renderLibraryControls();
    if (!feedback.hidden) feedback.focus({ preventScroll: true });
  }
}

function parseLibraryAudiences(text) {
  return [...new Set(String(text).split(",").map(value => value.trim()).filter(value => value))];
}

function changeLibraryAudiences(publicationId, file, text) {
  const audiences = parseLibraryAudiences(text);
  return operateLibrary(() => postLibrary("/api/library/read-audiences", {
    publicationId, resourceId: file.document.resourceId, expectedAudiences: file.audiences ?? [], audiences
  }), () => audiences.length ? "Solo " + audiences.join(", ") + " pueden leer este documento." : "Documento legible por todas las audiencias.",
  { accessChanged: true });
}

function changeLibraryAccess(publicationId, file) {
  const allowed = !file.allowed;
  const verb = allowed ? "Restaurar" : "Revocar";
  if (!window.confirm(verb + " el acceso a «" + file.document.path + "» en esta biblioteca local?")) return;
  return operateLibrary(() => postLibrary("/api/library/access", {
    publicationId, resourceId: file.document.resourceId, expectedAllowed: file.allowed, allowed
  }), () => allowed ? "Acceso restaurado." : "Acceso revocado para consultas y citas.", { accessChanged: true });
}

function renderActivity() {
  const workspace = state.workspace;
  if (!workspace) return;
  const source = byId("filter-source").value;
  const selectedState = byId("filter-state").value;
  const records = workspace.activity ?? [];
  const rows = records.filter(job => (!source || job.sourceId === source) && (!selectedState || job.state === selectedState));
  const table = byId("jobs");
  table.replaceChildren();
  byId("job-effort").textContent = workspace.library ? "Avance" : "Intentos";
  byId("activity-count").textContent = workspace.library
    ? "Estado de sincronización de la biblioteca seleccionada."
    : rows.length + " visibles de " + workspace.jobCount + " trabajos registrados.";
  if (workspace.library) {
    const info = workspace.library;
    const job = info.blocked ? "Bloqueada" : info.pendingId ? "Parcial" : info.publishedId ? "Resuelta" : "Pendiente";
    rows.push({
      kind: "Sincronización de la biblioteca", sourceId: info.id, state: job, lastChange: info.publishedUtc,
      attempts: info.completed, maxAttempts: info.completed + info.remaining,
      progress: info.completed + " completados · " + info.remaining + " pendientes",
      note: info.blocked
    });
  }
  for (const job of rows) {
    const tr = element("tr");
    const work = element("td");
    work.append(element("strong", job.unitPath ?? job.kind));
    if (job.note) work.append(element("p", job.note, "muted compact"));
    const status = element("td");
    const tone = job.state === "Resuelta" ? "good" : job.state === "Fallida" ? "bad" : ["Bloqueada", "Parcial"].includes(job.state) ? "warning" : "";
    status.append(badge(statusLabel[job.state] ?? job.state, tone));
    tr.append(work, element("td", job.sourceId), status,
      element("td", job.progress ?? (job.attempts + " / " + job.maxAttempts)), element("td", date(job.lastChange)));
    table.append(tr);
  }
  if (!rows.length) {
    const tr = element("tr");
    const cell = element("td", "No hay trabajos para estos filtros.", "muted");
    cell.colSpan = 5;
    tr.append(cell);
    table.append(tr);
  }
}

function refreshFilters() {
  const workspace = state.workspace;
  for (const id of ["filter-source", "filter-state"]) {
    const list = byId(id);
    const prior = list.value;
    const bySource = id === "filter-source";
    const values = bySource
      ? (workspace.sources ?? []).map(item => item.sourceId)
      : [...new Set((workspace.activity ?? []).map(item => item.state))].sort();
    list.replaceChildren(option("", "Todos"), ...values.map(value => option(value, bySource ? value : (statusLabel[value] ?? value))));
    if (values.includes(prior)) list.value = prior;
    list.disabled = Boolean(workspace.library);
  }
}

async function refresh() {
  byId("reload").disabled = true;
  byId("workspace-error").hidden = true;
  try {
    const previousPublication = state.workspace?.library?.publishedId;
    state.workspace = await api("/api/workspace");
    const workspace = state.workspace;
    if (workspace?.mode === "federated") {
      setKnowledgeEnabled(false);
      setFederatedShell(true);
      byId("workspace-status").textContent = "Host local de consulta federada · bibliotecas permitidas";
      const federated = ensureFederatedSearch();
      if (!federated) {
        byId("federated-library-search").hidden = false;
        byId("federated-library-search-status").textContent = "No se pudo cargar la interfaz de consulta federada.";
        byId("mode").disabled = true;
        byId("submit").disabled = true;
      } else {
        federated.setEnabled(workspace.capabilities?.federatedLibrarySearch === true);
        renderModes();
        await federated.loadCatalog();
        renderModes();
      }
      switchPage();
      return;
    }
    if (state.federatedSearch) {
      state.federatedSearch.dispose();
      state.federatedSearch = null;
    }
    setFederatedShell(false);
    setKnowledgeEnabled(false);
    try {
      const knowledge = await api("/api/document-knowledge");
      setKnowledgeEnabled(knowledge.enabled === true);
    } catch {
      setKnowledgeEnabled(false);
    }
    if (workspace.management?.snapshotFixture && previousPublication && previousPublication !== workspace.library?.publishedId) {
      state.queryGeneration += 1;
      state.displayedResult = false;
      state.evidenceRequest?.abort();
      state.evidenceRequest = null;
      byId("results").replaceChildren();
      byId("query-status").textContent = "La publicación cambió. Vuelve a consultar para ver las citas vigentes.";
      byId("evidence-body").textContent = "Abre una cita de la consulta actual.";
    }
    const scope = workspace.library ? "Biblioteca " + workspace.library.id : "Espacio local · revisión " + workspace.revision;
    byId("workspace-status").textContent = scope;
    renderModes();
    renderSources();
    renderMaintenanceLibraryAccess();
    renderLibraryControls();
    refreshFilters();
    renderActivity();
    const route = resolveNavigationRoute();
    loadRouteModules(route.page, route.params);
  } catch (error) {
    byId("workspace-error").textContent = error.message;
    byId("workspace-error").hidden = false;
  } finally {
    byId("reload").disabled = false;
  }
}

async function openEvidence(citation, quote, target = "evidence", endpoint = "/api/evidence") {
  state.evidenceRequest?.abort();
  const current = new AbortController();
  state.evidenceRequest = current;
  const box = byId(target + "-body");
  box.textContent = "Verificando el original…";
  byId(target + "-title").focus();
  try {
    const path = endpoint + "/" + encodeURIComponent(citation.resultId) + "/" + encodeURIComponent(citation.id)
      + (Number.isInteger(citation.sourcePage) ? "?sourcePage=" + citation.sourcePage : "");
    const evidence = await api(path, { signal: current.signal });
    if (state.evidenceRequest !== current || current.signal.aborted) return;
    const csvLocator = window.documentCsvEvidence?.locatorOf(evidence) ?? null;
    const isCsvPath = window.documentCsvEvidence?.isCsvPath(evidence) === true;
    if (isCsvPath && csvLocator === null) throw new Error("La cita CSV no conserva un localizador derivado verificable.");
    const isCsv = csvLocator !== null || isCsvPath;
    if (isCsv && (!isCsvPath || window.documentCsvEvidence?.valid(csvLocator, evidence) !== true))
      throw new Error("La cita CSV no conserva un localizador derivado verificable.");
    const docxLocator = window.documentDocxEvidence?.locatorOf(evidence) ?? null;
    const isDocx = !isCsv && docxLocator !== null;
    const location = isCsv ? window.documentCsvEvidence.format(csvLocator, evidence)
      : isDocx ? window.documentDocxEvidence.format(docxLocator)
      : evidence.page ? "Página " + evidence.page : "Byte " + evidence.byteOffset + " · " + evidence.byteLength + " bytes";
    const detail = element("dl");
    const pairs = [
      ["Fuente", evidence.sourceId], ["Revisión", evidence.snapshotId.slice(0, 12)],
      ["Ubicación", location]
    ];
    if ((isDocx || isCsv) && evidence.sourceSha256) pairs.push([isCsv ? "SHA-256 del original CSV" : "SHA-256 del original DOCX", evidence.sourceSha256]);
    for (const [key, value] of pairs) detail.append(element("dt", key), element("dd", value));
    box.replaceChildren(element("h3", evidence.unitPath), badge("Original verificado", "good"), detail);
    if(evidence.sourcePage){const page=evidence.sourcePage;box.append(element("h4",page.document+" · página original "+page.page),element("p","Texto derivado verificado; SHA256 del PDF: "+page.sourceSha256),element("p","Sección SHA256: "+page.sectionSha256+" · rango UTF-8 "+page.offset+" + "+page.length+" · SHA256 "+page.rangeSha256),element("div",page.text,"excerpt"));}
    if (isCsv) box.append(element("p", "Texto derivado de una fila CSV; no es un rango de bytes ni una cita literal del original. RAG no ejecuta fórmulas; una hoja de cálculo externa podría interpretarlas.", "muted compact"));
    else if (quote) box.append(element("h4", "Cita literal en el idioma original"), element("blockquote", quote));
    const docxRange = isDocx ? window.documentDocxEvidence.range(docxLocator) : null;
    if (docxRange) box.append(element("p", docxRange, "compact"));
    const blockSha = isDocx ? window.documentDocxEvidence.blockSha(docxLocator) : null;
    if (blockSha) box.append(element("p", "SHA-256 del párrafo derivado " + blockSha, "compact"));
    if (evidence.rangeSha256) box.append(element("p", isDocx ? "SHA-256 del segmento derivado " + evidence.rangeSha256 : "SHA-256 del rango " + evidence.rangeSha256, "compact"));
    if (evidence.obsolete) box.append(element("p", "Localizador histórico verificado al abrir."));
    box.append(element("div", evidence.text ?? "El rango se verificó. La codificación impide mostrarlo como texto.", "excerpt"));
    if (evidence.link) {
      const label = isCsv ? "Descargar archivo CSV original (.csv)" : isDocx ? "Descargar documento Word original (.docx)" : evidence.page
        ? "Abrir PDF en la página " + evidence.page + " (nueva pestaña)" : "Abrir texto original (nueva pestaña)";
      const link = element("a", label, "button");
      link.href = evidence.link;
      link.target = "_blank";
      link.rel = "noopener noreferrer";
      const action = element("p");
      action.append(link);
      box.append(action);
    }
  } catch (error) {
    if (error.name === "AbortError" || state.evidenceRequest !== current || current.signal.aborted) return;
    box.replaceChildren(element("p", error.message, "alert"));
  }
}

function renderResults(result) {
  const area = byId("results");
  const resultGeneration = state.queryGeneration;
  area.replaceChildren();
  state.displayedResult = true;
  const status = statusLabel[result.status] ?? result.status;
  byId("query-status").textContent = status + " · " + result.message;
  window.renderSourcePageAnswer?.({area,answer:result.sourcePage,element,
    isCurrent:()=>resultGeneration===state.queryGeneration&&state.displayedResult,
    openEvidence:ref=>openEvidence(ref)});
  if (result.reviewId) {
    const saved = element("a", "Revisar respuesta y citas", "button secondary");
    saved.href = "#revision";
    saved.addEventListener("click", () => { state.reviewPreferred = result.reviewId; });
    const linkRow = element("p");
    linkRow.append(saved);
    area.append(linkRow);
  }
  if (result.answer) {
    const answer = element("article", null, "panel answer-card");
    if (result.claims?.length) {
      answer.append(element("h2", "Síntesis"));
      const citations = new Map(result.citations.map(citation => [citation.id, citation]));
      for (const claim of result.claims) {
        const statement = element("p", claim.text + " ");
        for (const evidence of claim.evidence ?? [claim]) {
        const citation = citations.get(evidence.evidenceId);
        const citationLocation = (window.documentCsvEvidence?.hasLocator(citation) || window.documentCsvEvidence?.isCsvPath(citation))
          ? window.documentCsvEvidence.locationText(citation)
          : window.documentDocxEvidence?.locationText(citation) ?? "Ubicación no disponible";
        const location = citation.unitPath + " · " + citationLocation;
        const action = element("button", location, "secondary citation-button");
        action.type = "button";
        action.setAttribute("aria-label", "Ver evidencia en " + location);
        action.addEventListener("click", () => {
          if (resultGeneration === state.queryGeneration && state.displayedResult) openEvidence(citation, evidence.quote);
        });
        statement.append(action);
        }
        answer.append(statement);
      }
    } else answer.append(element("h2", "Pasajes seleccionados"), element("p", result.answer));
    area.append(answer);
  }
  let citationArea = area;
  if (result.sourcePage) {
    citationArea = element("details", null, "source-page-backup");
    citationArea.append(element("summary", "Ver fragmentos de respaldo"));
    area.append(citationArea);
  }
  const citationPublications = new Set(result.citations.map(citation => citation.resultId));
  if (state.workspace?.library && !state.workspace?.management?.snapshotFixture
      && result.citations.length && result.citations.length <= 8 && citationPublications.size === 1
      && state.workspace.library.publishedId === result.citations[0].resultId
      && new Set(result.citations.map(citation => citation.id)).size === result.citations.length) {
    const box = element("section", null, "panel citation-search");
    box.append(element("h2", "Buscar en fragmentos citados"));
    box.append(element("p", "Busca palabras en los fragmentos de las citas mostradas; cada fragmento puede ser más amplio que la cita literal. No busca en toda la biblioteca.", "compact"));
    const label = element("label", "Palabras en los fragmentos");
    const field = document.createElement("input");
    field.type = "search";
    field.maxLength = 512;
    label.append(field);
    const button = element("button", "Buscar en fragmentos", "secondary");
    button.type = "button";
    const status = element("p", "", "compact");
    status.setAttribute("role", "status");
    const hits = element("div");
    let pending = null;
    button.addEventListener("click", async () => {
      pending?.abort();
      const current = new AbortController();
      pending = current;
      hits.replaceChildren();
      const q = field.value.trim();
      if (!q) { status.textContent = "Escribe las palabras que quieres buscar."; return; }
      const params = new URLSearchParams({ publication: result.citations[0].resultId, q });
      for (const citation of result.citations) params.append("evidence", citation.id);
      status.textContent = "Comprobando citas y originales…";
      try {
        const report = await api(`/api/citation-search?${params}`, { signal: current.signal });
        if (current.signal.aborted || resultGeneration !== state.queryGeneration || !state.displayedResult) return;
        status.textContent = report.totalMatches
          ? `${report.totalMatches} ${report.totalMatches === 1 ? "fragmento coincidente" : "fragmentos coincidentes"}.`
          : "No hay coincidencias en estos fragmentos.";
        for (const hit of report.hits) {
          const row = element("p");
          const open = element("button", `Abrir ${hit.citation.unitPath}`, "secondary");
          open.type = "button";
          open.addEventListener("click", () => {
            if (resultGeneration === state.queryGeneration && state.displayedResult) openEvidence(hit.citation);
          });
          row.append(open, document.createTextNode(` · Coincide: ${hit.matchedTerms.join(", ")}`));
          hits.append(row);
        }
      } catch (error) {
        if (!current.signal.aborted && resultGeneration === state.queryGeneration) status.textContent = error.message;
      }
    });
    box.append(label, button, status, hits);
    citationArea.append(box);
  }
  const details = result.details;
  if (details) {
    const notes = [];
    if (details.rankingLimited) notes.push("La búsqueda se acotó a los resultados mejor clasificados.");
    if (details.partialCorpus) notes.push("La ingesta del corpus está incompleta.");
    if (details.contextOmissions) notes.push("Pasajes fuera del contexto: " + details.contextOmissions + ".");
    if (details.promptOmissions) notes.push("Pasajes fuera de la entrada del modelo: " + details.promptOmissions + ".");
    if (notes.length) citationArea.append(element("p", notes.join(" "), "muted compact"));
  }
  const retrievalTrace = renderRetrievalTrace(result.retrievalTrace, result.citations, citation => {
    if (resultGeneration === state.queryGeneration && state.displayedResult) openEvidence(citation);
  });
  if (retrievalTrace) citationArea.append(retrievalTrace);
  if(!result.sourcePage)window.renderPdfFigures?.({area,citations:result.citations,query:byId("query").value,
    isCurrent:()=>resultGeneration===state.queryGeneration && state.displayedResult,
    canIngest:state.workspace?.management?.canPdfFigures===true,api,element});
  if(!result.sourcePage)window.renderVisualWalkthrough?.({area,citations:result.citations,
    isCurrent:()=>resultGeneration===state.queryGeneration && state.displayedResult,
    canIngest:state.workspace?.management?.canWalkthroughCaptures===true,api,element});
  if (result.claims?.length) return;
  for (const [index, citation] of result.citations.entries()) {
    const card = element("article", null, "panel result-card");
    const top = element("div", null, "result-top");
    const title = element("div");
    const citationLocation = (window.documentCsvEvidence?.hasLocator(citation) || window.documentCsvEvidence?.isCsvPath(citation))
      ? window.documentCsvEvidence.locationText(citation)
      : window.documentDocxEvidence?.locationText(citation) ?? "Ubicación no disponible";
    const isCsv = window.documentCsvEvidence?.hasLocator(citation) === true || window.documentCsvEvidence?.isCsvPath(citation) === true;
    const isDocx = window.documentDocxEvidence?.hasLocator(citation) === true;
    title.append(element("h3", citation.unitPath), element("span", citation.sourceId, "muted compact"), element("p", citationLocation, "muted compact"));
    top.append(title, badge(isCsv ? "Fila CSV (texto derivado)" : isDocx ? "Cita DOCX" : citation.page ? "Página " + citation.page : "Cita " + (index + 1)));
    const action = element("button", "Ver evidencia", "secondary");
    action.type = "button";
    action.addEventListener("click", () => {
      if (resultGeneration === state.queryGeneration && state.displayedResult) openEvidence(citation);
    });
    card.append(top);
    if (!result.answer) card.append(element("p", citation.text));
    card.append(action);
    citationArea.append(card);
  }
}

function clearReview() {
  state.evidenceRequest?.abort();
  byId("review-results").replaceChildren();
  byId("review-evidence-body").textContent = "Abre una cita para verificar el original.";
}

async function loadCampaignReview(params, signal) {
  const id = params.get("campana");
  const key = params.get("caso");
  const publicationId = params.get("publicacion");
  const status = byId("review-status");
  if (!id || !key) { status.textContent = "El enlace requiere una versión y un caso."; return; }
  const query = publicationId ? "?publicationId=" + encodeURIComponent(publicationId) : "";
  const route = `/api/review-campaigns/${encodeURIComponent(id)}/cases/${encodeURIComponent(key)}/review${query}`;
  status.textContent = "Abriendo caso de campaña…";
  try {
    const context = await api(route, { signal });
    if (signal.aborted) return;
    const heading = element("section", null, "panel review-card");
    heading.append(element("h2", context.campaignTitle),
      element("p", `Caso ${context.position} de ${context.totalCases} · ${context.caseKey} · ${context.caseLabel}`),
      element("p", context.evaluationId ? `Sin dictamen en esta versión: ${context.pendingClaims}. Pendientes de revisión humana: ${context.pendingHuman}.`
        : `Caso sin evaluación fijada. Pendientes de revisión humana: ${context.pendingHuman}.`, "compact"));
    if (!context.review.historical)
      heading.append(element("p", "Los dictámenes que guardes quedan en el historial. Desde Campañas puedes elegir cuáles incorporar a otra versión.", "compact"));
    const nav = element("div", null, "campaign-review-links");
    nav.append(campaignLink("Volver al caso en Campañas", campaignHref(id, key, publicationId)));
    if (context.previousPendingCase) nav.append(campaignLink("Caso pendiente anterior", campaignReviewHref(id, context.previousPendingCase)));
    if (context.nextPendingCase) nav.append(campaignLink("Siguiente caso pendiente", campaignReviewHref(id, context.nextPendingCase)));
    heading.append(nav);
    byId("review-results").append(heading, renderReview(context.review, true, signal));
    status.textContent = "";
  } catch (error) {
    if (!signal.aborted) status.textContent = error.message;
  }
}

async function loadReviews(params = navigationRoute().params) {
  state.reviewRequest?.abort();
  const current = new AbortController();
  state.reviewRequest = current;
  clearReview();
  const inCampaign = params.has("campana") || params.has("caso");
  byId("review-form").hidden = inCampaign;
  if (inCampaign) { await loadCampaignReview(params, current.signal); return; }
  const status = byId("review-status");
  const left = byId("review-left");
  const right = byId("review-right");
  const selected = state.reviewPreferred ?? left.value;
  const other = right.value;
  left.replaceChildren();
  right.replaceChildren();
  status.textContent = "Leyendo ejecuciones…";
  try {
    const records = await api("/api/reviews", { signal: current.signal });
    const label = record => date(record.metadata.savedUtc) + " · " + record.metadata.id.slice(0, 8)
      + " · " + (record.question ?? "Alcance anterior");
    left.replaceChildren(...records.map(record => option(record.metadata.id, label(record))));
    right.replaceChildren(option("", "Solo una ejecución"), ...records.map(record => option(record.metadata.id, label(record))));
    if (records.some(record => record.metadata.id === selected)) left.value = selected;
    else if (records.some(record => record.question)) left.value = records.find(record => record.question).metadata.id;
    if (records.some(record => record.metadata.id === other)) right.value = other;
    state.reviewPreferred = null;
    if (records.length) await showReview();
    else status.textContent = "Todavía no hay ejecuciones guardadas. Marca Guardar para revisión al consultar una biblioteca.";
  } catch (error) {
    if (error.name !== "AbortError") status.textContent = error.message;
  }
}

const judgmentLabels = { Supported: "Respaldada", Insufficient: "Respaldo insuficiente", Contradicted: "Contradicha" };
const judgmentOrigins = { Human: "Humano declarado", Assistant: "Asistente declarado", Unspecified: "Origen no especificado" };

function judgmentOrigin(origin) {
  return judgmentOrigins[origin] ?? judgmentOrigins.Unspecified;
}

function judgmentLabel(entry) {
  return `Revisión ${entry.revision} · ${judgmentLabels[entry.verdict]} · ${judgmentOrigin(entry.origin)} · ${entry.reviewer}`;
}

function judgmentOriginsSummary(origins) {
  return `Dictámenes: ${origins.human} de humano declarado, ${origins.assistant} de asistente declarado, ${origins.unspecified} de origen no especificado. Pendientes de revisión humana: ${origins.pendingHuman}.`;
}

function renderReview(view, editable = false, signal) {
  const card = element("article", null, "panel review-card");
  const { metadata, result } = view;
  const { scope, settings, generation, contextRequestSha256 } = metadata.capture;
  card.append(element("h2", view.question ?? "Ejecución de un alcance anterior"), element("p", date(metadata.savedUtc), "muted compact"));
  const config = element("details", null, "review-config");
  config.append(element("summary", "Condiciones de la ejecución"));
  const pairs = [
    ["Modo", modes[metadata.mode]], ["Biblioteca", metadata.libraryId], ["Publicación", scope.publicationId],
    ["Alcance de acceso", scope.accessSha256], ["Huella de la pregunta", metadata.questionSha256], ["Índice", metadata.indexSha256],
    ["Embeddings", settings.embeddings.model + " · " + settings.embeddings.revision],
    ["Recuperación", `${settings.retrieval.search.topK} resultados · ${settings.retrieval.maxSegments} fragmentos · ${settings.retrieval.maxUtf8Bytes} bytes de contexto`],
    ["Modelo generador", settings.generator.model + " · " + settings.generator.digest],
    ["Límites de generación", `${settings.generator.maxOutputTokens} tokens de salida · ${settings.generator.maxPromptUtf8Bytes} bytes de entrada · ${settings.generator.timeoutSeconds} segundos`],
    ["Prompt", settings.generator.promptSha256], ["Solicitud de contexto", contextRequestSha256],
    ["Entrada al modelo", generation?.inputSha256]
  ];
  const detail = element("dl");
  for (const [key, value] of pairs) detail.append(element("dt", key), element("dd", value ?? "Sin registro"));
  config.append(detail);
  card.append(config);
  if (!result) {
    card.append(element("p", "El contenido se oculta porque cambió la publicación o el acceso. Los metadatos siguen disponibles."));
    return card;
  }
  if (editable && !view.historical) {
    const exportStatus = element("p", "", "compact");
    exportStatus.setAttribute("role", "status");
    const exportButton = element("button", "Descargar revisión con citas verificadas", "secondary");
    exportButton.type = "button";
    exportButton.addEventListener("click", async () => {
      exportButton.disabled = true;
      exportStatus.textContent = "Verificando citas y originales…";
      try {
        const packet = await api(`/api/reviews/${encodeURIComponent(metadata.id)}/verified-export`, { signal });
        const url = URL.createObjectURL(new Blob([JSON.stringify(packet, null, 2)], { type: "application/json;charset=utf-8" }));
        try {
          const link = document.createElement("a");
          link.href = url;
          link.download = `revision-verificada-${metadata.id}.json`;
          link.click();
        } finally { setTimeout(() => URL.revokeObjectURL(url), 1000); }
        exportStatus.textContent = "Descarga solicitada. El respaldo semántico sigue sujeto a revisión.";
      } catch (error) {
        if (error.name !== "AbortError") exportStatus.textContent = error.message;
      } finally { exportButton.disabled = false; }
    });
    card.append(exportButton, exportStatus);
  }
  if (view.historical) card.append(element("p", "Revisión de una publicación anterior · Solo lectura."));
  const canEdit = editable && !view.historical;
  const evaluation = canEdit ? renderEvaluationPanel(view, signal) : null;
  card.append(badge(statusLabel[result.status] ?? result.status), element("p", result.message));
  const limits = result.details;
  if (limits) {
    card.append(element("p", `Omisiones de contexto: ${limits.contextOmissions}. Omisiones de entrada: ${limits.promptOmissions}. Entrada: ${limits.promptUtf8Bytes} de ${limits.maxPromptUtf8Bytes} bytes.`, "compact"));
    if (limits.rankingLimited) card.append(element("p", "La búsqueda se acotó a los resultados mejor clasificados.", "compact"));
    if (limits.partialCorpus) card.append(element("p", "La ingesta del corpus está incompleta.", "compact"));
  }
  if (result.claims?.length) {
    const byEvidence = new Map(result.citations.map(citation => [citation.id, citation]));
    const list = element("ol", null, "review-claims");
    for (const [index, claim] of result.claims.entries()) {
      const row = element("li");
      row.append(element("p", claim.text));
      for (const evidence of claim.evidence ?? [claim]) {
        row.append(element("blockquote", evidence.quote));
        row.append(reviewCitation(byEvidence.get(evidence.evidenceId), evidence.quote));
      }
      const history = (view.judgments ?? []).filter(entry => entry.claimIndex === index);
      row.append(renderJudgments(metadata.id, index, history, canEdit, entry => {
        (view.judgments ??= []).push(entry);
        evaluation?.dispatchEvent(new Event("judgment-saved"));
      }));
      list.append(row);
    }
    card.append(list);
  } else {
    if (result.answer) card.append(element("p", result.answer));
    for (const citation of result.citations) card.append(reviewCitation(citation));
  }
  if (evaluation) card.append(evaluation);
  const repeat = element("button", view.historical ? "Preparar nueva ejecución" : "Preparar repetición", "secondary");
  repeat.type = "button";
  repeat.addEventListener("click", () => {
    if (![...byId("mode").options].some(item => item.value === metadata.mode)) {
      byId("review-status").textContent = "El modo guardado no está disponible con la configuración actual.";
      return;
    }
    state.pendingReview = null;
    byId("query").value = view.question;
    byId("mode").value = metadata.mode;
    renderScopes();
    byId("save-review").checked = true;
    byId("query-status").textContent = "Consulta preparada para repetir con la configuración actual.";
    location.hash = "consulta";
  });
  card.append(repeat);
  return card;
}

function renderJudgments(id, index, history, editable, onSaved) {
  const panel = element("details", null, "judgment");
  const summary = element("summary");
  const entries = element("ol", null, "judgment-history");
  function append(entry) {
    const item = element("li");
    item.append(element("strong", judgmentLabel(entry)),
      element("p", date(entry.recordedUtc), "muted compact"));
    if (entry.note) item.append(element("p", entry.note, "judgment-note"));
    entries.append(item);
  }
  function updateSummary() {
    const latest = history.at(-1);
    summary.textContent = latest ? `Dictamen: ${judgmentLabels[latest.verdict]} · ${judgmentOrigin(latest.origin)} · ${history.length} en el historial` : "Sin dictamen";
    entries.hidden = !latest;
  }
  for (const entry of history) append(entry);
  updateSummary();
  panel.append(summary, entries);
  if (!editable) return panel;

  const form = element("form", null, "judgment-form");
  const reviewer = element("input");
  reviewer.required = true;
  reviewer.maxLength = 80;
  const verdict = element("select");
  verdict.required = true;
  verdict.append(option("", "Selecciona un veredicto"),
    ...Object.entries(judgmentLabels).map(([value, label]) => option(value, label)));
  const origin = element("select");
  origin.required = true;
  origin.append(option("", "Selecciona la procedencia"),
    ...Object.entries(judgmentOrigins).map(([value, label]) => option(value, label)));
  const note = element("textarea");
  note.rows = 2;
  note.maxLength = 800;
  for (const [name, input] of [["Identidad declarada localmente", reviewer], ["Procedencia del dictamen", origin], ["Veredicto", verdict], ["Nota opcional", note]]) {
    const label = element("label", name);
    label.append(input);
    form.append(label);
  }
  const save = element("button", "Guardar dictamen", "secondary");
  save.type = "submit";
  const status = element("p", "", "compact");
  status.setAttribute("role", "status");
  form.append(element("p", "La identidad y la procedencia se declaran localmente, sin autenticación.", "compact"), save, status);
  panel.append(form);
  let pending;
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (save.disabled) return;
    const input = { previousId: history.at(-1)?.id ?? null, reviewer: reviewer.value.trim(),
      verdict: verdict.value, note: note.value.trim() || null, origin: origin.value };
    const signature = JSON.stringify(input);
    if (pending?.signature !== signature) pending = { signature, id: crypto.randomUUID() };
    for (const control of [reviewer, origin, verdict, note, save]) control.disabled = true;
    status.textContent = "Guardando dictamen…";
    try {
      const entry = await api(`/api/reviews/${id}/claims/${index}/judgments`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ id: pending.id, ...input })
      });
      if (!form.isConnected) return;
      history.push(entry);
      onSaved(entry);
      append(entry);
      updateSummary();
      pending = undefined;
      verdict.value = "";
      note.value = "";
      status.textContent = "Dictamen guardado.";
    } catch (error) {
      status.textContent = error.message;
    } finally {
      for (const control of [reviewer, origin, verdict, note, save]) control.disabled = false;
    }
  });
  return panel;
}

function evaluationPicker(label, placeholder) {
  const group = element("label", label);
  const select = element("select");
  select.append(option("", placeholder));
  group.append(select);
  return { group, select };
}

function setEvaluations(select, records, placeholder) {
  select.replaceChildren(option("", placeholder), ...records.map(record =>
    option(record.id, date(record.createdUtc) + " · " + record.id.slice(0, 12))));
}

function renderEvaluationResult(value, title, target = "review-evidence") {
  const { evaluation, evidence, review } = value;
  const { result } = review;
  const output = element("article", null, "evaluation-result");
  const precision = evidence.precision;
  const ratio = precision.value === null ? "Sin dictámenes adjudicados"
    : `${precision.numerator} de ${precision.denominator} afirmaciones con dictamen de cualquier procedencia quedaron respaldadas`;
  output.append(element("h3", title), element("p", evaluation.id, "compact"),
    badge(statusLabel[result.status] ?? result.status), element("p", result.message),
    element("p", ratio), element("p", judgmentOriginsSummary(value.origins), "compact"),
    element("p", `Respaldadas: ${evidence.correctSupported}. Respaldo insuficiente: ${evidence.insufficientEvidence}. Contradichas: ${evidence.incorrect}. Pendientes: ${evidence.pending}.`, "compact"));
  if (result.details) output.append(element("p",
    `Omisiones de contexto: ${result.details.contextOmissions}. Omisiones de entrada: ${result.details.promptOmissions}.`, "compact"));
  const trace = element("details");
  trace.append(element("summary", "Ejecución, huellas y revisiones fijadas"),
    element("p", `Ejecución ${review.metadata.id} · Método ${evaluation.inputs.version}`, "compact"),
    element("p", `Huella de ejecución ${evaluation.inputs.reviewSha256}`, "compact"),
    element("p", `Huella del cálculo ${evaluation.measurementSha256}`, "compact"));
  const entries = element("ol");
  for (const [index, claim] of (result.claims ?? []).entries()) {
    const item = element("li");
    const entry = review.judgments.find(judgment => judgment.claimIndex === index);
    item.append(element("p", claim.text),
      element("p", entry ? judgmentLabel(entry)
        : "Pendiente en esta evaluación", "compact"));
    if (entry?.note) item.append(element("p", entry.note, "judgment-note"));
    if (entry) item.append(element("p", entry.id, "compact"));
    for (const evidence of claim.evidence ?? [claim])
      item.append(reviewCitation(result.citations.find(citation => citation.id === evidence.evidenceId), evidence.quote, target));
    entries.append(item);
  }
  if (entries.childElementCount) trace.append(entries);
  else for (const citation of result.citations) trace.append(reviewCitation(citation, undefined, target));
  output.append(trace);
  return output;
}

function renderEvaluationPanel(view, signal) {
  const panel = element("details", null, "review-evaluation");
  const base = `/api/reviews/${view.metadata.id}/evaluations`;
  panel.append(element("summary", "Evaluación retrospectiva"),
    element("p", "Fija una revisión por afirmación o déjala pendiente. Este ensayo usa dictámenes posteriores a la respuesta.", "compact"));
  const form = element("form", null, "judgment-form");
  const picks = (view.result.claims ?? []).map((_, index) => {
    const pick = evaluationPicker(`Dictamen para afirmación ${index + 1}`, "Pendiente");
    form.append(pick.group);
    return pick.select;
  });
  function fillPins(keep) {
    for (const [index, select] of picks.entries()) {
      const entries = (view.judgments ?? []).filter(entry => entry.claimIndex === index);
      const chosen = keep ? select.value : entries.at(-1)?.id ?? "";
      select.replaceChildren(option("", "Pendiente"), ...entries.map(entry =>
        option(entry.id, judgmentLabel(entry))));
      select.value = chosen;
    }
  }
  fillPins(false);
  panel.addEventListener("judgment-saved", () => fillPins(true));
  if (!picks.length) form.append(element("p", "Esta ejecución carece de afirmaciones con dictamen.", "compact"));
  const save = element("button", "Guardar evaluación", "secondary");
  const { group, select } = evaluationPicker("Evaluación guardada", "Elige una evaluación");
  const status = element("p", "", "compact");
  status.setAttribute("role", "status");
  const result = element("div");
  form.append(save);
  panel.append(form, group, status, result);
  const options = { signal };
  let busy = false;
  async function run(action) {
    if (busy) return;
    busy = true;
    save.disabled = select.disabled = true;
    status.textContent = "Consultando evaluación…";
    result.replaceChildren();
    try { await action(); status.textContent = ""; }
    catch (error) { if (error.name !== "AbortError") status.textContent = error.message; }
    finally { busy = save.disabled = select.disabled = false; }
  }
  async function refresh() {
    const records = await api(base, options);
    setEvaluations(select, records, "Elige una evaluación");
  }
  let loaded = false;
  panel.addEventListener("toggle", () => {
    if (panel.open && !loaded) void run(async () => { await refresh(); loaded = true; });
  });
  form.addEventListener("submit", event => {
    event.preventDefault();
    const judgmentIds = picks.map(select => select.value || null);
    void run(async () => {
      const value = await api(base, { signal, method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ judgmentIds }) });
      await refresh();
      loaded = true;
      select.value = value.evaluation.id;
      result.append(renderEvaluationResult(value, "Evaluación guardada"));
    });
  });
  select.addEventListener("change", () => {
    result.replaceChildren();
    if (!select.value) return;
    void run(async () => {
      const value = await api(base + "/" + encodeURIComponent(select.value), options);
      result.append(renderEvaluationResult(value, "Evaluación guardada"));
    });
  });
  return panel;
}

function renderEvaluationComparison(left, right, signal) {
  const panel = element("details", null, "panel");
  panel.append(element("summary", "Comparar evaluaciones guardadas"));
  const a = evaluationPicker("Primera evaluación", "Elige una evaluación");
  const b = evaluationPicker("Segunda evaluación", "Elige una evaluación");
  const form = element("form", null, "judgment-form");
  const submit = element("button", "Comparar evaluaciones", "secondary");
  a.select.required = b.select.required = true;
  submit.disabled = true;
  const status = element("p", "", "compact");
  status.setAttribute("role", "status");
  const result = element("div");
  form.append(a.group, b.group, submit);
  panel.append(form, status, result);
  let loaded = false;
  panel.addEventListener("toggle", async () => {
    if (!panel.open || loaded) return;
    loaded = true;
    try {
      const [first, second] = await Promise.all([left, right].map(id => api(`/api/reviews/${id}/evaluations`, { signal })));
      setEvaluations(a.select, first, "Elige una evaluación");
      setEvaluations(b.select, second, "Elige una evaluación");
      submit.disabled = !first.length || !second.length;
      if (submit.disabled) status.textContent = "Guarda una evaluación para cada ejecución antes de compararlas.";
    } catch (error) {
      loaded = false;
      if (error.name !== "AbortError") status.textContent = error.message;
    }
  });
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (submit.disabled) return;
    submit.disabled = true;
    status.textContent = "Cargando evaluaciones fijadas…";
    result.replaceChildren();
    try {
      const query = new URLSearchParams({ leftEvaluation: a.select.value, rightEvaluation: b.select.value });
      const comparison = await api(`/api/reviews/${left}/compare/${right}/evaluations?${query}`, { signal });
      const cards = element("div", null, "review-comparison");
      cards.append(renderEvaluationResult(comparison.left, "Primera evaluación"), renderEvaluationResult(comparison.right, "Segunda evaluación"));
      if (comparison.references) result.append(renderJudgmentComparison(comparison.references, "Dictámenes fijados"));
      result.append(cards);
      status.textContent = comparison.differences.length ? "Cambios registrados: " + comparison.differences.join(", ")
        : "Condiciones registradas compatibles.";
    } catch (error) {
      if (error.name !== "AbortError") status.textContent = error.message;
    } finally { submit.disabled = false; }
  });
  return panel;
}

function renderJudgmentComparison(references, title = "Dictámenes por afirmación") {
  const panel = element("section", null, "panel");
  panel.append(element("h3", title),
    element("p", `Afirmaciones revisadas: ${references.leftReviewed} en la primera ejecución y ${references.rightReviewed} en la segunda.`));
  if (!references.canAlign) {
    panel.append(element("p", "Las condiciones cambiaron. Consulta los dictámenes de cada ejecución por separado."));
    return panel;
  }
  const reviewed = references.pairs.filter(pair => pair.leftVerdict || pair.rightVerdict);
  if (!reviewed.length) {
    panel.append(element("p", "Todavía no hay afirmaciones coincidentes con dictamen."));
    return panel;
  }
  const rows = element("ul");
  for (const pair of reviewed) {
    const left = pair.leftVerdict ? judgmentLabels[pair.leftVerdict] + " (" + judgmentOrigin(pair.leftOrigin) + ")" : "Sin dictamen";
    const right = pair.rightVerdict ? judgmentLabels[pair.rightVerdict] + " (" + judgmentOrigin(pair.rightOrigin) + ")" : "Sin dictamen";
    const difference = pair.leftVerdict && pair.rightVerdict && pair.leftVerdict !== pair.rightVerdict ? " · Desacuerdo" : "";
    rows.append(element("li", `Afirmación ${pair.leftIndex + 1} de la primera: ${left} · Afirmación ${pair.rightIndex + 1} de la segunda: ${right}${difference}`));
  }
  panel.append(rows);
  return panel;
}

function reviewCitation(citation, quote, target = "review-evidence") {
  const location = window.documentDocxEvidence?.locationText(citation)
    ?? (citation.page ? `Página ${citation.page}` : `Byte ${citation.byteOffset} · ${citation.byteLength} bytes`);
  const button = element("button", citation.unitPath + " · " + location, "secondary");
  button.type = "button";
  button.addEventListener("click", () => openEvidence(citation, quote, target));
  return button;
}

async function showReview() {
  const left = byId("review-left").value;
  const right = byId("review-right").value;
  if (!left) return;
  state.reviewRequest?.abort();
  const current = new AbortController();
  state.reviewRequest = current;
  clearReview();
  const status = byId("review-status");
  status.textContent = "Cargando revisión…";
  try {
    const comparison = right && right !== left;
    const path = "/api/reviews/" + encodeURIComponent(left) + (comparison ? "/compare/" + encodeURIComponent(right) : "");
    const value = await api(path, { signal: current.signal });
    if (!comparison) {
      byId("review-results").append(renderReview(value, true, current.signal));
      status.textContent = "Ejecución guardada";
      return;
    }
    const labels = { SameConditions: "Condiciones registradas compatibles", ModelOrPromptChanged: "Cambió el modelo o el prompt",
      ConditionsChanged: "Cambiaron las condiciones de la consulta" };
    const grid = element("div", null, "review-comparison");
    grid.append(renderReview(value.left), renderReview(value.right));
    const area = byId("review-results");
    if (value.references) area.append(renderJudgmentComparison(value.references));
    if (value.left.result && value.right.result) area.append(renderEvaluationComparison(left, right, current.signal));
    area.append(grid);
    status.textContent = labels[value.compatibility] + (value.differences.length ? " · " + value.differences.join(", ") : "");
  } catch (error) {
    if (error.name !== "AbortError") status.textContent = error.message;
  }
}

async function queryPoints(question, choice = null) {
  const parameters = currentQueryParameters();
  const request = { kind: "points", controller: new AbortController(), generation: ++state.queryGeneration, parameters };
  state.activeSearch = request; state.querying = true; state.displayedResult = false; renderModes();
  const current = () => state.activeSearch === request && request.generation === state.queryGeneration
    && sameQueryParameters(parameters, currentQueryParameters());
  byId("results").replaceChildren(); state.evidenceRequest?.abort(); state.evidenceRequest = null;
  byId("evidence-body").textContent = "Esperando evidencia de esta consulta.";
  byId("query-status").textContent = "Consultando la fuente autorizada de puntos…";
  try {
    const result = await window.pointsQuery.read(question, choice, request.controller.signal);
    if (!current()) return;
    // Citation/choice controls remain valid after completion until the next input or query invalidates them.
    const displayed = () => request.generation === state.queryGeneration && sameQueryParameters(parameters, currentQueryParameters());
    byId("query-status").textContent = window.pointsQuery.render(result, byId("results"), byId("evidence-body"), displayed,
      selected => { if (!state.querying && displayed()) void queryPoints(question, selected); });
    state.displayedResult = true;
  } catch (error) {
    if (current() && error.name !== "AbortError") byId("query-status").textContent = "Fuente de puntos no disponible. No se pueden determinar cifras.";
  } finally {
    if (state.activeSearch === request) { state.activeSearch = null; state.querying = false; renderModes(); }
  }
}

byId("query-form").addEventListener("submit", async event => {
  event.preventDefault();
  if (state.workspace?.mode === "federated") {
    if (state.querying || state.operating) return;
    if (!state.federatedSearch) {
      byId("query-status").textContent = "La consulta federada no está disponible en este host.";
      return;
    }
    await state.federatedSearch.search(byId("query").value, byId("mode").value);
    return;
  }
  if (state.querying || state.operating) return;
  if (window.pointsQuery?.matches(byId("query").value)) {
    await queryPoints(byId("query").value.trim()); return;
  }
  const parameters = currentQueryParameters();
  const { query, mode, resultId, expandDocxTableRows, docxRowMaxSegments, docxRowMaxUtf8Bytes, maxQueryTerms } = parameters;
  if (!query) {
    byId("query-status").textContent = "Escribe una pregunta o términos de búsqueda.";
    byId("query").focus();
    return;
  }
  const save = !byId("save-review-label").hidden && byId("save-review").checked;
  if (save && (state.pendingReview?.query !== query || state.pendingReview.mode !== mode || state.pendingReview.expandDocxTableRows !== expandDocxTableRows || state.pendingReview.docxRowMaxSegments !== docxRowMaxSegments || state.pendingReview.docxRowMaxUtf8Bytes !== docxRowMaxUtf8Bytes || state.pendingReview.maxQueryTerms !== maxQueryTerms))
    state.pendingReview = { query, mode, expandDocxTableRows, docxRowMaxSegments, docxRowMaxUtf8Bytes, maxQueryTerms, id: crypto.randomUUID() };
  const reviewId = save ? state.pendingReview.id : null;
  const request = { generation: ++state.queryGeneration, parameters, reviewId };
  state.activeSearch = request;
  state.querying = true;
  state.displayedResult = false;
  renderModes();
  if (state.workspace?.management) {
    renderSources();
    renderMaintenanceLibraryAccess();
    renderLibraryControls();
  }
  byId("query-status").textContent = "Consultando el corpus…";
  byId("results").replaceChildren();
  state.evidenceRequest?.abort();
  state.evidenceRequest = null;
  byId("evidence-body").textContent = "Abre una cita para inspeccionar el original.";
  try {
    const result = await api("/api/search", {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ query, mode, resultId, reviewId, expandDocxTableRows, docxRowMaxSegments, docxRowMaxUtf8Bytes, maxQueryTerms })
    });
    if (reviewId && state.pendingReview?.id === reviewId) state.pendingReview = null;
    if (state.activeSearch !== request || request.generation !== state.queryGeneration
      || !sameQueryParameters(request.parameters, currentQueryParameters())) return;
    renderResults(result);
  } catch (error) {
    if (state.activeSearch === request && request.generation === state.queryGeneration
      && sameQueryParameters(request.parameters, currentQueryParameters()))
      byId("query-status").textContent = error.message;
  } finally {
    if (state.activeSearch === request) state.activeSearch = null;
    state.querying = false;
    renderModes();
    if (state.workspace?.management) {
      renderSources();
      renderMaintenanceLibraryAccess();
      renderLibraryControls();
    }
  }
});

byId("review-form").addEventListener("submit", event => {
  event.preventDefault();
  void showReview();
});

byId("docx-row").addEventListener("change", () => { invalidateQueryDisplay(); renderScopes(); });
for (const id of ["docx-row-segments", "docx-row-bytes", "query-terms"]) byId(id).addEventListener("change", invalidateQueryDisplay);
byId("query").addEventListener("input", () => { invalidateQueryDisplay(); renderScopes(); });
byId("mode").addEventListener("change", () => {
  invalidateQueryDisplay();
  renderScopes();
});
byId("code-cancel").addEventListener("click", cancelCodeOperation);
byId("scope").addEventListener("change", () => {
  invalidateQueryDisplay();
  renderScopes();
});
byId("reload").addEventListener("click", async () => {
  await refresh();
});
byId("library-sync").addEventListener("click", () => {
  if (state.workspace?.management?.ingestionBudget?.requiresReingestion) {
    location.hash = "#mantenimientos?tipo=documentos&vista=publicar";
    return;
  }
  return operateLibrary(syncLibrary, result => ({
  Published: "Se publicaron " + result.library.publishedDocuments + " documentos. Ya puedes abrir Consulta.",
  Unchanged: "La publicación ya está al día.",
  Blocked: result.library.blocked ?? "La sincronización quedó bloqueada."
})[result.outcome] ?? "Estado actualizado.", { start: "Sincronizando documentos. Esto puede tardar…" });
});
byId("filter-source").addEventListener("change", renderActivity);
byId("filter-state").addEventListener("change", renderActivity);
window.addEventListener("hashchange", () => switchPage(true));
switchPage();
void refresh();
