"use strict";

let repositorySourcePage;
let repositoryOperation;
let repositoryPreview;
let repositoryCommit;
let repositoryTransition;
const repositoryTransitionKey = "rag.repository-maintenance-transition";

function clearRepositorySources() {
  repositorySourcePage?.abort();
  repositorySourcePage = null;
  if (repositoryCommit) repositoryOperation = repositoryCommit;
  else {
    repositoryOperation?.abort();
    repositoryOperation = null;
  }
  repositoryPreview = null;
  for (const id of ["repository-code-sources", "maintenance-repository-sources"]) {
    const host = byId(id);
    if (host) host.replaceChildren();
  }
}

function repositoryRequest(path, method, payload, signal) {
  return api(path, {
    method,
    headers: payload ? { "Content-Type": "application/json" } : undefined,
    body: payload ? JSON.stringify(payload) : undefined,
    signal
  });
}

function repositoryField(label, value, type = "text") {
  const group = element("label", label);
  const input = element("input");
  input.type = type;
  input.value = value ?? "";
  group.append(input);
  return { group, input };
}

function repositorySelect(label, value) {
  const group = element("label", label);
  const select = element("select");
  select.append(option("Branch", "Rama"), option("Tag", "Etiqueta"), option("Commit", "Commit"));
  select.value = value ?? "Branch";
  group.append(select);
  return { group, input: select };
}

function repositoryError(host, message) {
  host.replaceChildren(element("p", message, "alert"));
}

function saveRepositoryTransition(transition) {
  repositoryTransition = transition;
  try { sessionStorage.setItem(repositoryTransitionKey, JSON.stringify(transition)); } catch {}
}

function readRepositoryTransition() {
  if (repositoryTransition) return repositoryTransition;
  try {
    const saved = sessionStorage.getItem(repositoryTransitionKey);
    repositoryTransition = saved ? JSON.parse(saved) : null;
  } catch { repositoryTransition = null; }
  return repositoryTransition && typeof repositoryTransition.id === "string" ? repositoryTransition : null;
}

function clearRepositoryTransition() {
  repositoryTransition = null;
  try { sessionStorage.removeItem(repositoryTransitionKey); } catch {}
}

function repositoryTransitionMatches(source, transition) {
  if (!source || source.id !== transition.id) return false;
  if (transition.kind === "register") {
    const expected = transition.expected;
    return source.active === true && !!expected && source.title === expected.title
      && source.provider === expected.provider && source.url === expected.url
      && source.refKind === expected.refKind && source.revision === expected.revision
      && (source.subfolder ?? null) === (expected.subfolder ?? null)
      && (expected.encodingName === undefined || source.profile?.encodingName === expected.encodingName);
  }
  if (transition.kind === "profile") return source.active === true
    && (source.sourceRevision ?? source.configurationRevision) === transition.sourceRevision
    && source.profileRevision === transition.profileRevision
    && source.profileId === transition.profileId && source.profileConfigured === true;
  if (source.configurationRevision !== transition.revision
    || source.lastOperationId !== transition.operationId) return false;
  if (transition.kind === "status") return source.active === transition.active;
  const expected = transition.expected;
  return !!expected && source.active === transition.active && source.title === expected.title
    && source.provider === expected.provider && source.url === expected.url
    && source.refKind === expected.refKind && source.revision === expected.revision
    && (source.subfolder ?? null) === (expected.subfolder ?? null);
}

function reconcileRepositoryTransition(catalog) {
  const transition = readRepositoryTransition();
  if (!transition) return null;
  if (repositoryCommit) return {
    id: transition.id, matches: null,
    notice: "Una confirmación previa sigue en curso. No vuelvas a enviarla; el catálogo se consultará al terminar."
  };
  const source = (catalog.sources ?? []).find(item => item.id === transition.id);
  const matches = repositoryTransitionMatches(source, transition);
  clearRepositoryTransition();
  if (transition.kind === "register") return {
    id: transition.id, matches,
    notice: matches
      ? transition.phase === "confirmed" ? "Repositorio registrado: " + transition.id + "."
        : "El catálogo muestra el repositorio esperado: " + transition.id + ". No se reenvió el registro."
      : "El catálogo no muestra la configuración prevista para " + transition.id
        + ". No se reenvió el registro; revisa el estado antes de actuar."
  };
  if (transition.kind === "profile") return {
    id: transition.id, matches,
    notice: matches
      ? "El catálogo confirma el perfil " + transition.profileRevision + " con huella " + transition.profileId + ". El inventario del snapshot sigue pendiente."
      : "El catálogo no confirma el perfil y la huella previstos. No se reenvió la operación; revisa el historial antes de actuar."
  };
  const action = transition.action === "Configure" ? "configuración"
    : transition.action === "Retire" ? "retiro" : "reactivación";
  return {
    id: transition.id, matches,
    notice: matches
      ? "El catálogo confirma la operación de " + action + " " + transition.id
        + " en la revisión " + transition.revision + "."
      : "El catálogo no confirma esa operación de " + action + " para " + transition.id
        + ". No se reenvió; revisa el estado antes de iniciar otra operación."
  };
}
async function refreshRepositoryIfVisible() {
  const route = navigationRoute();
  if (route.page === "mantenimientos" && maintenanceType(route.params) === "repositorios")
    await loadRepositorySources(route.params, { maintenance: true });
  else if (route.page === "fuentes")
    await loadRepositorySources(route.params, { maintenance: false });
}

async function loadRepositorySources(params = navigationRoute().params, { maintenance = navigationRoute().page === "mantenimientos", notice } = {}) {
  clearRepositorySources();
  const controller = new AbortController();
  repositorySourcePage = controller;
  const host = byId(maintenance ? "maintenance-repository-sources" : "repository-code-sources");
  if (!host) return;
  host.replaceChildren(element("p", "Cargando repositorios autorizados…", "muted"));
  try {
    const catalog = await api("/api/repository-code", { signal: controller.signal });
    if (controller.signal.aborted) return;
    const transition = reconcileRepositoryTransition(catalog);
    host.replaceChildren(element("h2", maintenance ? "Administrar repositorios" : "Historial de repositorios"),
      element("p", maintenance
        ? "Revisa cambios en fuentes autorizadas y confirma snapshots fijados a un commit."
        : "Consulta snapshots, compara citas y abre la revisión original."));
    if (notice) {
      const status = element("p", notice, "compact");
      status.setAttribute("role", "status");
      host.append(status);
    }
    if (transition) {
      const status = element("p", transition.notice, transition.matches === false ? "alert" : "compact");
      status.setAttribute("role", transition.matches === false ? "alert" : "status");
      host.append(status);
    }
    if (!catalog.configured) {
      host.append(element("p", "El catálogo de repositorios aún no está configurado en esta instancia.",
        "badge warning"));
      if (maintenance) host.append(element("p", "Para habilitarlo, quien administra el espacio debe iniciarlo con un catálogo de repositorios autorizado. La interfaz no guarda contraseñas ni tokens."));
      return;
    }
    if (catalog.fixtureMode) {
      host.append(element("p", "Modo de ensayo con respuestas ficticias locales.", "badge warning"));
    } else if (!catalog.synchronizationEnabled) {
      host.append(element("p", "Catálogo configurado · sincronización deshabilitada.", "badge warning"),
        element("p", "El historial disponible sigue siendo consultable. Para sincronizar, quien administra el espacio debe habilitar explícitamente la sincronización al iniciar el servicio.", "muted"));
    } else {
      host.append(element("p", "Catálogo configurado · sincronización habilitada en el servidor.", "badge good"));
    }
    if (maintenance && params.get("vista") === "alta") {
      host.append(documentMaintenanceActions(repositoryActionLink("Volver a repositorios")), repositoryRegistrationPanel(controller.signal, catalog));
      return;
    }
    const sources = catalog.sources ?? [];
    if (transition?.matches === true && maintenance) {
      const view = params.get("vista");
      const returningFromRegistration = transition.kind === "register" && view === "alta";
      const returningFromMaintenance = transition.kind !== "register" && params.get("repo") === transition.id
        && ["editar", "retirar", "reactivar"].includes(view);
      if (returningFromRegistration || returningFromMaintenance) {
        params = new URLSearchParams({ tipo: "repositorios", repo: transition.id });
        const target = "#mantenimientos?" + params.toString();
        history.replaceState(history.state, "", location.pathname + location.search + target);
      }
    }
    const selected = maintenance && sources.find(source => source.id === params.get("repo"));
    const revision = params.get("revisionRepo");
    const view = params.get("vista");
    if (selected && maintenance && view === "perfil") {
      host.append(documentMaintenanceActions(repositoryActionLink("Volver al repositorio", { repo: selected.id })),
        selected.active ? repositoryProfileEditor(selected, catalog, controller.signal)
          : documentMaintenancePanel("Perfil de an\u00e1lisis", "Reactiva el repositorio para cambiar su perfil declarativo."));
      return;
    }
    if (maintenance && ["editar", "retirar", "reactivar", "perfil"].includes(view) && !selected) {
      host.append(element("p", "No se encontró el repositorio solicitado en el catálogo.", "alert"));
      host.append(documentMaintenanceActions(repositoryActionLink("Volver a repositorios")));
      return;
    }
    if (selected && maintenance && view === "editar") {
      host.append(documentMaintenanceActions(repositoryActionLink("Volver a repositorios")),
        selected.active ? repositoryConfigurationEditor(selected, controller.signal, catalog)
          : element("p", "Reactiva primero el repositorio para cambiar su configuración.", "badge warning"));
      return;
    }
    if (selected && maintenance && (view === "retirar" || view === "reactivar")) {
      host.append(documentMaintenanceActions(repositoryActionLink("Volver a repositorios")),
        repositoryStatusChangePanel(selected, view === "reactivar", controller.signal));
      return;
    }
    if (selected && selected.active && revision) {
      host.append(documentMaintenanceActions(repositoryActionLink("Volver a repositorios")), element("h3", selected.title || selected.id));
      const source = "repo:" + selected.id + ":" + revision;
      const sourceRevision = repositorySourceRevision(selected);
      const profileRevision = repositoryProfileRevision(selected);
      if (sourceRevision === null || profileRevision === null) {
        host.append(element("p", "No se recibieron revisiones vigentes de origen y perfil. Actualiza el catálogo antes de consultar el snapshot.", "alert"));
        return;
      }
      const query = new URLSearchParams({ sourceRevision: String(sourceRevision), profileRevision: String(profileRevision) });
      const code = await api(codeApi(source) + "?" + query, { signal: controller.signal });
      if (!controller.signal.aborted) await renderMaintenanceInventory(host, code, source, controller.signal,
        message => void loadRepositorySources(params, { maintenance, notice: message }));
      return;
    }
    if (selected) {
      host.append(documentMaintenanceActions(repositoryActionLink("Volver a repositorios")), repositorySourceCard(selected, controller.signal, catalog, true));
      return;
    }
    if (maintenance) {
      const add = repositoryMaintenanceLink("Añadir repositorio", { vista: "alta" });
      add.className = "button";
      host.append(documentMaintenanceActions(add), codeTable(["Repositorio", "Proveedor", "Referencia", "Estado", "Perfil", "Rev. perfil"],
        sources.map(source => [repositoryMaintenanceLink(source.title || source.id, { repo: source.id }),
          repositoryProviderName(source.provider), source.revision, source.active ? "Activo" : "Retirado",
          source.profileConfigured === true ? (source.profile?.name ?? "Confirmado") : "Desconocido",
          source.profileRevision ?? "-"]),
        "El catálogo aún no contiene repositorios."));
    } else for (const source of sources) host.append(repositorySourceCard(source, controller.signal, catalog, false));
  } catch (error) {
    if (!controller.signal.aborted) repositoryError(host, repositoryActionableError(error.message));
  }
}

