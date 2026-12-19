"use strict";

let managedSourcePage;
let managedInventoryList;

function clearManagedSources() {
  managedSourcePage?.abort();
  managedSourcePage = null;
  managedInventoryList?.abort();
  managedInventoryList = null;
}

async function loadManagedSourceInventory() {
  managedInventoryList?.abort();
  const controller = new AbortController();
  managedInventoryList = controller;
  const { signal } = controller;
  const link = byId("fuentes")?.querySelector('a[href="#codigo"]');
  const panel = link?.closest("section");
  if (!panel) return;
  let list = panel.querySelector("[data-managed-inventory-list]");
  if (!list) {
    list = element("div");
    list.dataset.managedInventoryList = "";
    panel.append(list);
  }
  list.replaceChildren();
  try {
    const [catalog, uploads] = await Promise.all([
      api("/api/managed-code", { signal }),
      api("/api/code-uploads", { signal }).catch(error => ({ error }))
    ]);
    if (signal.aborted) return;
    link.hidden = catalog.configured;
    const rows = catalog.configured ? catalog.sources.map(source => [
      source.title, `Configuración ${source.revision}`, source.active ? "Activa" : "Retirada",
      source.active ? codeLink("Consultar inventario", { source: source.id }) : null
    ]) : [];
    if (uploads?.sources) for (const source of uploads.sources) {
      const active = source.active !== false;
      for (const revision of source.revisions ?? []) rows.push([
        source.title, `Contenido ${revision.id}`, active ? "Carga activa" : "Retirada",
        active ? codeLink("Consultar inventario", { source: `upload:${source.id}:${revision.id}` }) : null
      ]);
    }
    if (uploads?.error) list.append(element("p", uploads.error.message, "compact"));
    list.append(codeTable(["Fuente", "Versión", "Estado", "Inventario"], rows,
      "Todavía no hay fuentes de código registradas."));
  } catch (error) {
    if (!signal.aborted) list.textContent = error.message;
  }
}

function managedSourceLink(id, configuration, title, view) {
  const link = element("a", title);
  const query = new URLSearchParams({ tipo: "codigo" });
  if (id) query.set("codigo", id);
  if (configuration) query.set("config", configuration);
  if (view) query.set("vista", view);
  link.href = "#mantenimientos?" + query;
  return link;
}

function managedSourceEditor(row, reload) {
  const form = element("form", null, "judgment-form maintenance-form maint-fields");
  const profile = row?.profile ?? {};
  const id = codeField("Identificador de fuente", row?.id);
  const folder = codeField("Subcarpeta autorizada", row?.folder);
  for (const field of [id, folder]) {
    field.input.required = true;
    field.input.pattern = "[a-z0-9][a-z0-9_\\-]{0,63}";
    field.input.readOnly = !!row;
  }
  const title = codeField("Nombre visible", row?.title);
  const name = codeField("Nombre del perfil", profile.name);
  for (const field of [title, name]) {
    field.input.required = true;
    field.input.maxLength = 120;
  }
  const language = codeField("Versión ABL declarada", profile.languageVersion);
  const encoding = codeField("Codificación declarada", profile.encodingName);
  const schema = codeField("Versión de esquema declarada", profile.schemaVersion);
  const proPath = codeField("PROPATH relativo, una ruta por línea", profile.proPath?.join("\n"), true);
  const defines = codeField("Defines como objeto JSON", profile.defines ? JSON.stringify(profile.defines) : "", true);
  const review = element("button", row ? "Revisar configuración" : "Preparar alta", "secondary");
  review.type = "submit";
  const preview = element("div", null, "maintenance-result maint-status");
  preview.setAttribute("aria-live", "polite");
  const inputs = [id, folder, title, name, language, encoding, schema, proPath, defines];
  const actions = element("div", null, "code-actions maintenance-actions");
  actions.append(review);
  if (row) actions.append(codeButton(row.active ? "Preparar retirada de la fuente" : "Preparar reactivación", () => prepare(!row.active)));
  form.append(...inputs.map(field => field.group), actions, preview);
  form.addEventListener("input", () => preview.replaceChildren());
  form.addEventListener("submit", event => { event.preventDefault(); prepare(row?.active ?? true); });

  function prepare(active) {
    if (!form.reportValidity()) return;
    const value = field => field.input.value.trim() || null;
    let variables;
    try { variables = value(defines) ? JSON.parse(value(defines)) : null; }
    catch { preview.textContent = "Defines requiere un objeto JSON válido."; return; }
    if (variables !== null && (typeof variables !== "object" || Array.isArray(variables) || Object.values(variables).some(item => typeof item !== "string"))) {
      preview.textContent = "Cada define requiere un valor de texto.";
      return;
    }
    const payload = {
      id: value(id), folder: value(folder), title: value(title), active, expectedRevision: row?.revision ?? 0,
      operationId: crypto.randomUUID(), profile: { name: value(name), languageVersion: value(language), encodingName: value(encoding),
        schemaVersion: value(schema), proPath: value(proPath)?.split(/\r?\n/).map(path => path.trim()).filter(Boolean) ?? null, defines: variables,
        ...(profile.includePathComparison == null ? {} : { includePathComparison: profile.includePathComparison }) }
    };
    const transition = row && row.active !== active;
    const label = !row ? "Confirmar alta" : !transition ? "Guardar configuración" : active ? "Reactivar fuente" : "Retirar fuente";
    const note = !row ? "El alta habilita la vista previa del inventario de esta fuente."
      : transition ? (active ? "La reactivación vuelve a habilitar la consulta de la fuente y su inventario."
        : "La retirada bloquea análisis y evidencia de esta fuente. El historial y los originales se conservan.")
        : "El próximo análisis requiere que el inventario corresponda al perfil configurado.";
    const status = element("p", "", "compact");
    const save = codeButton(label, async () => {
      save.disabled = true;
      const before = location.hash;
      try {
        await api("/api/managed-code/change", {
          method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(payload)
        });
        if (location.hash === before) {
          if (row) reload("Configuración guardada.");
          else location.hash = managedSourceLink(payload.id, null, "").getAttribute("href");
        }
      } catch (error) { status.textContent = error.message; save.disabled = false; }
    });
    const summary = [payload.profile.languageVersion, payload.profile.encodingName, payload.profile.schemaVersion].filter(Boolean).join(" · ");
    save.className = "";
    preview.replaceChildren(element("h4", "Revisa el cambio"),
      element("p", `${row ? `Configuración ${row.revision} → ${row.revision + 1}` : "Fuente nueva"} · ${active ? "Activa" : "Retirada"}`),
      element("p", `${payload.title} · ${payload.folder} · Perfil ${payload.profile.name}${summary ? " · " + summary : ""}.`),
      element("p", note, "compact"),
      documentMaintenanceActions(save, codeButton("Descartar vista previa", () => preview.replaceChildren())), status);
  }
  return form;
}

