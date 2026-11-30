"use strict";

// Mantenimientos → Conectores: alta, edición, prueba, descubrimiento, sincronización, historial y documentos
// de fuentes externas. Nunca pide ni muestra secretos: solo nombres de variables de entorno.
const connectorsApi = "/api/connectors";
const connectorKinds = { ConfluenceCloud: "Confluence Cloud", Sitemap: "Sitio web (sitemap)" };
const connectorRunKinds = { Test: "Prueba de conexión", Discover: "Descubrimiento", Sync: "Sincronización" };
const connectorRunStatus = {
  Running: ["En curso", "warning"], Succeeded: ["Correcta", "good"], Partial: ["Con incidencias", "warning"],
  Failed: ["Fallida", "bad"], Cancelled: ["Cancelada", ""]
};
const connectorItemStates = {
  Active: ["Publicado", "good"], DeletedAtOrigin: ["Eliminado en origen", "warning"],
  Excluded: ["Excluido", "bad"], Retired: ["Retirado", ""]
};
let connectorsController = null;
let connectorsPoll = null;
let connectorsSelected = null;

function clearConnectorsMaintenance() {
  connectorsController?.abort();
  connectorsController = null;
  if (connectorsPoll) clearTimeout(connectorsPoll);
  connectorsPoll = null;
  document.getElementById("connectors-maintenance")?.replaceChildren();
}

function connectorDate(value) {
  if (!value) return "—";
  return new Date(value).toLocaleString("es", { dateStyle: "short", timeStyle: "medium" });
}

function connectorStatusBadge(status) {
  const [label, tone] = connectorRunStatus[status] ?? [status, ""];
  return badge(label, tone);
}

async function loadConnectorsMaintenance(params) {
  connectorsController?.abort();
  const controller = new AbortController();
  connectorsController = controller;
  const host = document.getElementById("connectors-maintenance");
  if (!host) return;
  if (!host.childElementCount) host.replaceChildren(element("p", "Cargando conectores…", "muted"));
  try {
    const overview = await api(connectorsApi, { signal: controller.signal });
    if (controller.signal.aborted) return;
    const requested = params?.get?.("fuente");
    if (requested) connectorsSelected = requested;
    renderConnectors(host, overview, controller.signal);
  } catch (error) {
    if (!controller.signal.aborted) host.replaceChildren(element("p", "No se pudieron cargar los conectores. " + (error.message ?? ""), "results-status"));
  }
}

function connectorsReload() {
  void loadConnectorsMaintenance(navigationRoute().params);
}

async function connectorPost(path, body, method = "POST") {
  return api(path, { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body ?? {}) });
}

function renderConnectors(host, overview, signal) {
  const root = element("div", null, "connectors");
  const status = element("p", "", "connectors-status");
  status.setAttribute("role", "status");
  status.setAttribute("aria-live", "polite");
  if (overview.fixtureMode) {
    const banner = element("section", null, "panel connectors-banner");
    banner.append(element("h3", "Modo de ensayo"),
      element("p", "Los orígenes son ficticios y viven en memoria: " + overview.fixture.confluenceSite + " y " + overview.fixture.sitemapUrl
        + ". Credenciales de ensayo: variables " + overview.fixture.emailVariable + " y " + overview.fixture.tokenVariable + ".", "muted compact"));
    const advance = element("button", "Simular cambio en el origen", "secondary");
    advance.type = "button";
    advance.id = "connectors-fixture-advance";
    advance.addEventListener("click", async () => {
      try {
        const result = await connectorPost(connectorsApi + "/fixture/advance");
        status.textContent = result.message;
      } catch (error) { status.textContent = error.message; }
    });
    banner.append(element("p", "Cambios aplicados al origen: " + overview.fixture.step + " de 2.", "muted compact"), advance);
    root.append(banner);
  }
  if (!overview.publicationAvailable)
    root.append(element("p", "Esta Web se inició sin proveedor de embeddings: las copias se actualizan pero no se publican hasta reiniciar con --provider.", "results-status"));

  const toolbar = element("div", null, "connectors-toolbar");
  const create = element("button", "Nueva fuente");
  create.type = "button";
  create.id = "connectors-new";
  toolbar.append(create, element("p", "Cada fuente publica una biblioteca propia de hasta " + overview.libraryDocumentLimit
    + " documentos. El inventario de lectura sigue en Fuentes.", "muted compact"));
  root.append(toolbar, status);

  const formHost = element("div");
  root.append(formHost);
  create.addEventListener("click", () => renderConnectorForm(formHost, null, overview, status));

  const list = element("div", null, "connectors-list");
  list.setAttribute("aria-label", "Fuentes de conectores");
  if (!overview.sources.length) list.append(element("p", "Aún no hay fuentes. Crea una para empezar.", "muted"));
  for (const view of overview.sources) list.append(connectorCard(view, overview, formHost, status));
  root.append(list);

  const detail = element("section", null, "panel connectors-detail");
  detail.id = "connectors-detail";
  root.append(detail);
  host.replaceChildren(root);
  const selected = overview.sources.find(view => view.source.id === connectorsSelected) ?? overview.sources[0];
  if (selected) void renderConnectorDetail(detail, selected, status, signal);
  else detail.hidden = true;
  const running = overview.sources.find(view => view.activeRun);
  if (running) connectorsWatch(running.activeRun.id, status);
}