function repositoryMaintenanceLink(label, params = {}) {
  const link = element("a", label);
  link.href = "#mantenimientos?" + new URLSearchParams({ tipo: "repositorios", ...params });
  return link;
}

function repositoryActionLink(label, params = {}) {
  const link = repositoryMaintenanceLink(label, params);
  link.className = "button secondary";
  return link;
}

function repositoryProviderName(provider) {
  return {
    GitHub: "GitHub",
    BitbucketCloud: "Bitbucket Cloud",
    BitbucketServerDataCenter: "Bitbucket Server/Data Center",
    GitLab: "GitLab"
  }[provider] ?? "Proveedor desconocido";
}

const repositoryBitbucketServerProvider = "BitbucketServerDataCenter";

function repositoryBitbucketServerInstances(catalog) {
  return Array.isArray(catalog?.bitbucketServerInstances)
    ? catalog.bitbucketServerInstances.filter(value => typeof value === "string" && value.trim())
    : [];
}

function repositoryBitbucketServerAvailable(catalog) {
  const hasInstances = repositoryBitbucketServerInstances(catalog).length > 0;
  return hasInstances && (catalog?.bitbucketServerConfigured === true || catalog?.fixtureMode === true);
}

function repositoryProviderOptions(select, catalog, { includeUnavailableServer = false } = {}) {
  select.append(option("GitHub", "GitHub"), option("BitbucketCloud", "Bitbucket Cloud"));
  if (repositoryBitbucketServerAvailable(catalog) || includeUnavailableServer) {
    const server = option(repositoryBitbucketServerProvider, "Bitbucket Server/Data Center");
    server.disabled = !repositoryBitbucketServerAvailable(catalog);
    select.append(server);
  }
  select.append(option("GitLab", "GitLab"));
}

function repositoryBitbucketServerNotice(catalog) {
  const instances = repositoryBitbucketServerInstances(catalog);
  const baseNote = repositoryBitbucketServerAvailable(catalog)
    ? "Bases HTTPS permitidas por administración: " + instances.join(", ") + "."
    : "No hay una base HTTPS de Bitbucket Server/Data Center habilitada por administración.";
  const environmentNote = catalog?.fixtureMode
    ? "El modo de ensayo usa respuestas ficticias locales."
    : "La dirección base, la credencial y la conectividad de red requieren configuración administrativa.";
  return baseNote + " " + environmentNote
    + " Guardar el proveedor solo registra la configuración: no autoriza ni valida una conexión.";
}

function repositoryBitbucketServerInvalidUrlMessage() {
  return "Usa una URL HTTPS de una base administrada, con la ruta /projects/{projectKey}/repos/{slug} o /scm/{projectKey}/{slug}.git; sin credenciales, puerto, query, fragmento ni codificación porcentual.";
}