async function loadManagedSources(params = navigationRoute().params, notice) {
  clearManagedSources();
  const controller = new AbortController();
  managedSourcePage = controller;
  const { signal } = controller;
  const area = byId("managed-code-sources");
  area.replaceChildren(element("h2", "Mantenimiento de código"), element("p", "Leyendo el catálogo…"));
  try {
    const catalog = await api("/api/managed-code", { signal });
    if (signal.aborted) return;
    area.replaceChildren(element("h2", "Mantenimiento de código"));
    if (notice) {
      const status = element("p", notice, "compact");
      status.setAttribute("role", "status");
      area.append(status);
    }
    if (!params.has("codigo") && params.get("vista") !== "alta") {
      const uploadHost = element("div");
      area.append(uploadHost);
      await renderCodeUploadManagement(uploadHost, params, signal, message => void loadManagedSources(params, message));
      if (signal.aborted) return;
    }
    if (params.get("carga") || params.get("vista") === "cargar") return;
    if (!catalog.configured) {
      const legacy = await api("/api/code", { signal });
      if (signal.aborted) return;
      if (legacy.availability === "Ready") {
        area.append(element("p", "Carpeta autorizada · " + legacy.folder));
        await renderMaintenanceInventory(area, legacy, null, signal, message => void loadManagedSources(params, message));
      } else {
        area.append(badge("Falta configurar la carpeta raíz autorizada", "warning"),
          element("p", "Un administrador debe configurar la carpeta autorizada de esta instancia para habilitar el registro de fuentes."));
      }
      return;
    }
    const selected = params.get("codigo");
    const row = catalog.sources.find(source => source.id === selected);
    const reload = message => void loadManagedSources(params, message);
    if (!row) {
      if (params.get("vista") === "seguimiento") {
        await renderCodeFollowUps(area, params, signal);
        return;
      }
      if (params.get("vista") === "alta") {
        const form = documentMaintenancePanel("Registrar fuente", "Usa una subcarpeta directa de la carpeta autorizada.");
        form.append(managedSourceEditor(null, reload));
        area.append(managedSourceLink(null, null, "Volver a fuentes de código"), form);
        return;
      }
      const list = documentMaintenancePanel("Fuentes de código", `Ámbito autorizado: ${catalog.scope}.`);
      const add = managedSourceLink(null, null, "Registrar carpeta", "alta");
      add.className = "button";
      const followUps = managedSourceLink(null, null, "Cola de revisión", "seguimiento");
      followUps.className = "button secondary";
      list.append(codeTable(["Fuente", "Carpeta", "Configuración", "Estado"], catalog.sources.map(source => [
        managedSourceLink(source.id, null, source.title), source.folder, source.revision, source.active ? "Activa" : "Retirada"
      ]), "Todavía no hay fuentes registradas."), documentMaintenanceActions(add, followUps));
      if (selected) list.append(element("p", "La fuente solicitada no figura en el catálogo.", "alert"));
      area.append(list);
      return;
    }
    const active = params.has("config") ? "historial" : params.get("vista") ?? "configuracion";
    const nav = element("nav", null, "maintenance-subnav");
    nav.setAttribute("aria-label", "Tareas de la fuente de código");
    for (const [view, label] of [["configuracion", "Configuración"], ["inventario", "Inventario y análisis"], ["historial", "Historial"]]) {
      const link = managedSourceLink(row.id, null, label, view);
      if (view === active) link.setAttribute("aria-current", "page");
      nav.append(link);
    }
    const detail = documentMaintenancePanel(row.title, `${row.folder} · Configuración ${row.revision}`);
    detail.append(badge(row.active ? "Activa" : "Retirada", row.active ? "good" : "warning"));
    area.append(managedSourceLink(null, null, "Volver a fuentes de código"), detail, nav);
    if (active === "inventario") {
      if (!row.active) area.append(element("p", "Reactiva la fuente desde Configuración para actualizar su inventario."));
      else {
        const inventory = await api(codeApi(row.id), { signal });
        if (!signal.aborted) await renderMaintenanceInventory(area, inventory, row.id, signal, reload);
      }
      return;
    }
    if (active !== "historial") {
      const editor = documentMaintenancePanel("Configuración de la fuente", "Revisa los cambios antes de guardarlos.");
      editor.append(managedSourceEditor(row, reload));
      area.append(editor);
      return;
    }
    const history = await api(codeApi(row.id) + "/history", { signal });
    if (signal.aborted) return;
    const pinned = history.revisions.find(item => String(item.number) === params.get("config"));
    const revisions = documentMaintenancePanel("Historial de configuración");
    revisions.append(
      codeTable(["Configuración", "Fecha", "Nombre", "Perfil", "Estado"], history.revisions.map(item => [
        managedSourceLink(row.id, item.number, `Configuración ${item.number}`), date(item.atUtc), item.title, item.profile.name,
        item.active ? "Activa" : "Retirada"
      ]), "Sin configuraciones."));
    if (pinned) revisions.append(element("h4", `Configuración histórica ${pinned.number}`),
      element("p", `${pinned.title} · ${pinned.active ? "Activa" : "Retirada"}`),
      element("p", [pinned.profile.name, pinned.profile.languageVersion, pinned.profile.encodingName, pinned.profile.schemaVersion].filter(Boolean).join(" · ")));
    area.append(revisions);
  } catch (error) { if (!signal.aborted) area.append(element("p", error.message, "compact")); }
}

function codeReviewQueueRoute(view, source, targetType, cursor) {
  const query = new URLSearchParams({ tipo: "codigo", vista: "seguimiento", view });
  if (source) query.set("source", source);
  if (targetType) query.set("targetType", targetType);
  if (cursor) query.set("cursor", cursor);
  return "#mantenimientos?" + query;
}