function connectorCard(view, overview, formHost, status) {
  const source = view.source;
  const card = element("article", null, "panel connectors-card");
  card.dataset.connectorId = source.id;
  if (source.id === connectorsSelected) card.classList.add("selected");
  const heading = element("div", null, "connectors-card-heading");
  heading.append(element("h3", source.title), badge(connectorKinds[source.kind] ?? source.kind),
    badge(source.enabled ? "Activa" : "Pausada", source.enabled ? "good" : "warning"));
  if (view.activeRun) heading.append(badge("Ejecución en curso", "warning"));
  else if (view.lastRun) heading.append(connectorStatusBadge(view.lastRun.status));
  if (view.pendingPublication) heading.append(badge("Publicación pendiente", "warning"));
  card.append(heading);
  const scope = source.kind === "ConfluenceCloud"
    ? (source.settings.siteUrl ?? "") + " · espacio " + (source.settings.spaceKey ?? "")
    : (source.settings.sitemapUrl ?? "") + ((source.settings.pathPrefixes ?? []).length ? " · " + source.settings.pathPrefixes.join(", ") : "");
  card.append(element("p", scope, "muted compact connectors-scope"));
  const facts = element("dl", null, "connectors-facts");
  const fact = (label, value) => { facts.append(element("dt", label), element("dd", String(value))); };
  fact("Publicados", view.activeDocuments);
  fact("Eliminados en origen", view.deletedAtOrigin);
  fact("Excluidos", view.excluded);
  fact("Retirados", view.retired);
  fact("Biblioteca", source.libraryId + (view.library?.publishedId ? " · " + view.library.publishedId.slice(0, 10) : " · sin publicar"));
  fact("Última ejecución", view.lastRun ? connectorDate(view.lastRun.finishedUtc ?? view.lastRun.startedUtc) : "—");
  if (source.kind === "ConfluenceCloud")
    fact("Credencial", view.credentialsAvailable ? "Variables definidas" : "Faltan: " + view.missingVariables.join(", "));
  card.append(facts);

  const actions = element("div", null, "connectors-actions");
  const action = (label, handler, secondary = true, disabled = false) => {
    const button = element("button", label, secondary ? "secondary" : "");
    button.type = "button";
    button.disabled = disabled;
    button.addEventListener("click", handler);
    actions.append(button);
    return button;
  };
  const busy = Boolean(view.activeRun);
  const start = async (path, body, label) => {
    try {
      const run = await connectorPost(connectorsApi + "/" + encodeURIComponent(source.id) + path, body);
      connectorsSelected = source.id;
      status.textContent = label + " iniciada.";
      connectorsWatch(run.id, status);
      connectorsReload();
    } catch (error) { status.textContent = error.message; }
  };
  action("Sincronizar", () => start("/sync", { full: false }, "Sincronización"), false, busy || !source.enabled);
  action("Sincronización completa", () => start("/sync", { full: true }, "Sincronización completa"), true, busy || !source.enabled);
  action("Probar conexión", () => start("/test", {}, "Prueba de conexión"), true, busy);
  action("Descubrir", () => start("/discover", {}, "Descubrimiento"), true, busy);
  action("Editar", () => renderConnectorForm(formHost, view, overview, status), true, busy);
  action(source.enabled ? "Pausar" : "Activar", async () => {
    try {
      await connectorPost(connectorsApi + "/" + encodeURIComponent(source.id) + "/state", { enabled: !source.enabled, expectedRevision: source.revision });
      status.textContent = source.enabled ? "Fuente pausada." : "Fuente activada.";
      connectorsReload();
    } catch (error) { status.textContent = error.message; }
  }, true, busy);
  action("Ver detalle", () => { connectorsSelected = source.id; connectorsReload(); });
  card.append(actions);
  return card;
}