function repositoryBitbucketServerUrl(value, catalog, feedback) {
  let parsed;
  try { parsed = new URL(value.trim()); }
  catch { feedback.textContent = "Indica una URL HTTPS válida de Bitbucket Server/Data Center."; return null; }

  const input = value.trim();
  const authority = input.match(/^https:\/\/([^/]+)(?:\/|$)/i)?.[1] ?? "";
  const explicitPort = authority.startsWith("[")
    ? authority.slice(authority.indexOf("]") + 1).startsWith(":")
    : authority.includes(":");
  const rawPath = input.match(/^https:\/\/[^/?#]*(\/[^?#]*)?(?:[?#]|$)/i)?.[1] ?? "/";
  if (parsed.protocol !== "https:" || parsed.username || parsed.password || authority.includes("@")
    || parsed.port || explicitPort
    || /[?#%\\]/.test(input) || rawPath !== parsed.pathname) {
    feedback.textContent = repositoryBitbucketServerInvalidUrlMessage();
    return null;
  }

  if (!repositoryBitbucketServerAvailable(catalog)) {
    feedback.textContent = "Quien administra el servicio debe habilitar al menos una base HTTPS de Bitbucket Server/Data Center antes de registrar o editar este proveedor.";
    return null;
  }

  const segmentPattern = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/;
  for (const base of repositoryBitbucketServerInstances(catalog)) {
    let allowed;
    try { allowed = new URL(base); } catch { continue; }
    if (allowed.protocol !== "https:" || allowed.username || allowed.password || allowed.port
      || allowed.search || allowed.hash || parsed.origin !== allowed.origin) continue;

    const basePath = allowed.pathname.replace(/\/+$/, "");
    const prefix = basePath + "/";
    if (!parsed.pathname.startsWith(prefix)) continue;
    const parts = parsed.pathname.slice(prefix.length).split("/");
    let projectKey;
    let slug;
    let cloneUrl = false;
    if (parts.length === 4 && parts[0] === "projects" && parts[2] === "repos") {
      projectKey = parts[1];
      slug = parts[3];
    } else if (parts.length === 3 && parts[0] === "scm" && parts[2].endsWith(".git")) {
      projectKey = parts[1];
      slug = parts[2].slice(0, -4);
      cloneUrl = true;
    } else continue;

    if (!segmentPattern.test(projectKey) || projectKey.endsWith(".") || slug.endsWith(".git")
      || !segmentPattern.test(slug) || slug.endsWith(".")) continue;

    const canonical = new URL(allowed.href);
    canonical.pathname = prefix + "projects/" + projectKey + "/repos/" + slug;
    if (!cloneUrl) canonical.pathname = parsed.pathname;
    return canonical;
  }

  feedback.textContent = "La URL debe usar exactamente una base HTTPS permitida por administración y la ruta de repositorio Bitbucket Server/Data Center indicada.";
  return null;
}

function repositoryProviderHint(provider, catalog) {
  if (provider === repositoryBitbucketServerProvider) {
    return repositoryBitbucketServerNotice(catalog)
      + " Se acepta la URL del repositorio o su URL de clonación HTTPS habitual.";
  }
  return repositoryBitbucketServerAvailable(catalog) ? ""
    : "Bitbucket Server/Data Center aparecerá cuando administración habilite una base HTTPS permitida; la dirección base, credencial y red requieren configuración administrativa.";
}

function repositoryProviderHintElement(provider, catalog) {
  const hint = element("small", repositoryProviderHint(provider, catalog), "muted compact");
  hint.hidden = !hint.textContent;
  return hint;
}

function repositoryEncodingField(value = "") {
  const group = element("label", "Codificacion declarada (sin deteccion automatica)");
  const input = element("select"); input.required = true;
  input.append(option("", "Selecciona una codificacion"), option("utf-8", "UTF-8"), option("iso-8859-1", "Latin-1 (ISO-8859-1)"), option("us-ascii", "ASCII"));
  input.value = value ?? ""; group.append(input); return {group, input};
}

function repositoryRegistrationPanel(pageSignal, catalog) {
  const panel = documentMaintenancePanel("Preparar registro de repositorio", "La referencia queda en borrador hasta que confirmes. El registro se guarda localmente; no se clona ni descarga contenido, no inicia una sincronización y no guarda credenciales. Tras el registro, puedes editar nombre, URL, referencia y alcance desde este mantenimiento; cada cambio crea una revision y conserva el historial.");
  panel.append(element("p", catalog.synchronizationEnabled
    ? "La sincronización de red está habilitada en el servicio. Este formulario solo prepara el registro; no inicia una sincronización."
    : "La sincronización de red está deshabilitada en el servicio. Este formulario no la habilita ni intenta clonar el repositorio.",
    catalog.synchronizationEnabled ? "badge good" : "badge warning"));
  const form = element("form", null, "judgment-form repository-form maint-fields");
  const id = repositoryField("Identificador", ""); id.input.required = true; id.input.pattern = "[a-z0-9][a-z0-9_\\-]{0,63}";
  const title = repositoryField("Nombre visible", ""); title.input.required = true; title.input.maxLength = 120;
  const provider = element("label", "Proveedor");
  const providerSelect = element("select");
  repositoryProviderOptions(providerSelect, catalog);
  const providerHint = repositoryProviderHintElement(providerSelect.value, catalog);
  provider.append(providerSelect, providerHint);
  providerSelect.addEventListener("change", () => {
    providerHint.textContent = repositoryProviderHint(providerSelect.value, catalog);
    providerHint.hidden = !providerHint.textContent;
  });
  const url = repositoryField("URL HTTPS", "", "url"); url.input.required = true; url.input.maxLength = 2048;
  const refKind = repositorySelect("Tipo de referencia", "Branch");
  const revision = repositoryField("Rama, etiqueta o SHA", ""); revision.input.required = true; revision.input.maxLength = 255;
  const subfolder = repositoryField("Subcarpeta (opcional)", ""); subfolder.input.maxLength = 512;
  const encoding = repositoryEncodingField();
  const previewButton = element("button", "Preparar vista previa", "secondary"); previewButton.type = "submit"; previewButton.disabled = !!repositoryOperation;
  const feedback = element("p", "", "compact"); feedback.setAttribute("role", "status");
  const result = element("div", null, "review-results");
  let frozen = null;
  const clearDraft = () => { frozen = null; result.replaceChildren(); };
  for (const input of [id.input, title.input, providerSelect, url.input, refKind.input, revision.input, subfolder.input, encoding.input])
    input.addEventListener("input", clearDraft);
  form.append(id.group, title.group, provider, url.group, refKind.group, revision.group, subfolder.group, encoding.group,
    documentMaintenanceActions(previewButton), feedback, result);
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (!form.reportValidity() || repositoryOperation) return;
    const parsed = repositoryParseUrl(providerSelect.value, url.input.value, catalog, feedback);
    if (!parsed) return;
    if (!frozen) frozen = { payload: {
      id: id.input.value.trim(), title: title.input.value.trim(), provider: providerSelect.value,
      url: parsed.href.replace(/\/$/, ""), refKind: refKind.input.value,
      revision: revision.input.value.trim(), subfolder: subfolder.input.value.trim() || null, encodingName: encoding.input.value
    } };
    const controller = new AbortController(); repositoryOperation = controller;
    pageSignal.addEventListener("abort", () => controller.abort(), { once: true });
    previewButton.disabled = true; feedback.textContent = "Preparando el borrador…";
    try {
      const response = await repositoryRequest("/api/repository-code/registration/preview", "POST", frozen.payload, controller.signal);
      if (controller.signal.aborted || pageSignal.aborted) return;
      if(response.encodingName !== frozen.payload.encodingName) throw new Error("La codificacion de la vista previa no coincide.");
      frozen.previewId = response.previewId;
      result.replaceChildren(repositoryRegistrationPreview(frozen, feedback, pageSignal, () => { frozen = null; }));
      feedback.textContent = "Vista previa lista. Confirma explícitamente para registrar la configuración.";
    } catch (error) {
      if (!controller.signal.aborted) feedback.textContent = repositoryActionableError(error.message);
    } finally {
      if (repositoryOperation === controller) repositoryOperation = null;
      previewButton.disabled = false;
    }
  });
  panel.append(form);
  return panel;
}

function repositoryRegistrationPreview(frozen, feedback, pageSignal, discard) {
  const box = element("section", null, "panel");
  const value = frozen.payload;
  box.append(element("h4", "Revisa el registro"), element("p", value.title + " · " + value.provider, "compact"),
    element("p", value.url, "compact"),
    element("p", value.refKind + ": " + value.revision + (value.subfolder ? " · " + value.subfolder : " · raíz"), "compact"));
  box.append(element("p", "Codificacion declarada: " + value.encodingName + ". No se detecta automaticamente; los demas datos del perfil siguen desconocidos.", "badge warning"));
  if (value.provider === repositoryBitbucketServerProvider) {
    box.append(element("p", "Solo se registra la configuración; este paso no conecta ni verifica acceso. En producción, la dirección base, la credencial y la red dependen de configuración administrativa.", "badge warning"));
  }
  const confirm = element("button", "Confirmar registro", "secondary"); confirm.type = "button";
  const cancel = element("button", "Descartar borrador", "secondary"); cancel.type = "button";
  cancel.addEventListener("click", () => {
    if (repositoryCommit) return;
    discard();
    box.remove();
    feedback.textContent = "Borrador descartado; no se registró ningún repositorio.";
  });
  confirm.addEventListener("click", async () => {
    if (repositoryOperation || pageSignal.aborted || !frozen.previewId) return;
    const routeAtStart = location.hash;
    const transition = {
      kind: "register", id: value.id, active: true,
      expected: {
        title: value.title, provider: value.provider, url: value.url,
        refKind: value.refKind, revision: value.revision, subfolder: value.subfolder, encodingName: value.encodingName
      },
      phase: "pending"
    };
    saveRepositoryTransition(transition);
    const controller = new AbortController();
    repositoryOperation = controller;
    repositoryCommit = controller;
    confirm.disabled = true;
    cancel.disabled = true;
    confirm.textContent = "Confirmando registro…";
    feedback.textContent = "Registrando configuración…";
    feedback.setAttribute("role", "status");
    try {
      await repositoryRequest("/api/repository-code/registration/confirm", "POST",
        { ...frozen.payload, previewId: frozen.previewId }, controller.signal);
      saveRepositoryTransition({ ...transition, phase: "confirmed" });
      if (!pageSignal.aborted && location.hash === routeAtStart)
        location.hash = repositoryMaintenanceLink("", { repo: value.id }).getAttribute("href");
    } catch (error) {
      saveRepositoryTransition({ ...transition, phase: "uncertain" });
      feedback.className = "alert";
      feedback.setAttribute("role", "alert");
      feedback.textContent = controller.signal.aborted
        ? "La confirmación se interrumpió. El catálogo se consultará al volver; no la envíes otra vez."
        : "No se pudo confirmar el resultado. El catálogo se consultará antes de permitir otro intento.";
    } finally {
      if (repositoryOperation === controller) repositoryOperation = null;
      if (repositoryCommit === controller) repositoryCommit = null;
      void refreshRepositoryIfVisible();
    }
  });
  box.append(documentMaintenanceActions(confirm, cancel));
  return box;
}
function repositorySourceCard(source, pageSignal, catalog, maintenance) {
  const card = element("article", null, "panel review-card repository-card");
  const provider = repositoryProviderName(source.provider);
  card.append(element("h3", source.title || source.id), badge(source.active ? "Autorizado" : "Retirado",
    source.active ? "good" : "warning"), badge(provider));
  card.append(element("p", source.url, "compact"));
  if (source.provider === repositoryBitbucketServerProvider)
    card.append(element("p", repositoryBitbucketServerNotice(catalog), "badge warning"));
  if (source.private) {
    card.append(element("p", source.credentialReferenceConfigured
      ? "Repositorio privado · la credencial se administra en el servidor y se comprueba al sincronizar."
      : "Repositorio privado · falta declarar la referencia de credencial administrada por el servidor.",
      source.credentialReferenceConfigured ? "muted compact" : "badge warning"));
  }
  const endpoint = "/api/repository-code/" + encodeURIComponent(source.id);
  const historyButton = element("button", "Ver historial", "secondary");
  historyButton.type = "button";
  const history = element("div", null, "review-results");
  historyButton.addEventListener("click", async () => {
    if (repositoryOperation) return;
    historyButton.disabled = true;
    history.textContent = "Leyendo historial de snapshots…";
    const controller = new AbortController();
    repositoryOperation = controller;
    try {
      const result = await repositoryRequest(endpoint + "/history", "GET", null, controller.signal);
      if (!controller.signal.aborted && !pageSignal.aborted)
        history.replaceChildren(renderRepositoryHistory(source, result, { endpoint, pageSignal, maintenance }));
    } catch (error) {
      if (!controller.signal.aborted && !pageSignal.aborted) history.textContent = repositoryActionableError(error.message);
    } finally {
      if (repositoryOperation === controller) repositoryOperation = null;
      historyButton.disabled = !!repositoryOperation;
    }
  });
  if (!source.active) {
    card.append(element("p", "La fuente está retirada. El historial conserva los snapshots y las configuraciones anteriores.", "muted"));
    if (maintenance) card.append(documentMaintenanceActions(
      repositoryActionLink("Reactivar repositorio", { repo: source.id, vista: "reactivar" })));
    card.append(historyButton, history);
    return card;
  }

  if (!maintenance) {
    card.append(element("p", "Configuración autorizada: " + source.refKind + " " + source.revision
      + (source.subfolder ? " · " + source.subfolder : " · raíz"), "muted compact"),
      historyButton, history);
    return card;
  }

  const configuration = [
    "URL: " + source.url,
    "Referencia: " + source.refKind + " " + source.revision,
    "Alcance: " + (source.subfolder || "raíz")
  ].join(" · ");
  const compare = element("p", "Configuración vigente · revisión " + (source.configurationRevision ?? "desconocida")
    + ": " + configuration + ".", "muted compact");
  const managementActions = documentMaintenanceActions(
    repositoryActionLink("Editar configuración", { repo: source.id, vista: "editar" }),
    repositoryActionLink(source.profileConfigured === true ? "Revisar perfil de an\u00e1lisis" : "Configurar perfil de an\u00e1lisis",
      { repo: source.id, vista: "perfil" }),
    repositoryActionLink("Retirar repositorio", { repo: source.id, vista: "retirar" }));
  const profilePanel = documentMaintenancePanel("Perfil de an\u00e1lisis",
    source.profileConfigured === true
      ? "Hay un perfil declarativo confirmado. Rev\u00edsalo por separado de la URL, referencia, subcarpeta y sincronizaci\u00f3n."
      : "El perfil sigue desconocido. Decl\u00e1ralo por separado; no se infiere desde el repositorio ni desde sus citas.");
  profilePanel.append(badge(source.profileConfigured === true ? "Perfil confirmado" : "Perfil desconocido",
    source.profileConfigured === true ? "good" : "warning"));
  if (source.profileConfigured === true) {
    profilePanel.append(element("p", "Perfil: " + (source.profile?.name ?? "Nombre no informado")
      + " \u00b7 revisi\u00f3n " + (source.profileRevision ?? "desconocida"), "compact"),
      element("p", "Huella del perfil: " + (source.profileId ?? "No informada"), "compact"));
    const unknowns = Array.isArray(source.unknowns) ? source.unknowns : [];
    profilePanel.append(element("p", unknowns.length
      ? "Datos sin declarar: " + unknowns.join(", ") + "."
      : "El cat\u00e1logo no informa campos desconocidos.", "muted compact"));
  } else {
    profilePanel.append(element("p", "El perfil declarativo no acredita una versi\u00f3n instalada de OpenEdge/AVM ni la ejecuci\u00f3n de tareas.", "muted compact"));
  }
  profilePanel.append(documentMaintenanceActions(repositoryActionLink(source.profileConfigured === true ? "Abrir perfil" : "Declarar perfil",
    { repo: source.id, vista: "perfil" })));
  const output = element("div", null, "review-results");
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const form = element("form", null, "judgment-form repository-form maint-fields");
  const previewButton = element("button", "Preparar sincronización", "secondary");
  previewButton.type = "submit";
  const isBitbucketServer = source.provider === repositoryBitbucketServerProvider;
  const serverUrlFeedback = element("p", "", "compact");
  const serverUrl = isBitbucketServer
    ? repositoryParseUrl(source.provider, source.url, catalog, serverUrlFeedback)
    : null;
  const serverUrlReady = !isBitbucketServer || !!serverUrl;
  const canPreview = (!!catalog.fixtureMode || !!catalog.synchronizationEnabled) && serverUrlReady;
  previewButton.disabled = !canPreview || !!repositoryOperation;
  if (!serverUrlReady) previewButton.title = serverUrlFeedback.textContent;
  else if (!canPreview) previewButton.title = "La sincronización está deshabilitada en esta instancia.";
  const cancelButton = element("button", "Cancelar solicitud", "secondary");
  cancelButton.type = "button";
  cancelButton.hidden = true;
  cancelButton.addEventListener("click", () => repositoryOperation?.abort());
  const actionNote = element("p", isBitbucketServer && !serverUrlReady
    ? serverUrlFeedback.textContent
    : catalog.fixtureMode
      ? "Ensayo local con respuestas ficticias; esta vista no usa credenciales reales."
      : canPreview
        ? "Al pulsar Preparar sincronización, el servidor consultará el proveedor autorizado y fijará un commit para que lo revises antes de confirmar."
        : "La sincronización está deshabilitada; esta pantalla no contacta con el proveedor.",
    isBitbucketServer && !serverUrlReady ? "badge warning" : "muted compact");
  form.append(compare, actionNote, documentMaintenanceActions(previewButton, cancelButton), feedback, output);
  form.addEventListener("submit", event => {
    event.preventDefault();
    if (repositoryOperation || !form.reportValidity()) return;
    if (isBitbucketServer && !serverUrlReady) {
      feedback.textContent = serverUrlFeedback.textContent;
      return;
    }
    if (!catalog.fixtureMode && !catalog.synchronizationEnabled) {
      feedback.textContent = "La sincronización está deshabilitada. Solicita a quien administra el servicio que la habilite explícitamente.";
      return;
    }
    const parsed = repositoryParseUrl(source.provider, source.url, catalog, feedback);
    if (!parsed) return;
    if (!source.revision || source.revision.length > 255) {
      feedback.textContent = "La referencia autorizada no es válida.";
      return;
    }
    void previewRepository(source, endpoint, {
      url: parsed.href.replace(/\/$/, ""), refKind: source.refKind, revision: source.revision,
      subfolder: source.subfolder ?? null
    }, { form, previewButton, cancelButton, feedback, output, historyButton, history, endpoint, pageSignal, maintenance });
  });
  const editor = element("details", null, "maint-group");
  editor.append(element("summary", "Preparar sincronización"), form);
  card.append(managementActions, profilePanel, historyButton, editor, history);
  return card;
}

function repositorySourceRevision(source) {
  const revision = Number(source.sourceRevision ?? source.configurationRevision);
  return Number.isSafeInteger(revision) && revision > 0 ? revision : null;
}

function repositoryProfileRevision(source) {
  const revision = Number(source.profileRevision);
  return Number.isSafeInteger(revision) && revision > 0 ? revision : null;
}

function repositoryProfileValue(value) {
  if (!value || typeof value !== "object") return null;
  return value.profile && typeof value.profile === "object" ? value.profile : value;
}

function repositoryProfileSummary(label, profileValue, profileId, unknowns) {
  const profile = repositoryProfileValue(profileValue);
  const section = element("section", null, "maintenance-task");
  section.append(element("h4", label));
  if (!profile) {
    section.append(element("p", "Perfil no disponible.", "badge warning"));
    return section;
  }
  const pathValue = profile.proPath === null || profile.proPath === undefined
    ? "Desconocido" : profile.proPath.length ? profile.proPath.join("\n") : "Vacío confirmado";
  const definesValue = profile.defines === null || profile.defines === undefined
    ? "Desconocidos" : Object.keys(profile.defines).length ? JSON.stringify(profile.defines) : "Vacíos confirmados";
  section.append(codeTable(["Campo", "Valor"], [
    ["Nombre", profile.name ?? "-"],
    ["Versión ABL declarada", profile.languageVersion ?? "Desconocida"],
    ["Codificación", profile.encodingName ?? "Desconocida"],
    ["Versión de esquema declarada", profile.schemaVersion ?? "Desconocida"],
    ["PROPATH relativo", pathValue],
    ["Comparación de includes", profile.includePathComparison ?? "Exacta histórica; sin política declarada"],
    ["Defines", definesValue],
    ["Huella del perfil", profileId ?? "-"],
    ["Datos sin declarar", Array.isArray(unknowns) ? (unknowns.length ? unknowns.join(", ") : "Ninguno informado") : "No confirmados"]
  ], "Perfil no disponible."));
  return section;
}

function repositoryProfileFields(profile = null) {
  const name = codeField("Nombre del perfil", profile?.name ?? "");
  name.input.required = true;
  name.input.maxLength = 120;
  const language = codeField("Versión ABL declarada (en blanco: desconocida)", profile?.languageVersion ?? "");
  language.input.maxLength = 128;
  const schema = codeField("Versión de esquema declarada (en blanco: desconocida)", profile?.schemaVersion ?? "");
  schema.input.maxLength = 128;
  const proPath = codeField("PROPATH relativo, una ruta por línea", profile?.proPath?.join("\n") ?? "", true);
  proPath.input.maxLength = 32768;
  const proPathEmpty = element("input");
  proPathEmpty.type = "checkbox";
  proPathEmpty.checked = Array.isArray(profile?.proPath) && profile.proPath.length === 0;
  const proPathEmptyLabel = element("label", "Confirmo que el PROPATH está vacío");
  proPathEmptyLabel.prepend(proPathEmpty);
  proPath.input.addEventListener("input", () => { if (proPath.input.value.trim()) proPathEmpty.checked = false; });
  const proPathHelp = element("p", "Sin rutas y sin marcar: desconocido. Marcado: vacío confirmado. Cada ruta se declara relativa a la carpeta del snapshot.", "muted compact");
  const defines = codeField("Defines declarados (objeto JSON)", profile?.defines == null ? "" : JSON.stringify(profile.defines, null, 2), true);
  defines.input.rows = 4;
  defines.input.placeholder = "En blanco: desconocidos. Usa {} para confirmar que no hay defines.";
  const encoding = repositoryEncodingField(profile?.encodingName);
  const fields = element("div", null, "judgment-form repository-form maint-fields");
  fields.append(name.group, language.group, encoding.group, schema.group, proPath.group,
    proPathEmptyLabel, proPathHelp, defines.group,
    element("p", "Los datos no declarados permanecen desconocidos. El perfil es declarativo y no demuestra compatibilidad real con OpenEdge/AVM.", "muted compact"));
  return {
    element: fields,
    controls: [name.input, language.input, encoding.input, schema.input, proPath.input, proPathEmpty, defines.input],
    read() {
      const optional = field => field.input.value.trim() || null;
      const paths = proPath.input.value.split(/\r?\n/).map(path => path.trim().replaceAll("\\", "/")).filter(Boolean);
      if (paths.length > 64 || paths.some(path => path.length > 512))
        return { error: "PROPATH admite hasta 64 rutas relativas de hasta 512 caracteres cada una." };
      if (proPathEmpty.checked && paths.length)
        return { error: "El PROPATH no puede tener rutas y marcarse como vacío." };
      let variables = null;
      if (defines.input.value.trim()) {
        try { variables = JSON.parse(defines.input.value); }
        catch { return { error: "Defines requiere un objeto JSON válido." }; }
        if (!variables || Array.isArray(variables) || typeof variables !== "object"
          || Object.values(variables).some(value => typeof value !== "string"))
          return { error: "Cada define requiere una clave y un valor de texto." };
        const entries = Object.entries(variables);
        if (entries.length > 64 || entries.some(([key, value]) => key.length > 128 || value.length > 512))
          return { error: "Defines admite hasta 64 claves de hasta 128 caracteres y valores de hasta 512." };
      }
      return { profile: {
        name: name.input.value.trim(),
        languageVersion: optional(language),
        encodingName: encoding.input.value,
        schemaVersion: optional(schema),
        proPath: proPathEmpty.checked ? [] : paths.length ? paths : null,
        defines: variables,
        ...(profile?.includePathComparison == null ? {} : { includePathComparison: profile.includePathComparison })
      } };
    }
  };
}

function repositoryProfilePreviewMatches(source, change, profile, preview) {
  const proposed = repositoryProfileValue(preview?.proposed);
  return !!preview && preview.sourceId === source.id && preview.action === "ConfigureProfile"
    && preview.expectedSourceRevision === change.expectedSourceRevision
    && preview.expectedProfileRevision === change.expectedProfileRevision
    && preview.sourceRevision === change.expectedSourceRevision
    && preview.profileRevision === change.expectedProfileRevision + 1
    && /^[0-9a-f]{32}$/.test(preview.previewId ?? "")
    && /^[0-9a-f]{64}$/.test(preview.profileId ?? "")
    && Array.isArray(preview.unknowns)
    && preview.snapshotsPreserved === true
    && preview.requiresResync === false
    && preview.requiresReinventory === true
    && preview.analysisCurrent === false
    && proposed?.name === profile.name
    && proposed?.languageVersion === profile.languageVersion
    && proposed?.encodingName === profile.encodingName
    && proposed?.schemaVersion === profile.schemaVersion
    && JSON.stringify(proposed?.proPath ?? null) === JSON.stringify(profile.proPath)
    && JSON.stringify(proposed?.defines ?? null) === JSON.stringify(profile.defines)
    && (proposed?.includePathComparison ?? null) === (profile.includePathComparison ?? null);
}

function repositoryProfilePreviewPanel(source, change, profile, preview, controls) {
  const box = documentMaintenancePanel("Vista previa del perfil",
    "Revisa la huella y los campos declarados. Confirmar cambia solo el perfil; después requiere actualizar el inventario local del snapshot.");
  box.append(element("p", "Origen sin cambios · revisión " + preview.sourceRevision
    + " · perfil de " + preview.expectedProfileRevision + " a " + preview.profileRevision, "compact"),
    repositoryProfileSummary("Perfil actual", preview.current, source.profileId, source.unknowns),
    repositoryProfileSummary("Perfil propuesto", preview.proposed, preview.profileId, preview.unknowns),
    element("p", "Motivo: " + preview.reason, "compact"),
    element("p", "Los snapshots se conservan y no se vuelve a contactar al proveedor. Se requiere un nuevo inventario local antes de ejecutar análisis con este perfil.", "muted compact"));
  const confirm = element("button", "Confirmar perfil", "secondary");
  confirm.type = "button";
  const discard = element("button", "Descartar vista previa", "secondary");
  discard.type = "button";
  const status = element("p", "", "compact");
  status.setAttribute("role", "status");
  discard.addEventListener("click", () => {
    if (repositoryCommit) return;
    controls.output.replaceChildren();
    controls.submit.disabled = false;
    controls.feedback.textContent = "Vista previa descartada. No se aplicó ningún cambio.";
  });
  confirm.addEventListener("click", () => void applyRepositoryProfile(
    source, change, profile, preview, controls.pageSignal, { ...controls, confirm, discard, feedback: status }));
  box.append(documentMaintenanceActions(confirm, discard), status);
  return box;
}

async function prepareRepositoryProfile(source, change, profile, controls) {
  const { pageSignal, form, submit, cancel, feedback, output } = controls;
  if (repositoryOperation || pageSignal.aborted) return;
  const endpoint = "/api/repository-code/" + encodeURIComponent(source.id) + "/maintenance/profile/preview";
  const controller = new AbortController();
  repositoryOperation = controller;
  pageSignal.addEventListener("abort", () => controller.abort(), { once: true });
  repositorySetFormDisabled(form, true);
  submit.disabled = true;
  cancel.hidden = false;
  feedback.className = "compact";
  feedback.setAttribute("role", "status");
  feedback.textContent = "Preparando la vista previa del perfil.";
  output.replaceChildren();
  try {
    const preview = await repositoryRequest(endpoint, "POST", { change, profile }, controller.signal);
    if (controller.signal.aborted || pageSignal.aborted) return;
    if (!repositoryProfilePreviewMatches(source, change, profile, preview)) {
      feedback.className = "alert";
      feedback.setAttribute("role", "alert");
      feedback.textContent = "El servidor devolvió una vista previa de perfil inconsistente. No la confirmes; actualiza el catálogo.";
      return;
    }
    output.replaceChildren(repositoryProfilePreviewPanel(source, change, profile, preview, controls));
    submit.disabled = true;
    feedback.textContent = "Revisa la huella, los campos desconocidos y las revisiones antes de confirmar.";
  } catch (error) {
    if (pageSignal.aborted) return;
    feedback.className = controller.signal.aborted ? "compact" : "alert";
    feedback.setAttribute("role", controller.signal.aborted ? "status" : "alert");
    feedback.textContent = controller.signal.aborted
      ? "Vista previa interrumpida. No se aplicó el cambio."
      : repositoryActionableError(error.message);
  } finally {
    if (repositoryOperation === controller) repositoryOperation = null;
    cancel.hidden = true;
    if (!pageSignal.aborted) {
      repositorySetFormDisabled(form, false);
      if (!output.childNodes.length) submit.disabled = false;
    }
  }
}

async function applyRepositoryProfile(source, change, profile, preview, pageSignal, controls) {
  if (repositoryOperation || pageSignal.aborted || !preview?.previewId) return;
  const routeAtStart = location.hash;
  const transition = {
    kind: "profile", id: source.id, operationId: change.operationId,
    sourceRevision: preview.sourceRevision, profileRevision: preview.profileRevision,
    profileId: preview.profileId, phase: "pending"
  };
  saveRepositoryTransition(transition);
  const controller = new AbortController();
  repositoryOperation = controller;
  repositoryCommit = controller;
  controls.confirm.disabled = true;
  controls.discard.disabled = true;
  controls.submit.disabled = true;
  repositorySetFormDisabled(controls.form, true);
  controls.confirm.textContent = "Aplicando perfil.";
  controls.feedback.setAttribute("role", "status");
  controls.feedback.textContent = "Aplicando el perfil confirmado.";
  try {
    const result = await repositoryRequest("/api/repository-code/" + encodeURIComponent(source.id)
      + "/maintenance/profile/apply", "POST", { change, profile, previewId: preview.previewId }, controller.signal);
    if (result.applied !== true || result.sourceRevision !== preview.sourceRevision
      || result.profileRevision !== preview.profileRevision || result.profileId !== preview.profileId
      || !Array.isArray(result.unknowns) || result.snapshotsPreserved !== true
      || result.analysisCurrent !== false) throw new Error("La respuesta no confirma las revisiones, huella y preservación previstas.");
    saveRepositoryTransition({ ...transition, phase: "confirmed" });
    if (!pageSignal.aborted && location.hash === routeAtStart)
      location.hash = repositoryMaintenanceLink("", { repo: source.id, vista: "perfil" }).getAttribute("href");
  } catch (error) {
    saveRepositoryTransition({ ...transition, phase: "uncertain" });
    controls.feedback.className = "alert";
    controls.feedback.setAttribute("role", "alert");
    controls.feedback.textContent = controller.signal.aborted
      ? "La confirmación se interrumpió. Se consultará el catálogo al volver; no la envíes otra vez."
      : "No se pudo verificar la confirmación. Se consultará el catálogo antes de iniciar otra operación.";
  } finally {
    if (repositoryOperation === controller) repositoryOperation = null;
    if (repositoryCommit === controller) repositoryCommit = null;
    void refreshRepositoryIfVisible();
  }
}

function repositoryProfileEditor(source, catalog, pageSignal) {
  const panel = documentMaintenancePanel("Perfil de análisis del repositorio",
    "Configura la interpretación de snapshots ya guardados. Este mantenimiento no cambia la URL, referencia, subcarpeta o credencial, no sincroniza y no inicia análisis.");
  const sourceRevision = repositorySourceRevision(source);
  const profileRevision = repositoryProfileRevision(source);
  panel.append(element("p", "Repositorio: " + source.title + " · ID fijo: " + source.id
    + " · revisión de origen " + (sourceRevision ?? "desconocida"), "muted compact"));
  if (source.profileConfigured === true) {
    panel.append(repositoryProfileSummary("Perfil confirmado, revisión " + (profileRevision ?? "desconocida"),
      source.profile, source.profileId, source.unknowns));
  } else {
    panel.append(element("p", "Perfil actual desconocido. La nueva declaración no hereda placeholders ni infiere versiones/configuración.", "badge warning"));
  }
  if (sourceRevision === null || profileRevision === null) {
    panel.append(element("p", "No se recibieron revisiones válidas del origen y del perfil. Actualiza el catálogo antes de preparar cambios.", "alert"));
    return panel;
  }
  const form = element("form", null, "judgment-form repository-form maint-fields");
  const profileFields = repositoryProfileFields(source.profileConfigured === true ? source.profile : null);
  const reason = repositoryReasonField();
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const output = element("div", null, "review-results");
  const submit = element("button", "Preparar vista previa", "secondary");
  submit.type = "submit";
  const cancel = element("button", "Cancelar solicitud", "secondary");
  cancel.type = "button";
  cancel.hidden = true;
  cancel.addEventListener("click", () => { if (repositoryOperation && !repositoryCommit) repositoryOperation.abort(); });
  submit.disabled = !!repositoryOperation;
  const controls = { pageSignal, form, submit, cancel, feedback, output };
  for (const input of [...profileFields.controls, reason.input]) {
    input.addEventListener("input", () => { output.replaceChildren(); submit.disabled = false; });
    input.addEventListener("change", () => { output.replaceChildren(); submit.disabled = false; });
  }
  form.append(profileFields.element, reason.group, documentMaintenanceActions(submit, cancel), feedback, output);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const trimmedReason = repositoryValidatedReason(reason.input);
    if (!form.reportValidity() || repositoryOperation) return;
    const read = profileFields.read();
    if (read.error) {
      feedback.className = "alert";
      feedback.setAttribute("role", "alert");
      feedback.textContent = read.error;
      return;
    }
    reason.input.value = trimmedReason;
    const change = {
      action: "ConfigureProfile",
      expectedSourceRevision: sourceRevision,
      expectedProfileRevision: profileRevision,
      operationId: crypto.randomUUID(),
      reason: trimmedReason
    };
    void prepareRepositoryProfile(source, change, read.profile, controls);
  });
  panel.append(form);
  const history = documentMaintenancePanel("Historial del perfil",
    "Las revisiones de perfil son independientes del historial de URL, referencia, subcarpeta y snapshots.");
  const historyContent = element("div", null, "review-results");
  historyContent.append(element("p", "Leyendo historial de perfiles.", "muted compact"));
  history.append(historyContent);
  panel.append(history);
  void repositoryRequest("/api/repository-code/" + encodeURIComponent(source.id) + "/history", "GET", null, pageSignal)
    .then(result => { if (!pageSignal.aborted) historyContent.replaceChildren(renderRepositoryProfileHistory(result)); })
    .catch(error => { if (!pageSignal.aborted) historyContent.replaceChildren(element("p", repositoryActionableError(error.message), "alert")); });
  return panel;
}