async function renderCodeFollowUps(area, params, signal) {
  const filters = new URLSearchParams();
  for (const key of ["view", "source", "targetType", "cursor"]) if (params.has(key)) filters.set(key, params.get(key));
  const result = await api("/api/managed-code/review/queue?" + filters, { signal });
  if (signal.aborted) return;
  const panel = documentMaintenancePanel("Cola de revisión");
  const viewLabel = element("label", "Estado de revisión", "code-field");
  const view = element("select");
  view.append(option("unreviewed", "Sin revisar"), option("follow-up", "Seguimiento"), option("reviewed", "Revisadas"));
  view.value = params.get("view") ?? "unreviewed";
  viewLabel.append(view);
  const sourceLabel = element("label", "Fuente", "code-field");
  const source = element("select");
  source.append(option("", "Todas las fuentes"));
  for (const entry of result.sources) source.append(option(entry.id, entry.title));
  if (params.get("source") && !result.sources.some(entry => entry.id === params.get("source")))
    source.append(option(params.get("source"), "Fuente fuera del catálogo activo"));
  source.value = params.get("source") ?? "";
  sourceLabel.append(source);
  const targetLabel = element("label", "Tipo de elemento", "code-field");
  const target = element("select");
  target.append(option("", "Todos"), option("candidate", "Hipótesis"), option("openQuestion", "Preguntas"));
  target.value = params.get("targetType") ?? "";
  targetLabel.append(target);
  const route = cursor => codeReviewQueueRoute(view.value, source.value, target.value, cursor);
  for (const filter of [view, source, target])
    filter.addEventListener("change", () => { location.hash = route(); });
  panel.append(documentMaintenanceActions(viewLabel, sourceLabel, targetLabel));
  const queueReturn = { queueView: view.value, queueSource: source.value, queueType: target.value, queueCursor: params.get("cursor") };
  if (source.value && result.sources.some(entry => entry.id === source.value))
    panel.append(codeLink("Historial de esta fuente", { source: source.value, sourceHistory: "1", ...queueReturn }));

  const unavailable = { "inventory-missing": "Sin inventario", "profile-changed": "Inventario por actualizar",
    "read-only": "Inventario de solo lectura", unavailable: "Estado no disponible" };
  const deferred = result.sources.filter(entry => unavailable[entry.state]);
  if (deferred.length) {
    const list = element("ul", null, "compact muted");
    for (const entry of deferred) list.append(element("li", entry.title + " · " + unavailable[entry.state]));
    panel.append(list);
  }
  if (result.reset) panel.append(element("p", result.resetReason === "catalog"
    ? "Cambió el catálogo de fuentes. Se volvió al primer tramo."
    : "Cambió el inventario. Se retomó desde el inicio de la revisión vigente.", "badge warning"));
  panel.append(element("p", "La cola consulta el estado vigente por tramos. Los análisis y las decisiones pueden cambiar entre consultas.", "muted compact"));
  if (result.partial) panel.append(element("p", "La consulta alcanzó un límite o encontró análisis o fuentes incompletos.", "badge warning"));
  panel.append(element("h3", result.items.length === 1 ? "1 elemento en este tramo" : `${result.items.length} elementos en este tramo`),
    element("p", `Análisis consultados: ${result.examinedResults} · Fuentes consultadas: ${result.examinedSources}`, "muted compact"));
  const items = element("div", null, "code-discovery-results");
  for (const row of result.items) {
    const item = row.item;
    const entry = element("article", null, "code-discovery-candidate");
    entry.append(element("h4", item.targetLabel),
      element("p", [row.sourceTitle, item.targetType === "candidate" ? "Hipótesis" : "Pregunta",
        item.rootPath, item.declaredAuthor].filter(Boolean).join(" · "), "muted compact"),
      badge(explorationDecisions[item.targetType][item.outcome] ?? "Sin revisar", view.value === "follow-up" ? "warning" : undefined));
    if (item.reason) entry.append(element("p", item.reason, "compact"));
    entry.append(codeLink("Abrir elemento", { source: row.sourceId, revision: row.snapshotId,
      explorationResult: item.resultId, reviewTargetType: item.targetType, reviewTargetId: item.targetId,
      ...queueReturn }));
    if (!source.value) entry.append(" · ", codeLink("Historial de esta fuente", {
      source: row.sourceId, revision: row.snapshotId, sourceHistory: "1", ...queueReturn }));
    items.append(entry);
  }
  if (!result.items.length) items.append(element("p", "No hay elementos en este tramo.", "muted compact"));
  panel.append(items);
  const pageLinks = element("div", null, "code-actions");
  const page = (label, cursor) => {
    const link = element("a", label, "button secondary");
    link.href = route(cursor);
    return link;
  };
  if (params.has("cursor")) pageLinks.append(page("Primera página"));
  if (result.nextCursor) pageLinks.append(page("Página siguiente", result.nextCursor));
  if (pageLinks.childElementCount) panel.append(pageLinks);
  area.append(managedSourceLink(null, null, "Volver a fuentes de código"), panel);
}

async function renderCodeUploadManagement(host, params, signal, reload) {
  const panel = documentMaintenancePanel("Cargas de código", "Cada carga confirmada guarda una revisión completa con sus propios originales.");
  host.append(panel);
  const selected = params.get("carga");
  const adding = params.get("vista") === "cargar";
  if (selected) {
    const back = managedSourceLink(null, null, "Volver a mantenimiento de código");
    panel.append(back);
    const history = await api(`/api/code-uploads/${encodeURIComponent(selected)}/history`, { signal });
    if (signal.aborted) return;
    const revisions = history.revisions ?? [];
    const active = history.active !== false;
    const view = params.get("vista") ?? "contenido";
    panel.append(element("h4", history.title || history.id),
      badge(active ? "Activa" : "Retirada", active ? "good" : "warning"),
      element("p", `Configuración ${history.configurationRevision ?? 0} · Revisiones de contenido ${revisions.length} · Última ${history.latest ?? revisions.at(-1)?.id ?? "—"}.`, "muted compact"));
    const nav = element("nav", null, "maintenance-subnav");
    nav.setAttribute("aria-label", "Vistas de la carga de código");
    const contentTab = uploadHistoryLink(history.id);
    contentTab.textContent = "Revisiones de contenido";
    if (view !== "configuracion" && view !== "perfil") contentTab.setAttribute("aria-current", "page");
    const configTab = uploadConfigurationLink(history.id);
    configTab.textContent = "Configuración";
    if (view === "configuracion") configTab.setAttribute("aria-current", "page");
    const profileTab = uploadProfileLink(history.id);
    if (view === "perfil") profileTab.setAttribute("aria-current", "page");
    nav.append(contentTab, profileTab, configTab);
    panel.append(nav);
    if (!active && view !== "configuracion" && view !== "perfil") {
      const message = element("p", "Esta carga está retirada. Las consultas, análisis, comparación y nuevas revisiones están bloqueados; se conserva el historial y sus originales.", "alert");
      const reactivate = uploadConfigurationLink(history.id);
      reactivate.textContent = "Abrir configuración para reactivarla.";
      message.append(" ", reactivate);
      panel.append(message);
    }
    if (view === "configuracion") {
      panel.append(renderUploadMaintenance(history, signal, reload), uploadConfigurationHistory(history));
      return;
    }
    if (view === "perfil") {
      panel.append(renderUploadProfileManagement(history, signal, reload), uploadConfigurationHistory(history));
      return;
    }
    if (view === "analisis") {
      if (!active) { panel.append(uploadConfigurationHistory(history)); return; }
      const revision = params.get("revisionCarga");
      if (!revision) { panel.append(element("p", "Selecciona una revisión de contenido para preparar su inventario.", "muted")); return; }
      if (!revisions.some(item => item.id === revision)) {
        panel.append(element("p", "La URL solicita una revisión de contenido que no pertenece a esta carga.", "alert"));
        return;
      }
      const source = `upload:${selected}:${revision}`;
      const inventory = await api(codeApi(source), { signal });
      if (!signal.aborted) await renderMaintenanceInventory(panel, inventory, source, signal, reload);
      return;
    }
    if (view === "cargar" || adding) {
      if (!active) { panel.append(uploadConfigurationHistory(history)); return; }
      panel.append(uploadCodeForm(history, revisions.at(-1)?.id, signal));
      return;
    }
    if (active) {
      const add = uploadHistoryLink(history.id);
      add.href += "&vista=cargar";
      add.textContent = "Cargar nueva revisión";
      add.className = "button";
      panel.append(documentMaintenanceActions(add));
    }
    panel.append(documentMaintenancePanel("Revisiones de contenido", "Versiones cargadas de archivos; sus identificadores son distintos de las versiones de configuración."),
      codeTable(["Revisión de contenido", "Fecha", "Archivos", "Estado del análisis", "Inventario"], [...revisions].reverse().map(revision => [
        revision.id, date(revision.atUtc), revision.files?.length ?? "—",
        uploadAnalysisState(revision, history),
        active ? uploadAnalysisLink(history.id, revision.id) : "Bloqueado mientras la carga está retirada"
      ]), "Sin revisiones de contenido."));
    if (!active) {
      panel.append(uploadConfigurationHistory(history));
      return;
    }
    const comparison = documentMaintenancePanel("Comparar revisiones", "Compara archivos de dos revisiones confirmadas de esta misma fuente. Cada inventario se verifica contra su recibo antes de mostrar cambios.");
    const before = element("select");
    const after = element("select");
    for (const revision of revisions) {
      before.append(element("option", `${revision.id} · ${date(revision.atUtc)}`));
      after.append(element("option", `${revision.id} · ${date(revision.atUtc)}`));
      before.lastChild.value = revision.id;
      after.lastChild.value = revision.id;
    }
    const beforeId = params.get("antes");
    const afterId = params.get("despues");
    const hasBefore = revisions.some(item => item.id === beforeId);
    const hasAfter = revisions.some(item => item.id === afterId);
    const invalidBefore = beforeId !== null && !hasBefore;
    const invalidAfter = afterId !== null && !hasAfter;
    if (beforeId === null && revisions.length > 1) before.value = revisions.at(-2).id;
    else if (hasBefore) before.value = beforeId;
    else if (invalidBefore) before.value = "";
    if (afterId === null && revisions.length) after.value = revisions.at(-1).id;
    else if (hasAfter) after.value = afterId;
    else if (invalidAfter) after.value = "";
    const beforeLabel = element("label", "Revisión anterior"); beforeLabel.append(before);
    const afterLabel = element("label", "Revisión posterior"); afterLabel.append(after);
    const result = element("div", null, "maintenance-result");
    const compareButton = element("button", "Comparar", "secondary");
    compareButton.type = "button";
    const invalidSelection = invalidBefore || invalidAfter;
    if (invalidSelection) {
      result.append(element("p", "La URL solicita una revisión que no pertenece a este historial. Selecciona una revisión válida para comparar.", "alert"));
      compareButton.disabled = true;
      const refreshCompareButton = () => { compareButton.disabled = !before.value || !after.value || before.value === after.value; };
      before.addEventListener("change", refreshCompareButton);
      after.addEventListener("change", refreshCompareButton);
    }
    compareButton.addEventListener("click", () => {
      const query = new URLSearchParams({ tipo: "codigo", carga: history.id, vista: "comparar", antes: before.value, despues: after.value });
      location.hash = "#mantenimientos?" + query;
    });
    comparison.append(documentMaintenanceActions(beforeLabel, afterLabel, compareButton), result);
    panel.append(comparison);
    if (params.get("vista") === "comparar") {
      if (!invalidSelection) {
        if (revisions.length < 2) result.append(element("p", "Se requieren dos revisiones confirmadas para comparar.", "muted"));
        else await renderUploadComparison(result, history.id, before.value, after.value, signal);
      }
    }
    panel.append(uploadConfigurationHistory(history));
    return;
  }
  let catalog;
  try { catalog = await api("/api/code-uploads", { signal }); }
  catch (error) { if (!signal.aborted) panel.append(element("p", error.message, "alert")); return; }
  if (signal.aborted) return;
  if (!catalog.configured) {
    panel.append(element("p", "La carga desde el navegador requiere un espacio de código configurado.", "muted"));
    return;
  }
  if (adding) {
    panel.append(managedSourceLink(null, null, "Volver a mantenimiento de código"), uploadCodeForm(null, null, signal));
    return;
  }
  const add = managedSourceLink(null, null, "Cargar código", "cargar");
  add.className = "button";
  if (catalog.scope) {
    const path = element("p", "Ubicación administrada: " + catalog.scope, "muted compact managed-location");
    panel.append(path);
  }
  panel.append(documentMaintenanceActions(add));
  panel.append(codeTable(["Carga", "Estado", "Versión de configuración", "Última revisión de contenido", "Revisiones de contenido", "Acciones"], (catalog.sources ?? []).map(source => [
    source.title, source.active === false ? "Retirada" : "Activa", `Configuración ${source.configurationRevision ?? 0}`,
    source.latest ?? "—", source.revisions?.length ?? 0,
    documentMaintenanceActions(uploadHistoryLink(source.id), uploadProfileLink(source.id), uploadConfigurationLink(source.id))
  ]), "No hay cargas de código."));
}