function connectorsWatch(runId, status) {
  if (connectorsPoll) clearTimeout(connectorsPoll);
  const tick = async () => {
    try {
      const run = await api("/api/connector-runs/" + encodeURIComponent(runId));
      const phase = document.getElementById("connectors-run-phase");
      if (phase) phase.textContent = (connectorRunKinds[run.kind] ?? run.kind) + ": " + run.phase;
      if (run.status === "Running") { connectorsPoll = setTimeout(tick, 1000); return; }
      connectorsPoll = null;
      status.textContent = (connectorRunKinds[run.kind] ?? run.kind) + " " + (connectorRunStatus[run.status]?.[0] ?? run.status).toLowerCase()
        + (run.error ? ": " + run.error : ".");
      connectorsReload();
    } catch { connectorsPoll = null; }
  };
  connectorsPoll = setTimeout(tick, 600);
}

function connectorField(label, name, value, options = {}) {
  const group = element("label", label, "code-field");
  const input = element(options.multiline ? "textarea" : "input");
  input.name = name;
  if (!options.multiline) input.type = options.type ?? "text";
  input.autocomplete = "off";
  input.spellcheck = false;
  if (options.min !== undefined) input.min = String(options.min);
  if (options.max !== undefined) input.max = String(options.max);
  if (options.placeholder) input.placeholder = options.placeholder;
  if (options.rows) input.rows = options.rows;
  input.value = value ?? "";
  group.append(input);
  if (options.hint) group.append(element("small", options.hint, "muted"));
  return group;
}