function renderRepositoryProfileHistory(result) {
  const rows = Array.isArray(result.profileRevisions) ? result.profileRevisions : [];
  if (!rows.length) return element("p", "No hay revisiones de perfil registradas.", "muted compact");
  return codeTable(["Rev. perfil", "Fecha", "Cambio", "Huella", "Datos sin declarar", "Motivo"], rows.map(row => [
    row.number ?? "-",
    row.action === "Initial" && Date.parse(row.atUtc) === 0 ? "Perfil inicial" : date(row.atUtc),
    row.action === "Initial" ? "Inicial" : row.action === "ConfigureProfile" ? "Configuración" : row.action ?? "Desconocido",
    row.profileId ?? "-",
    Array.isArray(row.unknowns) ? (row.unknowns.length ? row.unknowns.join(", ") : "Ninguno informado") : "No confirmado",
    row.reason || "-"
  ]), "No hay revisiones de perfil registradas.");
}

function repositoryMaintenanceRevision(source) {
  const revision = Number(source.configurationRevision);
  return Number.isInteger(revision) && revision > 0 && revision < 128 ? revision : null;
}

function repositoryReasonField() {
  const field = repositoryField("Motivo del cambio (de 3 a 500 caracteres)", "");
  field.input.required = true;
  field.input.minLength = 3;
  field.input.maxLength = 500;
  field.input.addEventListener("input", () => { repositoryValidatedReason(field.input); });
  return field;
}