function uploadConfigurationHistory(history) {
  const section = documentMaintenancePanel("Historial de configuración", "Versiones de nombre, estado y perfil, separadas de las revisiones de contenido.");
  const rows = (history.configurations ?? []).map(configuration => [
    `Configuración ${configuration.number}`, date(configuration.atUtc), uploadActionLabel(configuration.action),
    configuration.title ?? "—", configuration.active ? "Activa" : "Retirada", configuration.reason
  ]);
  section.append(codeTable(["Versión de configuración", "Fecha", "Cambio", "Nombre", "Estado", "Motivo"], rows,
    "Sin cambios de configuración."));
  const profiles = (history.configurations ?? []).filter(configuration =>
    configuration.action === "ConfigureProfile" || configuration.profile);
  if (profiles.length) {
    const profileHistory = documentMaintenancePanel("Historial del perfil de análisis",
      "Cada versión registra el perfil aplicado; los originales de las cargas no se modifican.");
    profileHistory.append(codeTable(["Configuración", "Fecha", "OpenEdge", "Codificación", "Desconocidos", "Motivo"], profiles.map(configuration => {
      const profile = configuration.profile ?? {};
      return [
        `Configuración ${configuration.number}`, date(configuration.atUtc), profile.languageVersion ?? "No confirmado",
        uploadEncodingLabel(profile.encodingName), uploadProfileUnknowns(profile, configuration.unknowns).join(", ") || "Ninguno",
        configuration.reason ?? "-"
      ];
    }), "Sin cambios de perfil."));
    section.append(profileHistory);
  }
  return section;
}

function uploadActionLabel(action) {
  return ({ Rename: "Cambio de nombre", Retire: "Retirada", Reactivate: "Reactivación", ConfigureProfile: "Cambio de perfil" })[action] ?? action ?? "-";
}

function uploadProfileUnknowns(profile, explicit = []) {
  const unknowns = Array.isArray(explicit) ? [...explicit] : [];
  for (const [key, label] of [["languageVersion", "versión OpenEdge"], ["encodingName", "codificación"],
    ["schemaVersion", "versión de esquema"], ["proPath", "PROPATH"], ["defines", "defines"]]) {
    if (profile?.[key] == null && !unknowns.includes(label)) unknowns.push(label);
  }
  return unknowns;
}

function uploadEncodingLabel(value) {
  const normalized = typeof value === "string" ? value.toLowerCase() : value;
  return ({ "utf-8": "UTF-8", utf8: "UTF-8", "iso-8859-1": "Latin-1", latin1: "Latin-1",
    "us-ascii": "ASCII", ascii: "ASCII", "utf-16le": "UTF-16LE", "utf-16be": "UTF-16BE" })[normalized] ?? value ?? "No confirmado";
}

function uploadEncodingValue(value) {
  const normalized = typeof value === "string" ? value.toLowerCase() : value;
  return ({ utf8: "utf-8", latin1: "iso-8859-1", ascii: "us-ascii" })[normalized] ?? normalized ?? "";
}

function uploadProfileValue(profile, key) {
  const value = profile?.[key];
  if (value == null) return "No confirmado";
  if (key === "proPath") return value.length ? value.join(" · ") : "Explícitamente vacío";
  if (key === "defines") return Object.keys(value).length ? JSON.stringify(value) : "Explícitamente vacío";
  if (key === "encodingName") return uploadEncodingLabel(value);
  return value;
}