function renderConnectorForm(host, view, overview, status) {
  const editing = Boolean(view);
  const source = view?.source;
  const form = element("form", null, "panel connectors-form");
  form.id = "connectors-form";
  form.noValidate = true;
  form.append(element("h3", editing ? "Editar «" + source.title + "»" : "Nueva fuente"));
  const kind = element("select");
  kind.name = "kind";
  for (const [value, label] of Object.entries(connectorKinds)) kind.append(option(value, label));
  kind.value = source?.kind ?? "ConfluenceCloud";
  kind.disabled = editing;
  const kindGroup = element("label", "Tipo", "code-field");
  kindGroup.append(kind);
  const fixture = overview.fixture;
  form.append(kindGroup,
    connectorField("Nombre", "title", source?.title ?? ""),
    connectorField("Identificador (opcional)", "id", source?.id ?? "", { placeholder: "se genera del nombre", hint: editing ? "No se puede cambiar." : "Minúsculas, dígitos y guiones." }));
  if (editing) form.querySelector("[name=id]").disabled = true;
  const confluence = element("fieldset", null, "connectors-kind");
  confluence.dataset.kind = "ConfluenceCloud";
  confluence.append(element("legend", "Confluence Cloud"),
    connectorField("Sitio", "siteUrl", source?.settings.siteUrl ?? fixture?.confluenceSite ?? "", { placeholder: "https://empresa.atlassian.net" }),
    connectorField("Clave del espacio", "spaceKey", source?.settings.spaceKey ?? ""),
    connectorField("Variable de entorno con el correo", "emailVariable", source?.credentials.emailVariable ?? fixture?.emailVariable ?? "", { placeholder: "CONFLUENCE_EMAIL" }),
    connectorField("Variable de entorno con el token de API", "tokenVariable", source?.credentials.tokenVariable ?? fixture?.tokenVariable ?? "",
      { placeholder: "CONFLUENCE_TOKEN", hint: "Escribe el NOMBRE de la variable, nunca el token. El valor se lee en el servidor al ejecutar." }));
  const sitemap = element("fieldset", null, "connectors-kind");
  sitemap.dataset.kind = "Sitemap";
  sitemap.append(element("legend", "Sitio web"),
    connectorField("URL del sitemap", "sitemapUrl", source?.settings.sitemapUrl ?? fixture?.sitemapUrl ?? "", { placeholder: "https://docs.ejemplo.com/sitemap.xml" }),
    connectorField("Prefijos de ruta (uno por línea)", "pathPrefixes", (source?.settings.pathPrefixes ?? []).join("\n"),
      { multiline: true, rows: 2, placeholder: "/docs/", hint: "Opcional. Usa Descubrir para ver cuántas URL hay por sección." }),
    connectorField("Pausa entre solicitudes (ms)", "minDelayMilliseconds", source?.settings.minDelayMilliseconds ?? 500, { type: "number", min: 0, max: 10000 }));
  const common = element("fieldset", null, "connectors-kind");
  common.append(element("legend", "Publicación"),
    connectorField("Máximo de documentos", "maxDocuments", source?.settings.maxDocuments ?? overview.libraryDocumentLimit,
      { type: "number", min: 1, max: overview.libraryDocumentLimit, hint: "Si el alcance supera el máximo, la sincronización se detiene sin cambiar nada." }));
  const policy = element("select");
  policy.name = "deletionPolicy";
  policy.append(option("Keep", "Conservar la copia y marcarla (recomendado)"), option("Retire", "Retirar la copia de la publicación"));
  policy.value = source?.deletionPolicy ?? "Keep";
  const policyGroup = element("label", "Si un elemento se elimina en el origen", "code-field");
  policyGroup.append(policy);
  common.append(policyGroup);
  form.append(confluence, sitemap, common);
  const sync = () => {
    confluence.hidden = kind.value !== "ConfluenceCloud";
    sitemap.hidden = kind.value !== "Sitemap";
  };
  kind.addEventListener("change", sync);
  sync();
  const actions = element("div", null, "connectors-actions");
  const save = element("button", editing ? "Guardar cambios" : "Crear fuente");
  save.type = "submit";
  const cancel = element("button", "Cancelar", "secondary");
  cancel.type = "button";
  cancel.addEventListener("click", () => host.replaceChildren());
  actions.append(save, cancel);
  const feedback = element("p", "", "connectors-status");
  feedback.setAttribute("role", "alert");
  form.append(actions, feedback);
  form.addEventListener("submit", async event => {
    event.preventDefault();
    const value = name => form.querySelector("[name=" + name + "]")?.value?.trim() ?? "";
    const isConfluence = kind.value === "ConfluenceCloud";
    for (const name of ["emailVariable", "tokenVariable"]) {
      const text = value(name);
      if (isConfluence && text && (!/^[A-Z_][A-Z0-9_]{0,63}$/.test(text) || text.length > 40)) {
        feedback.textContent = "Escribe el nombre de una variable de entorno (A-Z, 0-9, _), no su valor.";
        return;
      }
    }
    const body = {
      title: value("title"), kind: kind.value, id: editing ? undefined : (value("id") || undefined),
      expectedRevision: editing ? source.revision : undefined,
      deletionPolicy: policy.value,
      settings: isConfluence
        ? { siteUrl: value("siteUrl"), spaceKey: value("spaceKey"), maxDocuments: Number(value("maxDocuments")), pageSize: 25, minDelayMilliseconds: 500 }
        : { sitemapUrl: value("sitemapUrl"), pathPrefixes: value("pathPrefixes").split(/\r?\n/).map(x => x.trim()).filter(Boolean),
            maxDocuments: Number(value("maxDocuments")), pageSize: 25, minDelayMilliseconds: Number(value("minDelayMilliseconds")) },
      credentials: isConfluence ? { emailVariable: value("emailVariable"), tokenVariable: value("tokenVariable") } : {}
    };
    try {
      const saved = await connectorPost(connectorsApi + (editing ? "/" + encodeURIComponent(source.id) : ""), body, editing ? "PUT" : "POST");
      connectorsSelected = saved.source.id;
      host.replaceChildren();
      status.textContent = editing ? "Cambios guardados (revisión " + saved.source.revision + ")." : "Fuente creada. Prueba la conexión antes de sincronizar.";
      connectorsReload();
    } catch (error) { feedback.textContent = error.message; }
  });
  host.replaceChildren(form);
  form.querySelector("[name=title]").focus();
}