function repositoryValidatedReason(input) {
  const reason = input.value.trim();
  const hasControl = /[\u0000-\u001f\u007f-\u009f]/.test(reason);
  input.setCustomValidity(reason.length < 3
    ? "Escribe un motivo de al menos 3 caracteres."
    : hasControl ? "El motivo no puede contener caracteres de control." : "");
  return reason;
}

function repositoryMaintenanceActionName(action) {
  return action === "Configure" ? "edición de configuración"
    : action === "Retire" ? "retiro" : "reactivación";
}

function repositoryMaintenancePreviewMatches(source, change, preview) {
  const proposedActive = change.action === "Retire" ? false
    : change.action === "Reactivate" ? true : source.active;
  if (!preview || preview.sourceId !== source.id || preview.action !== change.action
    || preview.revision !== change.expectedRevision + 1
    || !/^[0-9a-f]{32}$/i.test(preview.id || "")
    || preview.current?.id !== source.id || preview.proposed?.id !== source.id
    || preview.expectedRevision !== change.expectedRevision
    || preview.current?.active !== source.active || preview.proposed?.active !== proposedActive
    || preview.snapshotsPreserved !== true) return false;
  if (change.action !== "Configure") return true;
  const proposed = preview.proposed;
  return proposed.title === change.title && proposed.provider === change.provider && proposed.url === change.url
    && proposed.refKind === change.refKind && proposed.revision === change.revision
    && (proposed.subfolder ?? null) === (change.subfolder ?? null);
}
function repositoryPreviewSummary(label, source) {
  const section = element("section", null, "maintenance-task");
  const summary = element("dl", null, "maintenance-summary");
  const fields = [
    ["Nombre", source.title], ["Proveedor", repositoryProviderName(source.provider)],
    ["URL", source.url], ["Referencia", (source.refKind || "—") + " " + (source.revision || "—")],
    ["Alcance", source.subfolder || "raíz"], ["Estado", source.active ? "Activo" : "Retirado"]
  ];
  section.append(element("h4", label));
  for (const [name, value] of fields) {
    summary.append(element("dt", name));
    summary.append(element("dd", value || "—"));
  }
  section.append(summary);
  return section;
}