function normalizedUploadProfile(profile) {
  return {
    name: profile?.name ?? null,
    languageVersion: profile?.languageVersion ?? null,
    encodingName: uploadEncodingValue(profile?.encodingName),
    schemaVersion: profile?.schemaVersion ?? null,
    proPath: profile?.proPath == null ? null : profile.proPath.map(path => path.trim().replaceAll("\\", "/")),
    defines: profile?.defines == null ? null : Object.fromEntries(Object.entries(profile.defines).sort(([left], [right]) => left.localeCompare(right))),
    ...(profile?.includePathComparison == null ? {} : { includePathComparison: profile.includePathComparison })
  };
}
function uploadAnalysisState(revision, history) {
  if (history?.profileConfigured === false) return "Pendiente: configura un perfil con codificación confirmada";
  if (revision?.profileMatchesConfigured === false || history?.profileMatchesConfigured === false) {
    return revision?.staleReason ?? history?.staleReason ?? "Obsoleto: el perfil cambió";
  }
  if (revision?.profileMatchesConfigured === true || history?.profileMatchesConfigured === true)
    return "Inventario coincide; revisa tareas y resultados";
  const profileAtUpload = revision?.profileIdAtUpload ?? revision?.profileId;
  if (profileAtUpload && history?.profileId && profileAtUpload !== history.profileId)
    return "Perfil al cargar distinto; comprueba la vigencia actual";
  return "Comprueba la vigencia en Inventario y análisis";
}

function currentUploadProfile(history) {
  return history.profile ?? history.current?.profile ?? history.configuration?.profile ?? {};
}