async function renderConnectorDetail(detail, view, status, signal) {
  const source = view.source;
  detail.hidden = false;
  detail.replaceChildren(element("h3", "Detalle de «" + source.title + "»"));
  const phase = element("p", view.activeRun ? (connectorRunKinds[view.activeRun.kind] ?? "") + ": " + view.activeRun.phase : "", "connectors-phase");
  phase.id = "connectors-run-phase";
  if (view.activeRun) {
    const cancel = element("button", "Cancelar ejecución", "secondary");
    cancel.type = "button";
    cancel.addEventListener("click", async () => {
      try { await connectorPost("/api/connector-runs/" + encodeURIComponent(view.activeRun.id) + "/cancel"); status.textContent = "Cancelación solicitada."; }
      catch (error) { status.textContent = error.message; }
    });
    detail.append(phase, cancel);
  }
  const [runs, documents] = await Promise.all([
    api(connectorsApi + "/" + encodeURIComponent(source.id) + "/runs", { signal }).catch(() => []),
    api(connectorsApi + "/" + encodeURIComponent(source.id) + "/documents", { signal }).catch(() => [])
  ]);
  if (signal.aborted) return;
  detail.append(connectorDocumentsTable(source, documents, status), connectorSearch(source), connectorRunsTable(runs), connectorConfigHistory(source));
}

function connectorDocumentsTable(source, documents, status) {
  const section = element("section", null, "connectors-block");
  section.append(element("h4", "Documentos incorporados"));
  if (!documents.length) { section.append(element("p", "Sin documentos todavía. Ejecuta una sincronización.", "muted")); return section; }
  const table = element("table", null, "connectors-table");
  const head = element("tr");
  for (const label of ["Documento", "Estado", "Versión", "Actualizado", "Acceso", "Acciones"]) head.append(element("th", label));
  table.append(element("thead"), element("tbody"));
  table.tHead.append(head);
  for (const entry of documents) {
    const item = entry.item;
    const row = element("tr");
    const titleCell = element("td");
    if (item.originUrl) {
      const link = element("a", item.title);
      link.href = item.originUrl;
      link.target = "_blank";
      link.rel = "noopener noreferrer";
      titleCell.append(link);
    } else titleCell.append(document.createTextNode(item.title));
    if (item.reason) titleCell.append(element("small", item.reason, "muted connectors-reason"));
    const [stateLabel, tone] = connectorItemStates[item.state] ?? [item.state, ""];
    const stateCell = element("td");
    stateCell.append(badge(item.retiredByUser && item.state === "Retired" ? "Retirado manualmente" : stateLabel, tone));
    const accessCell = element("td", entry.published ? (entry.allowed ? "Visible" : "Oculto") : "—");
    const actionsCell = element("td", null, "connectors-row-actions");
    const act = (label, body, path) => {
      const button = element("button", label, "secondary");
      button.type = "button";
      button.addEventListener("click", async () => {
        try {
          await connectorPost(connectorsApi + "/" + encodeURIComponent(source.id) + path, body);
          status.textContent = label + ": hecho.";
          connectorsReload();
        } catch (error) { status.textContent = error.message; }
      });
      actionsCell.append(button);
    };
    if (entry.published) act(entry.allowed ? "Ocultar" : "Mostrar", { externalId: item.externalId, allowed: !entry.allowed }, "/documents/access");
    if (item.state === "Retired" && item.retiredByUser) act("Reincorporar", { externalId: item.externalId, retired: false }, "/documents/retire");
    else if (item.state === "Active" || item.state === "DeletedAtOrigin") act("Retirar", { externalId: item.externalId, retired: true }, "/documents/retire");
    row.append(titleCell, stateCell, element("td", item.version ?? "—"), element("td", connectorDate(item.updatedUtc)), accessCell, actionsCell);
    table.tBodies[0].append(row);
  }
  section.append(table);
  return section;
}