function repositoryMaintenancePreviewPanel(source, change, preview, controls) {
  const box = element("section", null, "panel");
  const actionName = repositoryMaintenanceActionName(change.action);
  box.append(element("h4", "Revisión: " + actionName),
    element("p", "Revisión de configuración de " + preview.expectedRevision + " a " + preview.revision + ".", "compact"),
    repositoryPreviewSummary("Configuración actual", preview.current),
    repositoryPreviewSummary("Cambio propuesto", preview.proposed),
    element("p", "Motivo: " + preview.reason, "compact"));
  if (preview.snapshotsPreserved)
    box.append(element("p", "El historial de snapshots y configuraciones se conserva.", "muted compact"));
  if (preview.requiresResync)
    box.append(element("p", "Solo el snapshot que el servidor marque utilizable permitirá preparar análisis o comparar citas; una nueva configuración requiere sincronizar de nuevo.", "muted compact"));
  const confirmLabel = change.action === "Configure" ? "Confirmar configuración"
    : change.action === "Retire" ? "Confirmar retiro" : "Confirmar reactivación";
  const confirm = element("button", confirmLabel, "secondary");
  confirm.type = "button";
  const discard = element("button", "Descartar vista previa", "secondary");
  discard.type = "button";
  const status = element("p", "", "compact");
  status.setAttribute("role", "status");
  discard.addEventListener("click", () => {
    if (repositoryCommit) return;
    controls.output.replaceChildren();
    controls.submit.disabled = false;
    controls.feedback.textContent = "Vista previa descartada. No se aplicó ningún cambio.";
  });
  confirm.addEventListener("click", () => void applyRepositoryMaintenanceChange(
    source, change, preview, controls.pageSignal, { confirm, discard, feedback: status, form: controls.form, submit: controls.submit }));
  box.append(documentMaintenanceActions(confirm, discard), status);
  return box;
}

function repositorySetFormDisabled(form, disabled) {
  for (const input of form.querySelectorAll("input, select, textarea")) input.disabled = disabled;
}

async function prepareRepositoryMaintenance(source, change, controls) {
  const { pageSignal, form, submit, cancel, feedback, output } = controls;
  if (repositoryOperation || pageSignal.aborted) return;
  const endpoint = "/api/repository-code/" + encodeURIComponent(source.id) + "/maintenance/preview";
  const controller = new AbortController();
  repositoryOperation = controller;
  pageSignal.addEventListener("abort", () => controller.abort(), { once: true });
  repositorySetFormDisabled(form, true);
  submit.disabled = true;
  cancel.hidden = false;
  feedback.className = "compact";
  feedback.setAttribute("role", "status");
  feedback.textContent = "Preparando la revisión del cambio…";
  output.replaceChildren();
  try {
    const preview = await repositoryRequest(endpoint, "POST", { change }, controller.signal);
    if (controller.signal.aborted || pageSignal.aborted) return;
    if (!repositoryMaintenancePreviewMatches(source, change, preview)) {
      feedback.className = "alert";
      feedback.setAttribute("role", "alert");
      feedback.textContent = "El servidor devolvió una revisión inconsistente. No la confirmes; actualiza el catálogo.";
      return;
    }
    output.replaceChildren(repositoryMaintenancePreviewPanel(source, change, preview, controls));
    submit.disabled = true;
    feedback.textContent = "Revisa los datos y confirma explícitamente para aplicar el cambio.";
  } catch (error) {
    if (pageSignal.aborted) return;
    feedback.className = controller.signal.aborted ? "compact" : "alert";
    feedback.setAttribute("role", controller.signal.aborted ? "status" : "alert");
    feedback.textContent = controller.signal.aborted
      ? "Solicitud de vista previa cancelada. No se aplicó el cambio."
      : repositoryActionableError(error.message);
  } finally {
    if (repositoryOperation === controller) repositoryOperation = null;
    cancel.hidden = true;
    if (!pageSignal.aborted) {
      repositorySetFormDisabled(form, false);
      if (!output.childNodes.length) submit.disabled = false;
    }
  }
}

async function applyRepositoryMaintenanceChange(source, change, preview, pageSignal, controls) {
  if (repositoryOperation || pageSignal.aborted || !preview?.id) return;
  const routeAtStart = location.hash;
  const transition = change.action === "Configure"
    ? {
        kind: "configure", id: source.id, action: change.action, active: source.active,
        operationId: change.operationId, expectedRevision: change.expectedRevision,
        revision: change.expectedRevision + 1,
        expected: {
          title: change.title, provider: change.provider, url: change.url,
          refKind: change.refKind, revision: change.revision, subfolder: change.subfolder
        },
        phase: "pending"
      }
    : {
        kind: "status", id: source.id, action: change.action, operationId: change.operationId,
        expectedRevision: change.expectedRevision, revision: change.expectedRevision + 1,
        active: change.action === "Reactivate", phase: "pending"
      };
  saveRepositoryTransition(transition);
  const controller = new AbortController();
  repositoryOperation = controller;
  repositoryCommit = controller;
  controls.confirm.disabled = true;
  controls.discard.disabled = true;
  controls.submit.disabled = true;
  repositorySetFormDisabled(controls.form, true);
  controls.confirm.textContent = "Aplicando cambio…";
  controls.feedback.setAttribute("role", "status");
  controls.feedback.textContent = "Aplicando el cambio confirmado…";
  try {
    await repositoryRequest("/api/repository-code/" + encodeURIComponent(source.id) + "/maintenance/apply",
      "POST", { change, previewId: preview.id }, controller.signal);
    saveRepositoryTransition({ ...transition, phase: "confirmed" });
    if (!pageSignal.aborted && location.hash === routeAtStart)
      location.hash = repositoryMaintenanceLink("", { repo: source.id }).getAttribute("href");
  } catch (error) {
    saveRepositoryTransition({ ...transition, phase: "uncertain" });
    controls.feedback.className = "alert";
    controls.feedback.setAttribute("role", "alert");
    controls.feedback.textContent = controller.signal.aborted
      ? "La confirmación se interrumpió. Se consultará el catálogo al volver; no la envíes otra vez."
      : "No se pudo verificar la confirmación. Se consultará el catálogo antes de iniciar otra operación.";
  } finally {
    if (repositoryOperation === controller) repositoryOperation = null;
    if (repositoryCommit === controller) repositoryCommit = null;
    void refreshRepositoryIfVisible();
  }
}

function repositoryConfigurationEditor(source, pageSignal, catalog) {
  const panel = documentMaintenancePanel("Editar configuración del repositorio",
    "El identificador, perfil y referencia de credencial permanecen sin cambios. La edición crea una revisión y conserva el historial.");
  const form = element("form", null, "judgment-form repository-form maint-fields");
  const title = repositoryField("Nombre visible", source.title);
  title.input.required = true; title.input.maxLength = 120;
  const provider = element("label", "Proveedor");
  const providerSelect = element("select");
  repositoryProviderOptions(providerSelect, catalog, {
    includeUnavailableServer: source.provider === repositoryBitbucketServerProvider
  });
  providerSelect.value = source.provider;
  const providerHint = repositoryProviderHintElement(providerSelect.value, catalog);
  provider.append(providerSelect, providerHint);
  providerSelect.addEventListener("change", () => {
    providerHint.textContent = repositoryProviderHint(providerSelect.value, catalog);
    providerHint.hidden = !providerHint.textContent;
  });
  const url = repositoryField("URL HTTPS", source.url, "url");
  url.input.required = true; url.input.maxLength = 2048;
  const refKind = repositorySelect("Tipo de referencia", source.refKind);
  const revision = repositoryField("Rama, etiqueta o SHA", source.revision);
  revision.input.required = true; revision.input.maxLength = 255;
  const subfolder = repositoryField("Subcarpeta (opcional)", source.subfolder || "");
  subfolder.input.maxLength = 512;
  const reason = repositoryReasonField();
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const output = element("div", null, "review-results");
  const submit = element("button", "Preparar revisión", "secondary"); submit.type = "submit";
  const cancel = element("button", "Cancelar solicitud", "secondary"); cancel.type = "button"; cancel.hidden = true;
  cancel.addEventListener("click", () => { if (repositoryOperation && !repositoryCommit) repositoryOperation.abort(); });
  const expectedRevision = repositoryMaintenanceRevision(source);
  submit.disabled = expectedRevision === null || !!repositoryOperation;
  if (expectedRevision === null) {
    submit.disabled = true;
    feedback.className = "alert";
    feedback.setAttribute("role", "alert");
    feedback.textContent = "No hay una revisión de configuración válida. Actualiza el catálogo antes de editar.";
  }
  const controls = { pageSignal, form, submit, cancel, feedback, output };
  for (const input of [title.input, providerSelect, url.input, refKind.input, revision.input, subfolder.input, reason.input]) {
    input.addEventListener("input", () => { output.replaceChildren(); submit.disabled = false; });
    input.addEventListener("change", () => { output.replaceChildren(); submit.disabled = false; });
  }
  form.append(element("p", "Identificador fijo: " + source.id, "muted compact"),
    title.group, provider, url.group, refKind.group, revision.group, subfolder.group, reason.group,
    documentMaintenanceActions(submit, cancel), feedback, output);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const trimmedReason = repositoryValidatedReason(reason.input);
    if (!form.reportValidity() || repositoryOperation || expectedRevision === null) return;
    const parsed = repositoryParseUrl(providerSelect.value, url.input.value, catalog, feedback);
    if (!parsed) return;
    reason.input.value = trimmedReason;
    const change = {
      action: "Configure", expectedRevision, operationId: crypto.randomUUID(), reason: trimmedReason,
      title: title.input.value.trim(), provider: providerSelect.value, url: parsed.href.replace(/\/$/, ""),
      refKind: refKind.input.value, revision: revision.input.value.trim(), subfolder: subfolder.input.value.trim() || null
    };
    void prepareRepositoryMaintenance(source, change, controls);
  });
  panel.append(form);
  return panel;
}