function renderUploadProfileManagement(history, signal, reload) {
  const panel = documentMaintenancePanel("Perfil de análisis estático ABL",
    "Configura cómo interpretar los archivos ABL de esta carga. El perfil no ejecuta AVM ni acredita la versión real de OpenEdge.");
  const profile = currentUploadProfile(history);
  const profileId = history.profileId ?? history.configuration?.profileId ?? profile.fingerprint ?? "-";
  const latest = (history.revisions ?? []).at(-1);
  const stale = history.profileMatchesConfigured === false || latest?.profileMatchesConfigured === false
    || (latest?.profileId && history.profileId && latest.profileId !== history.profileId);
  const state = stale
    ? (history.staleReason ?? latest?.staleReason ?? "El análisis no coincide con el perfil configurado. Las citas anteriores se conservan como históricas; el nuevo perfil requiere inventario y análisis explícitos.")
    : history.profileConfigured !== true ? "Pendiente: configura un perfil con codificación confirmada antes de inventariar."
      : history.profileMatchesConfigured === true ? "El inventario coincide con el perfil. Consulta los estados de tareas y resultados; no se ejecuta análisis al cambiar el perfil."
        : "Abre Inventario y análisis para comprobar el inventario y preparar una actualización explícita.";
  const summary = documentMaintenancePanel("Perfil guardado",
    `Configuración ${history.configurationRevision ?? "-"} · Huella ${profileId}`);
  summary.append(codeTable(["Dato", "Valor"], [
    ["Nombre local", profile.name ?? "No confirmado"],
    ["Versión de OpenEdge", profile.languageVersion ?? "No confirmado"],
    ["Codificación", uploadEncodingLabel(profile.encodingName)],
    ["Versión de esquema", profile.schemaVersion ?? "No confirmado"],
    ["PROPATH", uploadProfileValue(profile, "proPath")],
    ["Defines", uploadProfileValue(profile, "defines")]
  ], "Sin perfil configurado."),
  element("p", "Estado del análisis: " + state, stale ? "badge warning" : "muted compact"),
  element("p", "Una codificación elegida no confirma OpenEdge, el esquema, PROPATH ni defines. Los datos sin confirmar permanecen desconocidos.", "muted compact"));
  const unknowns = uploadProfileUnknowns(profile, history.unknowns);
  if (unknowns.length) summary.append(element("p", "Datos desconocidos: " + unknowns.join(", ") + ".", "compact"));
  if (latest?.id) {
    const inventoryLink = uploadAnalysisLink(history.id, latest.id);
    inventoryLink.textContent = "Abrir inventario y análisis";
    inventoryLink.className = "button secondary";
    summary.append(documentMaintenanceActions(inventoryLink));
  }
  panel.append(summary);
  if (history.active === false) {
    panel.append(element("p", "Esta carga está retirada. Reactívala desde Configuración antes de cambiar su perfil.", "alert"));
    return panel;
  }

  const form = element("form", null, "judgment-form maintenance-form maint-fields");
  const legacyName = profile.name === "Carga local sin perfil OpenEdge confirmado";
  const name = codeField("Nombre local del perfil", legacyName ? "" : profile.name ?? "");
  name.input.required = true;
  name.input.maxLength = 120;
  name.input.placeholder = "Nombre para reconocer esta configuración";
  const language = codeField("Versión de OpenEdge (opcional)", profile.languageVersion ?? "");
  language.input.maxLength = 128;
  language.input.placeholder = "No confirmado";
  const encodingGroup = element("label", "Codificación del código ABL");
  const encoding = element("select");
  encoding.required = true;
  encoding.append(option("", "Selecciona una codificación confirmada"),
    option("utf-8", "UTF-8"), option("iso-8859-1", "Latin-1"), option("us-ascii", "ASCII"));
  encoding.value = uploadEncodingValue(profile.encodingName);
  encodingGroup.append(encoding);
  const schema = codeField("Versión de esquema (opcional)", profile.schemaVersion ?? "");
  schema.input.maxLength = 128;
  schema.input.placeholder = "No confirmado";
  const proPath = codeField("PROPATH (opcional, una ruta por línea; [] si sabes que está vacío)",
    profile.proPath == null ? "" : profile.proPath.length ? profile.proPath.join("\n") : "[]", true);
  const defines = codeField("Defines (opcional, objeto JSON)", profile.defines ? JSON.stringify(profile.defines, null, 2) : "", true);
  const reason = codeField("Motivo del cambio", "", true);
  reason.input.required = true;
  reason.input.minLength = 3;
  reason.input.maxLength = 500;
  const actions = documentMaintenanceActions();
  const previewButton = element("button", "Preparar vista previa", "secondary");
  previewButton.type = "submit";
  actions.append(previewButton);
  const output = element("div", null, "maintenance-result maint-status");
  output.setAttribute("aria-live", "polite");
  form.append(name.group, language.group, encodingGroup, schema.group, proPath.group, defines.group,
    reason.group, element("p", "La codificación es obligatoria y no se infiere. UTF-16 no está disponible para estas cargas: el formato actual rechaza bytes NUL.", "muted compact"),
    actions, output);

  let pendingEnvelope = null;
  let pendingPreview = null;
  let busy = false;
  for (const input of [name.input, language.input, encoding, schema.input, proPath.input, defines.input, reason.input]) {
    input.addEventListener("input", clearPreview);
    input.addEventListener("change", clearPreview);
  }
  form.addEventListener("submit", event => {
    event.preventDefault();
    void prepare();
  });

  function clearPreview() {
    if (busy) return;
    pendingEnvelope = null;
    pendingPreview = null;
    output.replaceChildren();
  }

  async function prepare() {
    if (busy || !form.reportValidity()) return;
    let variables = null;
    const rawDefines = defines.input.value.trim();
    if (rawDefines) {
      try { variables = JSON.parse(rawDefines); }
      catch { output.replaceChildren(element("p", "Defines requiere un objeto JSON válido.", "alert")); return; }
      if (!variables || Array.isArray(variables) || typeof variables !== "object"
        || Object.values(variables).some(value => typeof value !== "string")) {
        output.replaceChildren(element("p", "Cada define requiere un valor de texto.", "alert")); return;
      }
      const pairs = Object.entries(variables);
      if (pairs.length > 64 || pairs.some(([key, value]) => !key.trim() || key.length > 128 || value.length > 512
        || /[\u0000-\u001f\u007f]/.test(key) || /[\u0000-\u001f\u007f]/.test(value))) {
        output.replaceChildren(element("p", "Defines admite hasta 64 pares; cada nombre puede tener 128 caracteres y cada valor 512, sin caracteres de control.", "alert"));
        return;
      }
    }
    const value = input => input.value.trim() || null;
    const rawProPath = value(proPath.input);
    const proPathValue = rawProPath == null ? null : rawProPath === "[]" ? []
      : rawProPath.split(/\r?\n/).map(path => path.trim().replaceAll("\\", "/")).filter(Boolean);
    if (proPathValue && (proPathValue.length > 64 || proPathValue.some(path => path.length > 512
      || /^[A-Za-z]:/.test(path) || path.startsWith("/") || path.split("/").includes("..") || /[\u0000-\u001f\u007f]/.test(path)))) {
      output.replaceChildren(element("p", "PROPATH admite hasta 64 rutas relativas, de máximo 512 caracteres cada una.", "alert"));
      return;
    }
    const proposedProfile = {
      name: name.input.value.trim(), languageVersion: value(language.input), encodingName: encoding.value,
      schemaVersion: value(schema.input), proPath: proPathValue, defines: variables,
      ...(profile.includePathComparison == null ? {} : { includePathComparison: profile.includePathComparison })
    };
    if (!proposedProfile.name || proposedProfile.name.length > 120 || /[\u0000-\u001f\u007f]/.test(proposedProfile.name)
      || [proposedProfile.languageVersion, proposedProfile.schemaVersion].some(item => item && (item.length > 128 || /[\u0000-\u001f\u007f]/.test(item)))) {
      output.replaceChildren(element("p", "El nombre requiere hasta 120 caracteres; las versiones pueden tener hasta 128 caracteres sin controles.", "alert"));
      return;
    }
    if (!legacyName && JSON.stringify(normalizedUploadProfile(proposedProfile)) === JSON.stringify(normalizedUploadProfile(profile))) {
      output.replaceChildren(element("p", "El perfil no cambió.", "compact"));
      return;
    }
    const reasonValue = reason.input.value.trim();
    if (reasonValue.length < 3 || reasonValue.length > 500) {
      output.replaceChildren(element("p", "Escribe un motivo de entre 3 y 500 caracteres.", "alert"));
      reason.input.focus();
      return;
    }
    const change = {
      action: "ConfigureProfile", expectedRevision: history.configurationRevision,
      operationId: crypto.randomUUID(), reason: reasonValue
    };
    const envelope = { change, profile: proposedProfile };
    pendingEnvelope = envelope;
    pendingPreview = null;
    busy = true;
    previewButton.disabled = true;
    for (const input of [name.input, language.input, encoding, schema.input, proPath.input, defines.input, reason.input]) input.disabled = true;
    output.replaceChildren(element("p", "Preparando la vista previa del perfil.", "compact"));
    try {
      const preview = await api(`/api/code-uploads/${encodeURIComponent(history.id)}/maintenance/preview`, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(envelope), signal
      });
      if (signal.aborted || pendingEnvelope !== envelope) return;
      pendingPreview = preview;
      renderPreview(preview, envelope);
    } catch (error) {
      if (!signal.aborted && pendingEnvelope === envelope) output.replaceChildren(element("p", error.message, "alert"));
    } finally {
      busy = false;
      if (!signal.aborted) {
        previewButton.disabled = false;
        for (const input of [name.input, language.input, encoding, schema.input, proPath.input, defines.input, reason.input]) input.disabled = false;
      }
    }
  }

  function renderPreview(preview, envelope) {
    const current = preview.current?.profile ?? {};
    const proposed = preview.proposed?.profile ?? envelope.profile;
    const box = documentMaintenancePanel("Revisa el perfil", `Configuración ${preview.expectedRevision} → ${preview.revision}`);
    box.append(codeTable(["Dato", "Actual", "Propuesto"], [
      ["Nombre local", current.name ?? "No confirmado", proposed.name ?? "No confirmado"],
      ["Versión de OpenEdge", current.languageVersion ?? "No confirmado", proposed.languageVersion ?? "No confirmado"],
      ["Codificación", uploadProfileValue(current, "encodingName"), uploadProfileValue(proposed, "encodingName")],
      ["Versión de esquema", current.schemaVersion ?? "No confirmado", proposed.schemaVersion ?? "No confirmado"],
      ["PROPATH", uploadProfileValue(current, "proPath"), uploadProfileValue(proposed, "proPath")],
      ["Defines", uploadProfileValue(current, "defines"), uploadProfileValue(proposed, "defines")],
      ["Huella del perfil", preview.current?.profileId ?? "-", preview.proposed?.profileId ?? "-"],
      ["Datos desconocidos", uploadProfileUnknowns(current, preview.current?.unknowns).join(", ") || "Ninguno",
        uploadProfileUnknowns(proposed, preview.proposed?.unknowns).join(", ") || "Ninguno"]
    ], ""),
    element("p", "Motivo: " + envelope.change.reason, "compact"),
    element("p", "Los bytes y snapshots existentes se conservan. Las citas anteriores se conservan como históricas. El nuevo perfil requiere inventario y análisis explícitos.", "badge warning"),
    element("p", preview.revisionsPreserved ? "La vista previa confirma que las revisiones y originales se conservan." : "Revisa la confirmación del backend sobre la conservación de revisiones.", "muted compact"));
    const status = element("p", "", "compact");
    status.setAttribute("role", "status");
    const confirm = codeButton("Confirmar perfil", async () => {
      if (busy || pendingPreview !== preview || pendingEnvelope !== envelope) return;
      busy = true;
      setDisabled(true);
      status.textContent = "Confirmando el perfil. No se ejecutarán inventario ni análisis.";
      try {
        await api(`/api/code-uploads/${encodeURIComponent(history.id)}/maintenance/apply`, {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ ...envelope, previewId: preview.id }), signal
        });
        if (!signal.aborted && pendingPreview === preview) reload("Perfil guardado. El inventario queda pendiente; después debes ejecutar el análisis explícitamente. Las citas anteriores se conservan como históricas.");
      } catch (error) {
        if (!signal.aborted && pendingPreview === preview) {
          status.textContent = `${error.message} Actualiza la ficha antes de iniciar otra operación. Reintentar conserva esta misma confirmación.`;
          confirm.textContent = "Reintentar la misma confirmación";
          recovery.hidden = false;
          setDisabled(false);
        }
      } finally { busy = false; }
    });
    const cancel = codeButton("Cancelar vista previa", clearPreview);
    const refresh = codeButton("Actualizar ficha", () => reload("Ficha actualizada."));
    const recovery = documentMaintenanceActions(refresh);
    recovery.hidden = true;
    function setDisabled(disabled) {
      for (const input of [name.input, language.input, encoding, schema.input, proPath.input, defines.input, reason.input]) input.disabled = disabled;
      previewButton.disabled = disabled;
      confirm.disabled = disabled;
      cancel.disabled = disabled;
      refresh.disabled = disabled;
    }
    box.append(documentMaintenanceActions(confirm, cancel), status, recovery);
    output.replaceChildren(box);
  }
  panel.append(form);
  return panel;
}