function connectorSearch(source) {
  const section = element("section", null, "connectors-block");
  section.append(element("h4", "Buscar en esta fuente"));
  const form = element("form", null, "connectors-search");
  const input = element("input");
  input.type = "search";
  input.name = "query";
  input.placeholder = "Pregunta o términos";
  input.setAttribute("aria-label", "Buscar en los documentos de esta fuente");
  const submit = element("button", "Buscar");
  submit.type = "submit";
  const results = element("ol", null, "connectors-results");
  form.append(input, submit);
  form.addEventListener("submit", async event => {
    event.preventDefault();
    results.replaceChildren(element("li", "Buscando…", "muted"));
    try {
      const result = await connectorPost(connectorsApi + "/" + encodeURIComponent(source.id) + "/search", { query: input.value });
      results.replaceChildren();
      if (!result.citations.length) results.append(element("li", "Sin resultados en la publicación vigente.", "muted"));
      for (const citation of result.citations) {
        const item = element("li");
        const title = element(citation.originUrl ? "a" : "strong", citation.title ?? citation.unitPath);
        if (citation.originUrl) { title.href = citation.originUrl; title.target = "_blank"; title.rel = "noopener noreferrer"; }
        item.append(title, element("p", citation.text.length > 400 ? citation.text.slice(0, 400) + "…" : citation.text, "compact"));
        results.append(item);
      }
    } catch (error) { results.replaceChildren(element("li", error.message, "results-status")); }
  });
  section.append(form, results);
  return section;
}

function connectorRunsTable(runs) {
  const section = element("section", null, "connectors-block");
  section.append(element("h4", "Historial de ejecuciones"));
  if (!runs.length) { section.append(element("p", "Sin ejecuciones.", "muted")); return section; }
  const list = element("div", null, "connectors-runs");
  for (const run of runs) {
    const details = element("details", null, "connectors-run");
    const summary = element("summary");
    const c = run.counters;
    summary.append(connectorStatusBadge(run.status), document.createTextNode(" " + (connectorRunKinds[run.kind] ?? run.kind)
      + (run.kind === "Sync" ? (run.full ? " completa" : " incremental") : "") + " · " + connectorDate(run.startedUtc)
      + (run.kind === "Sync" ? " · +" + c.added + " ~" + c.updated + " =" + c.unchanged + " ×" + (c.deletedAtOrigin + c.retired) + " excl. " + c.excluded + " err. " + c.errors : "")
      + " · " + run.requests + " solicitudes"));
    details.append(summary);
    if (run.error) details.append(element("p", run.error, "results-status"));
    if (run.checks?.length) {
      const checks = element("ul", null, "connectors-checks");
      for (const check of run.checks) {
        const li = element("li");
        li.append(badge(check.passed ? "OK" : "Falla", check.passed ? "good" : "bad"), document.createTextNode(" " + check.label + ": " + check.detail));
        checks.append(li);
      }
      details.append(checks);
    }
    if (run.containers?.length) {
      const containers = element("ul", null, "connectors-checks");
      for (const container of run.containers) containers.append(element("li", container.id + " — " + container.name + (container.detail ? " (" + container.detail + ")" : "")));
      details.append(element("p", "Contenedores disponibles:", "compact"), containers);
    }
    if (run.events?.length) {
      const events = element("ul", null, "connectors-events");
      for (const event of run.events) {
        const li = element("li", null, "connectors-event-" + event.level);
        li.append(document.createTextNode(event.message));
        if (event.originUrl) {
          const link = element("a", " origen");
          link.href = event.originUrl;
          link.target = "_blank";
          link.rel = "noopener noreferrer";
          li.append(link);
        }
        events.append(li);
      }
      details.append(events);
    }
    if (run.publicationAfter) details.append(element("p", "Publicación: " + (run.publicationBefore ?? "—").slice(0, 12) + " → " + run.publicationAfter.slice(0, 12), "muted compact"));
    list.append(details);
  }
  section.append(list);
  return section;
}

function connectorConfigHistory(source) {
  const section = element("section", null, "connectors-block");
  section.append(element("h4", "Historial de configuración"));
  const list = element("ol", null, "connectors-history");
  for (const change of [...source.history].reverse()) list.append(element("li", "Revisión " + change.revision + " · " + connectorDate(change.atUtc) + " · " + change.summary));
  section.append(list);
  return section;
}