function repositoryStatusChangePanel(source, activate, pageSignal) {
  const action = activate ? "Reactivate" : "Retire";
  const targetActive = activate === true;
  const panel = documentMaintenancePanel(activate ? "Reactivar repositorio" : "Retirar repositorio",
    activate
      ? "La reactivación conserva el historial, pero los snapshots anteriores no quedan habilitados automáticamente. Habrá que preparar una nueva sincronización."
      : "El retiro bloquea nuevas operaciones y conserva el historial. No elimina los snapshots ni la configuración.");
  if (source.active === targetActive) {
    panel.append(element("p", activate ? "El repositorio ya está activo." : "El repositorio ya está retirado.", "badge warning"));
    return panel;
  }
  const expectedRevision = repositoryMaintenanceRevision(source);
  const form = element("form", null, "judgment-form repository-form maint-fields");
  const reason = repositoryReasonField();
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const output = element("div", null, "review-results");
  const submit = element("button", activate ? "Preparar reactivación" : "Preparar retiro", "secondary");
  submit.type = "submit";
  const cancel = element("button", "Cancelar solicitud", "secondary"); cancel.type = "button"; cancel.hidden = true;
  cancel.addEventListener("click", () => { if (repositoryOperation && !repositoryCommit) repositoryOperation.abort(); });
  submit.disabled = expectedRevision === null || !!repositoryOperation;
  if (expectedRevision === null) {
    submit.disabled = true;
    feedback.className = "alert";
    feedback.setAttribute("role", "alert");
    feedback.textContent = Number(source.configurationRevision) >= 128
      ? "El historial alcanzó su límite y la fuente permanece retirada. Sus originales e historial se conservan."
      : "No hay una revisión de configuración válida. Actualiza el catálogo antes de continuar.";
  }
  const controls = { pageSignal, form, submit, cancel, feedback, output };
  form.append(element("p", "Repositorio: " + source.title + " · revisión " + expectedRevision, "muted compact"),
    reason.group, documentMaintenanceActions(submit, cancel), feedback, output);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const trimmedReason = repositoryValidatedReason(reason.input);
    if (!form.reportValidity() || repositoryOperation || expectedRevision === null) return;
    reason.input.value = trimmedReason;
    const change = { action, expectedRevision, operationId: crypto.randomUUID(), reason: trimmedReason };
    void prepareRepositoryMaintenance(source, change, controls);
  });
  panel.append(form);
  return panel;
}

function repositoryParseUrl(provider, value, catalog, feedback) {
  if (provider === repositoryBitbucketServerProvider)
    return repositoryBitbucketServerUrl(value, catalog, feedback);

  let parsed;
  try { parsed = new URL(value.trim()); }
  catch { feedback.textContent = "Indica una URL HTTPS válida."; return null; }
  const hosts = { GitHub: "github.com", BitbucketCloud: "bitbucket.org", GitLab: "gitlab.com" };
  if (parsed.protocol !== "https:" || parsed.hostname.toLowerCase() !== hosts[provider]
    || parsed.port || parsed.username || parsed.password || parsed.search || parsed.hash) {
    feedback.textContent = "Usa una URL HTTPS del proveedor seleccionado, sin credenciales ni parámetros.";
    return null;
  }
  return parsed;
}
function renderRepositoryHistory(source, result, context) {
  const box = element("section", null, "panel");
  const revisions = Array.isArray(result.revisions) ? result.revisions : [];
  const historyActive = result.active === true && source.active === true;
  box.append(element("h4", "Historial de configuración"),
    element("p", "Revisión vigente " + (result.currentRevision ?? source.configurationRevision ?? "desconocida")
      + " · " + (historyActive ? "activa" : "retirada"), "muted compact"));
  if (revisions.length) {
    const actionNames = { Register: "Registro", Configure: "Configuración", Retire: "Retiro", Reactivate: "Reactivación" };
    const rows = revisions.map(row => [
      row.number ?? "-", row.action === "Register" && Date.parse(row.atUtc) === 0 ? "Fecha no registrada" : date(row.atUtc),
      actionNames[row.action] || row.action || "Desconocida",
      row.active ? "Activa" : "Retirada",
      [row.title || "—", repositoryProviderName(row.provider), row.url || "—",
        (row.refKind || "—") + " " + (row.revision || "—"), row.subfolder || "raíz"].join(" · "),
      row.reason || "—"
    ]);
    box.append(codeTable(["Rev.", "Fecha", "Cambio", "Estado", "Configuración", "Motivo"], rows,
      "No hay revisiones de configuración."));
  } else box.append(element("p", "No hay revisiones de configuración registradas.", "muted"));
  const profileRevisions = Array.isArray(result.profileRevisions) ? result.profileRevisions : [];
  box.append(element("h4", "Historial de perfil"));
  if (profileRevisions.length) box.append(codeTable(["Rev. perfil", "Fecha", "Cambio", "Nombre", "Huella", "Datos sin declarar", "Motivo"],
    profileRevisions.map(row => [
      row.number ?? "-",
      row.action === "Initial" && Date.parse(row.atUtc) === 0 ? "Perfil inicial" : date(row.atUtc),
      row.action === "Initial" ? "Inicial" : row.action === "ConfigureProfile" ? "Configuración" : row.action || "Desconocido",
      row.profile?.name ?? "-",
      row.profileId ?? "-",
      Array.isArray(row.unknowns) ? (row.unknowns.length ? row.unknowns.join(", ") : "Ninguno informado") : "No confirmado",
      row.reason || "-"
    ]), "No hay revisiones de perfil."));
  else box.append(element("p", "No hay revisiones de perfil registradas.", "muted compact"));
  box.append(element("h4", "Snapshots registrados"));
  const snapshots = Array.isArray(result.snapshots) ? result.snapshots : [];
  if (!snapshots.length) {
    box.append(element("p", "No hay snapshots confirmados.", "muted"));
    return box;
  }
  const usableSnapshots = snapshots.filter(snapshot => historyActive && snapshot.usable === true);
  const currentSourceRevision = repositorySourceRevision(source);
  const currentProfileRevision = repositoryProfileRevision(source);
  const comparableSnapshots = usableSnapshots;
  const rows = snapshots.map(snapshot => {
    const usable = historyActive && snapshot.usable === true;
    const profileMatches = snapshot.profileMatchesConfigured === true
      && Number(snapshot.profileRevision) === currentProfileRevision;
    const status = !usable ? "No vigente"
      : !source.profileConfigured ? "Utilizable · perfil desconocido"
        : !profileMatches ? "Utilizable · perfil publicado histórico"
          : "Utilizable · perfil publicado actual";
    const actions = usable
      ? (() => {
          const link = element("a", "Abrir inventario", "button secondary");
          link.href = codeRoute({ source: "repo:" + source.id + ":" + snapshot.id,
            sourceRevision: currentSourceRevision, profileRevision: currentProfileRevision });
          if (!context.maintenance) return link;
          const analysis = element("a", source.profileConfigured === true
            ? "Actualizar inventario local" : "Configurar perfil", "button secondary");
          analysis.href = source.profileConfigured === true
            ? "#mantenimientos?" + new URLSearchParams({
                tipo: "repositorios", repo: source.id, revisionRepo: snapshot.id
              })
            : "#mantenimientos?" + new URLSearchParams({ tipo: "repositorios", repo: source.id, vista: "perfil" });
          return documentMaintenanceActions(link, analysis);
        })()
      : element("span", "Histórico — no utilizable", "badge warning");
    const snapshotLabel = element("div", snapshot.id);
    if (usable && snapshot.id === result.currentSnapshotId)
      snapshotLabel.append(element("p", "Publicación actual", "badge good"));
    return [snapshotLabel, snapshot.commit, snapshot.sourceRevision ?? snapshot.configurationRevision ?? "-",
      snapshot.profileRevision ?? "-", snapshot.profileId ?? "-", snapshot.manifestSha256,
      status, actions];
  });
  box.append(codeTable(["Snapshot", "Commit fijado", "Rev. origen", "Rev. perfil", "Huella del perfil", "Huella del manifiesto", "Estado", "Acciones"], rows,
    "No hay snapshots confirmados."));
  if (!historyActive) {
    box.append(element("p", "La fuente está retirada. El historial se conserva, pero no habilita análisis ni comparación.", "muted"));
    return box;
  }
  if (comparableSnapshots.length < 2) {
    box.append(element("p", "Se requieren dos snapshots publicados y utilizables para cotejar citas. Cada extremo conserva su propio perfil original; si falta un inventario de ese perfil exacto, el resultado debe quedar desconocido. Los snapshots históricos siguen disponibles para consulta.", "muted"));
    return box;
  }

  const comparePanel = element("section", null, "panel review-card");
  comparePanel.append(element("h4", "Comparar citas entre snapshots"),
    element("p", "Cada extremo conserva el perfil original de su snapshot publicado. La comparación identifica cambios textuales y de ubicación; no determina equivalencia semántica. Si falta el inventario exacto del perfil de un extremo, queda desconocido.", "muted"));
  const before = repositorySnapshotSelect("Snapshot anterior", comparableSnapshots);
  const after = repositorySnapshotSelect("Snapshot posterior", comparableSnapshots);
  const compareButton = element("button", "Comparar citas", "secondary");
  compareButton.type = "button";
  const cancelComparisonButton = element("button", "Cancelar comparación", "secondary");
  cancelComparisonButton.type = "button";
  cancelComparisonButton.hidden = true;
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const output = element("div", null, "review-results");
  let comparisonController;
  cancelComparisonButton.addEventListener("click", () => comparisonController?.abort());
  const clearComparison = () => output.replaceChildren();
  for (const select of [before.input, after.input]) select.addEventListener("change", clearComparison);
  compareButton.addEventListener("click", async () => {
    clearComparison();
    feedback.textContent = "";
    if (!before.input.value || !after.input.value) {
      feedback.textContent = "Selecciona el snapshot anterior y el posterior.";
      return;
    }
    if (before.input.value === after.input.value) {
      feedback.textContent = "Elige dos snapshots distintos.";
      return;
    }
    if (repositoryOperation) return;
    const controller = new AbortController();
    comparisonController = controller;
    repositoryOperation = controller;
    context.pageSignal.addEventListener("abort", () => controller.abort(), { once: true });
    compareButton.disabled = true;
    cancelComparisonButton.hidden = false;
    before.input.disabled = true;
    after.input.disabled = true;
    feedback.textContent = "Comparando citas…";
    try {
      if (currentSourceRevision === null || currentProfileRevision === null) {
        feedback.textContent = "No se recibieron las revisiones actuales de origen y perfil. Actualiza el catálogo antes de cotejar.";
        return;
      }
      const query = new URLSearchParams({ before: before.input.value, after: after.input.value,
        sourceRevision: String(currentSourceRevision), profileRevision: String(currentProfileRevision) });
      const diff = await repositoryRequest(context.endpoint + "/citation-diff?" + query, "GET", null, controller.signal);
      if (controller.signal.aborted || context.pageSignal.aborted) return;
      output.replaceChildren(renderCitationDiff(source, diff, usableSnapshots));
      feedback.textContent = diff.complete === false
        ? "Comparación parcial. Los estados desconocidos y el límite se muestran explícitamente."
        : "Comparación lista.";
    } catch (error) {
      clearComparison();
      feedback.textContent = controller.signal.aborted
        ? "Comparación cancelada. Vuelve a consultar el historial antes de intentar otra vez."
        : repositoryActionableError(error.message);
    } finally {
      if (repositoryOperation === controller) repositoryOperation = null;
      if (comparisonController === controller) comparisonController = null;
      compareButton.disabled = false;
      cancelComparisonButton.hidden = true;
      before.input.disabled = false;
      after.input.disabled = false;
    }
  });
  const actions = element("div", null, "code-actions");
  actions.append(compareButton, cancelComparisonButton);
  comparePanel.append(before.group, after.group, actions, feedback, output);
  box.append(comparePanel);
  return box;
}
function repositorySnapshotSelect(label, snapshots) {
  const group = element("label", label);
  const select = element("select");
  select.append(option("", "Selecciona un snapshot"));
  for (const snapshot of snapshots) {
    const profile = "perfil rev. " + (snapshot.profileRevision ?? "desconocida")
      + " · " + (snapshot.profileId ?? "huella desconocida");
    const item = option(snapshot.id, snapshot.id + " · " + (snapshot.commit ?? "commit desconocido") + " · " + profile);
    select.append(item);
  }
  group.append(select);
  return { group, input: select };
}