function renderUploadMaintenance(history, signal, reload) {
  const active = history.active !== false;
  const panel = documentMaintenancePanel("Ajustes de la carga", "Cada cambio requiere una vista previa y una confirmación explícita. El motivo queda en el historial.");
  const form = element("form", null, "judgment-form maintenance-form maint-fields");
  const title = codeField("Nombre visible", history.title ?? "");
  title.group.hidden = !active;
  title.input.disabled = !active;
  title.input.maxLength = 120;
  const reason = codeField("Motivo del cambio (3–500 caracteres)", "", true);
  reason.input.required = true;
  reason.input.minLength = 3;
  reason.input.maxLength = 500;
  reason.input.rows = 3;
  const output = element("div", null, "maintenance-result maint-status");
  output.setAttribute("aria-live", "polite");
  const rename = codeButton("Preparar cambio de nombre", () => prepare("Rename"));
  rename.hidden = !active;
  rename.disabled = !active;
  const toggle = codeButton(active ? "Preparar retirada" : "Preparar reactivación", () => prepare(active ? "Retire" : "Reactivate"));
  let pendingChange = null;
  let pendingPreview = null;
  let busy = false;
  form.append(title.group, reason.group, documentMaintenanceActions(rename, toggle), output);
  form.addEventListener("submit", event => event.preventDefault());
  for (const input of [title.input, reason.input]) input.addEventListener("input", () => {
    pendingChange = null;
    pendingPreview = null;
    output.replaceChildren();
  });

  async function prepare(action) {
    if (busy) return;
    if (!active && action === "Rename") return;
    title.input.required = action === "Rename";
    if (!form.reportValidity()) return;
    const name = title.input.value.trim();
    const rationale = reason.input.value.trim();
    if (rationale.length < 3 || rationale.length > 500) {
      output.replaceChildren(element("p", "El motivo requiere entre 3 y 500 caracteres no vacíos.", "alert"));
      reason.input.focus();
      return;
    }
    if (action === "Rename" && !name) {
      title.input.setCustomValidity("Escribe el nombre visible de la carga.");
      form.reportValidity();
      title.input.setCustomValidity("");
      return;
    }
    if (action === "Rename" && name === history.title) {
      output.replaceChildren(element("p", "El nombre no ha cambiado.", "compact"));
      return;
    }
    const change = pendingChange?.action === action ? pendingChange : {
      action,
      expectedRevision: history.configurationRevision ?? 0,
      operationId: crypto.randomUUID(),
      reason: rationale,
      ...(action === "Rename" ? { title: name } : {})
    };
    pendingChange = change;
    pendingPreview = null;
    busy = true;
    rename.disabled = true;
    toggle.disabled = true;
    output.replaceChildren(element("p", "Preparando vista previa…", "compact"));
    try {
      const preview = await api(`/api/code-uploads/${encodeURIComponent(history.id)}/maintenance/preview`, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ change }), signal
      });
      if (signal.aborted || pendingChange !== change) return;
      pendingPreview = preview;
      renderPreview(preview, change);
    } catch (error) {
      if (!signal.aborted && pendingChange === change) output.replaceChildren(element("p", error.message, "alert"));
    } finally {
      busy = false;
      if (!signal.aborted) { rename.disabled = !active; toggle.disabled = false; }
    }
  }

  function renderPreview(preview, change) {
    const current = preview.current ?? {};
    const proposed = preview.proposed ?? {};
    const box = documentMaintenancePanel("Revisa el cambio", `${uploadActionLabel(preview.action)} · Configuración ${preview.expectedRevision} → ${preview.revision}`);
    box.append(codeTable(["Dato", "Actual", "Propuesto"], [
      ["Nombre visible", current.title ?? "—", proposed.title ?? "—"],
      ["Estado", current.active ? "Activa" : "Retirada", proposed.active ? "Activa" : "Retirada"],
      ["Versión de configuración", current.configurationRevision ?? preview.expectedRevision, proposed.configurationRevision ?? preview.revision]
    ], ""),
    element("p", `Motivo: ${preview.reason ?? change.reason}`, "compact"),
    element("p", preview.revisionsPreserved ? "Las revisiones de contenido y los originales se conservan." : "La vista previa no confirma la conservación de las revisiones de contenido.", "muted compact"));
    const status = element("p", "", "compact");
    status.setAttribute("role", "status");
    const refresh = codeButton("Actualizar ficha", () => reload("Ficha actualizada."));
    const recovery = documentMaintenanceActions(refresh);
    recovery.hidden = true;
    const confirm = codeButton("Confirmar cambio", async () => {
      if (busy || pendingPreview !== preview || pendingChange !== change) return;
      busy = true;
      setApplyDisabled(true);
      status.textContent = "Confirmando cambio…";
      try {
        await api(`/api/code-uploads/${encodeURIComponent(history.id)}/maintenance/apply`, {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ change, previewId: preview.id }), signal
        });
        if (!signal.aborted && pendingPreview === preview) reload("Configuración de la carga actualizada.");
      } catch (error) {
        if (!signal.aborted && pendingPreview === preview) {
          status.textContent = `${error.message} Comprueba si se aplicó y actualiza la ficha antes de otro cambio. Reintentar conserva esta misma operación.`;
          confirm.textContent = "Reintentar la misma confirmación";
          recovery.hidden = false;
          setApplyDisabled(false);
        }
      } finally { busy = false; }
    });
    const cancel = codeButton("Cancelar vista previa", () => {
      pendingChange = null;
      pendingPreview = null;
      output.replaceChildren();
    });
    function setApplyDisabled(disabled) {
      title.input.disabled = disabled || !active;
      reason.input.disabled = disabled;
      rename.disabled = disabled || !active;
      toggle.disabled = disabled;
      confirm.disabled = disabled;
      cancel.disabled = disabled;
      refresh.disabled = disabled;
    }
    box.append(documentMaintenanceActions(confirm, cancel), status, recovery);
    output.replaceChildren(box);
  }

  panel.append(form);
  return panel;
}

function uploadAnalysisLink(id, revision) {
  const link = element("a", "Inventario y análisis");
  const query = new URLSearchParams({ tipo: "codigo", carga: id, revisionCarga: revision, vista: "analisis" });
  link.href = "#mantenimientos?" + query;
  return link;
}

function uploadHistoryLink(id) {
  const link = element("a", "Historial");
  link.href = `#mantenimientos?tipo=codigo&carga=${encodeURIComponent(id)}`;
  return link;
}