function renderCitationDiff(source, result, snapshots = []) {
  const panel = element("section", null, "panel");
  const snapshotById = new Map(snapshots.map(snapshot => [snapshot.id, snapshot]));
  const beforeSnapshot = snapshotById.get(result.beforeSnapshotId);
  const afterSnapshot = snapshotById.get(result.afterSnapshotId);
  const profileLabel = snapshot => snapshot
    ? "perfil rev. " + (snapshot.profileRevision ?? "desconocida") + " · " + (snapshot.profileId ?? "huella desconocida")
    : "perfil del extremo no confirmado";
  panel.append(element("h4", "Resultado de la comparación"),
    element("p", `Anterior: ${result.beforeSnapshotId ?? "desconocido"} · ${result.beforeCommit ?? "commit desconocido"} · ${profileLabel(beforeSnapshot)}`,
      "compact"),
    element("p", `Posterior: ${result.afterSnapshotId ?? "desconocido"} · ${result.afterCommit ?? "commit desconocido"} · ${profileLabel(afterSnapshot)}`,
      "compact"));
  if (result.complete === false || result.truncated) {
    panel.append(element("p", result.truncated
      ? `Resultado limitado: ${result.items?.length ?? 0} de ${result.total ?? "un total desconocido"} elementos${result.limit ? ` (límite ${result.limit})` : ""}.`
      : "La comparación no está completa; no se debe interpretar la ausencia de una fila como ausencia de un cambio.", "badge warning"));
  }
  const items = Array.isArray(result.items) ? result.items : [];
  if (!items.length) {
    panel.append(element("p", result.complete === false
      ? "No hay elementos verificables en el resultado parcial."
      : "No se encontraron diferencias de citas en este resultado.", "muted"));
    return panel;
  }
  const statusText = {
    Unchanged: "Sin cambios", Changed: "Cambiada", Retired: "Retirada",
    Added: "Nueva", Unknown: "Desconocida"
  };
  const rows = items.map(item => {
    const status = statusText[item.status] ?? "Desconocida";
    const beforeText = citationText(item.before);
    const afterText = citationText(item.after);
    const beforeSnapshot = snapshotById.get(item.before?.repositorySnapshotId);
    const afterSnapshot = snapshotById.get(item.after?.repositorySnapshotId);
    const beforeLink = citationOriginalLink(source, item.before, "Abrir original anterior");
    const afterLink = citationOriginalLink(source, item.after, "Abrir original posterior");
    return [status, item.path, item.kind, item.target, item.note ?? "", profileLabel(beforeSnapshot), profileLabel(afterSnapshot), beforeText, afterText, beforeLink, afterLink];
  });
  panel.append(codeTable(["Estado", "Unidad", "Tipo", "Destino", "Nota", "Perfil anterior", "Perfil posterior", "Cita anterior", "Cita posterior", "Abrir anterior", "Abrir posterior"], rows,
    "No hay citas para mostrar."));
  return panel;
}

function citationText(citation) {
  if (!citation) return "—";
  if (typeof citation.text !== "string" || !citation.text) return "Texto no disponible; abre el original para verificarlo.";
  return element("blockquote", citation.text, "excerpt");
}

function citationOriginalLink(source, citation, label) {
  if (!citation?.evidenceId || !citation?.snapshotId || !citation?.repositorySnapshotId) return "—";
  const repositorySource = "repo:" + source.id + ":" + citation.repositorySnapshotId;
  const link = element("a", label, "button secondary");
  link.href = codeRoute({ source: repositorySource, revision: citation.snapshotId,
    sourceRevision: repositorySourceRevision(source), profileRevision: repositoryProfileRevision(source),
    unit: citation.unitPath, evidence: citation.evidenceId });
  link.title = "Abrir la revisión original y verificar la evidencia.";
  return link;
}

function repositoryActionableError(message) {
  const safe = typeof message === "string" ? message : "";
  if (safe.includes("La credencial de lectura configurada no está disponible"))
    return "Falta la credencial de lectura en el servidor. Quien administra el servicio debe configurarla antes de volver a intentar.";
  if (safe.includes("La sincronización de repositorios no está habilitada"))
    return "La sincronización está deshabilitada. Quien administra el servicio debe habilitarla explícitamente al iniciar la instancia.";
  if (safe.includes("El proveedor no entregó una revisión completa y verificable"))
    return "El proveedor no pudo entregar una revisión verificable. Revisa que la URL y la rama, etiqueta o commit existan y que la cuenta configurada tenga acceso de lectura.";
  if (/^La API de repositorio devolvió HTTP (401|403|404)\.$/.test(safe))
    return "El proveedor rechazó el acceso o no encontró la revisión. Revisa la URL, la referencia y el permiso de lectura en el servidor.";
  if (safe.includes("Se agotó el tiempo de sincronización"))
    return "La consulta al proveedor agotó el tiempo permitido. Revisa la conectividad del servicio y vuelve a intentarlo.";
  return safe || "No se pudo completar la operación. Revisa el catálogo y el acceso de lectura configurado en el servidor.";
}

async function previewRepository(source, endpoint, payload, controls) {
  const { previewButton, cancelButton, feedback, output, historyButton } = controls;
  const controller = new AbortController();
  repositoryOperation = controller;
  repositoryPreview = null;
  previewButton.disabled = true;
  historyButton.disabled = true;
  cancelButton.hidden = false;
  feedback.textContent = "Resolviendo la referencia y comparando el snapshot…";
  output.replaceChildren();
  try {
    const result = await repositoryRequest(endpoint + "/preview", "POST", payload, controller.signal);
    if (controller.signal.aborted) return;
    repositoryPreview = { sourceId: source.id, previewSha256: result.previewSha256 };
    output.replaceChildren(repositoryPreviewDetail(source, endpoint, result, controls));
    feedback.textContent = "Vista previa lista. Revisa el commit y los cambios antes de confirmar.";
  } catch (error) {
    if (!controller.signal.aborted) feedback.textContent = repositoryActionableError(error.message);
    else feedback.textContent = "Solicitud cancelada. Vuelve a consultar el historial para confirmar el estado.";
  } finally {
    if (repositoryOperation === controller) repositoryOperation = null;
    previewButton.disabled = false;
    historyButton.disabled = false;
    cancelButton.hidden = true;
  }
}

function repositoryPreviewDetail(source, endpoint, result, controls) {
  const box = element("section", null, "panel");
  const snapshot = result.snapshot ?? {};
  const fileCount = Array.isArray(snapshot.files) ? snapshot.files.length
    : Number.isSafeInteger(snapshot.files) ? snapshot.files : "—";
  box.append(element("h4", "Revisión fijada"),
    element("p", "Commit " + (snapshot.commit ?? "—"), "compact"),
    element("p", "Snapshot " + (snapshot.id ?? "—") + " · Base " + (result.baseSnapshotId ?? "ninguno"), "compact"),
    element("p", "SHA-256 del manifiesto " + (snapshot.manifestSha256 ?? "—"), "compact"),
    element("p", String(fileCount) + " archivos permitidos en el alcance", "compact"),
    codeTable(["Ruta", "Cambio"], (result.changes ?? []).map(change => [change.path, change.kind]),
      "Sin cambios de contenido. El commit sigue fijado a " + (snapshot.commit ?? "la revisión seleccionada") + "."));
  const validChanges = Array.isArray(result.changes) && result.changes.every(change =>
    change && typeof change.path === "string" && ["Added", "Changed", "Removed"].includes(change.kind));
  if (!validChanges || !Array.isArray(snapshot.files) || !/^[0-9a-f]{40}$/i.test(snapshot.commit ?? "")
    || !/^[0-9a-f]{64}$/i.test(snapshot.manifestSha256 ?? "")
    || !/^[0-9a-f]{64}$/i.test(result.previewSha256 ?? "") || !snapshot.id) {
    box.append(element("p", "La vista previa devolvió datos incompletos. No se puede confirmar.", "badge warning"));
    return box;
  }
  const status = element("p", "", "compact");
  const confirm = element("button", "Confirmar snapshot", "secondary");
  confirm.type = "button";
  confirm.addEventListener("click", async () => {
    if (repositoryOperation || repositoryPreview?.sourceId !== source.id) return;
    const controller = new AbortController();
    repositoryOperation = controller;
    confirm.disabled = true;
    controls.cancelButton.hidden = false;
    status.textContent = "Verificando la vista previa y guardando el snapshot…";
    let confirmed = false;
    try {
      await repositoryRequest(endpoint + "/confirm", "POST", { previewSha256: result.previewSha256 }, controller.signal);
      if (controller.signal.aborted) return;
      confirmed = true;
      repositoryPreview = null;
      status.textContent = "Snapshot confirmado. Actualizando historial…";
      try {
        const history = await repositoryRequest(endpoint + "/history", "GET", null, controller.signal);
        if (!controller.signal.aborted) {
          controls.history.replaceChildren(renderRepositoryHistory(source, history, {
            endpoint: controls.endpoint, pageSignal: controls.pageSignal, cancelButton: controls.cancelButton,
            maintenance: controls.maintenance
          }));
          status.textContent = "Snapshot confirmado y registrado.";
        }
      } catch {
        if (!controller.signal.aborted) status.textContent = "Snapshot confirmado. Usa Ver historial para actualizar la lista.";
      }
    } catch (error) {
      if (!controller.signal.aborted) status.textContent = confirmed
        ? "Snapshot confirmado. Usa Ver historial para actualizar la lista." : repositoryActionableError(error.message);
      else status.textContent = "Solicitud interrumpida. Consulta el historial antes de volver a confirmar.";
    } finally {
      if (repositoryOperation === controller) repositoryOperation = null;
      controls.cancelButton.hidden = true;
      confirm.disabled = confirmed;
    }
  });
  box.append(confirm, status);
  return box;
}