function uploadProfileLink(id) {
  const link = element("a", "Perfil de análisis");
  link.href = `#mantenimientos?tipo=codigo&carga=${encodeURIComponent(id)}&vista=perfil`;
  return link;
}

function uploadConfigurationLink(id) {
  const link = element("a", "Configuración");
  link.href = `#mantenimientos?tipo=codigo&carga=${encodeURIComponent(id)}&vista=configuracion`;
  return link;
}

async function renderUploadComparison(host, sourceId, beforeId, afterId, signal) {
  host.replaceChildren();
  if (!beforeId || !afterId || beforeId === afterId) {
    host.append(element("p", beforeId === afterId ? "Selecciona dos revisiones distintas." : "Selecciona las dos revisiones.", "muted"));
    return;
  }
  try {
    const query = new URLSearchParams({ before: beforeId, after: afterId });
    const comparison = await api(`/api/code-uploads/${encodeURIComponent(sourceId)}/compare?${query}`, { signal });
    if (signal.aborted) return;
    const rows = comparison.changes ?? [];
    const changedCount = (comparison.summary?.added ?? 0) + (comparison.summary?.removed ?? 0) + (comparison.summary?.modified ?? 0);
    const details = file => file ? `${file.path} · ${file.bytes} bytes · SHA-256 ${file.sha256}` : "—";
    host.append(element("p", `Revisión ${comparison.beforeRevision.id} → ${comparison.afterRevision.id} · ${comparison.hasChanges ? `${changedCount} cambio(s)` : "sin cambios"}.`, "compact"),
      element("p", "Las rutas con diferencias solo de mayúsculas aparecen como archivo retirado y archivo agregado; no se infieren renombres.", "muted compact"),
      codeTable(["Ruta", "Estado", "Antes", "Después"], rows.map(row => [row.path, row.status, details(row.before), details(row.after)]),
        comparison.hasChanges ? "No hay archivos registrados." : "Las dos revisiones no contienen archivos."));
  } catch (error) {
    if (!signal.aborted) host.append(element("p", error.message, "alert"));
  }
}

function uploadCodeForm(source, expectedRevision, signal) {
  const form = element("form", null, "judgment-form maintenance-form maint-fields");
  const id = codeField("Identificador de fuente", source?.id ?? "");
  id.input.required = true; id.input.pattern = "[a-z0-9][a-z0-9_\\-]{0,63}";
  id.input.readOnly = !!source;
  const title = codeField("Nombre visible", source?.title ?? "");
  title.input.readOnly = !!source;
  if (source) title.group.append(element("small", "El nombre de una carga existente se cambia desde Configuración."));
  title.input.required = true; title.input.maxLength = 120;
  const files = element("input"); files.type = "file"; files.multiple = true;
  const fileLabel = element("label", "Seleccionar archivos"); fileLabel.append(files);
  const folder = element("input"); folder.type = "file"; folder.multiple = true; folder.webkitdirectory = true;
  const folderLabel = element("label", "Seleccionar carpeta"); folderLabel.append(folder);
  const selected = element("p", "Sin archivos seleccionados.", "compact");
  const output = element("div", null, "maintenance-result maint-status"); output.setAttribute("aria-live", "polite");
  let draft = null;
  for (const input of [id.input, title.input]) input.addEventListener("input", () => { draft = null; output.replaceChildren(); });
  const readFiles = input => Array.from(input.files ?? []);
  const showSelection = () => {
    draft = null; output.replaceChildren();
    const chosen = readFiles(files).length ? readFiles(files) : readFiles(folder);
    selected.textContent = chosen.length ? `${chosen.length} archivo(s) seleccionado(s).` : "Sin archivos seleccionados.";
  };
  files.addEventListener("change", () => { if (files.files.length) folder.value = ""; showSelection(); });
  folder.addEventListener("change", () => { if (folder.files.length) files.value = ""; showSelection(); });
  const submit = element("button", "Preparar vista previa", "secondary"); submit.type = "submit";
  form.append(id.group, title.group, fileLabel, folderLabel, selected, documentMaintenanceActions(submit), output);
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (!form.reportValidity()) return;
    const chosen = readFiles(files).length ? readFiles(files) : readFiles(folder);
    if (!chosen.length) { output.textContent = "Selecciona archivos o una carpeta."; return; }
    if (chosen.length > 64 || chosen.some(file => !file.size || file.size > 256 * 1024)
      || chosen.reduce((sum, file) => sum + file.size, 0) > 4 * 1024 * 1024) {
      output.textContent = "La carga admite hasta 64 archivos, 256 KiB por archivo y 4 MiB en total."; return;
    }
    if (!draft) {
      const batch = crypto.randomUUID();
      const paths = chosen.map(file => file.webkitRelativePath || file.name);
      const body = new FormData();
      body.set("id", id.input.value.trim()); body.set("title", title.input.value.trim()); body.set("batch", batch);
      if (expectedRevision) body.set("expectedRevision", expectedRevision);
      body.set("paths", JSON.stringify(paths));
      chosen.forEach(file => body.append("files", file, file.name));
      draft = { body, id: id.input.value.trim(), title: title.input.value.trim(), batch };
    }
    const submitted = draft;
    submit.disabled = true; output.textContent = "Preparando vista previa…";
    try {
      const preview = await api("/api/code-uploads/preview", { method: "POST", body: submitted.body, signal });
      if (draft !== submitted || signal.aborted) return;
      draft.preview = preview;
      renderUploadPreview(output, draft, signal, () => { draft = null; files.value = ""; folder.value = ""; showSelection(); });
    } catch (error) { if (draft === submitted && !signal.aborted) output.textContent = error.message; }
    finally { submit.disabled = false; }
  });
  return form;
}

function renderUploadPreview(host, draft, signal, discard) {
  const preview = draft.preview;
  const box = documentMaintenancePanel("Revisa la carga", `${preview.files?.length ?? 0} archivos · fuente ${preview.sourceId} · revisión esperada ${preview.expectedRevision ?? "nueva"}`);
  box.append(codeTable(["Ruta", "Bytes", "SHA-256"], (preview.files ?? []).map(file => [file.path, file.bytes, file.sha256]), "Sin archivos."),
    codeTable(["Ruta", "Cambio"], (preview.changes ?? []).map(change => [change.path, change.kind]), "Sin cambios detectados."));
  const status = element("p", "", "compact");
  const confirm = codeButton("Confirmar carga", async () => {
    confirm.disabled = true; status.textContent = "Guardando revisión…";
    let body = draft.confirmBody;
    if (!body) {
      body = new FormData();
      for (const [key, value] of draft.body.entries()) body.append(key, value);
      body.set("previewId", preview.previewId);
      draft.confirmBody = body;
    }
    try {
      const result = await api("/api/code-uploads/confirm", { method: "POST", body });
      status.textContent = `Carga confirmada: ${result.id ?? result.sourceId}.`;
      confirm.disabled = true;
      if (!signal.aborted) location.hash = uploadHistoryLink(result.sourceId).getAttribute("href");
    } catch (error) { status.textContent = `${error.message} Puedes reintentar exactamente la misma confirmación.`; confirm.disabled = false; }
  });
  const cancel = codeButton("Descartar vista previa", discard);
  box.append(documentMaintenanceActions(confirm, cancel), status);
  host.replaceChildren(box);
}
