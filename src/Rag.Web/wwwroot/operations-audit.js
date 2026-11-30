"use strict";

(() => {
  const pageSize = 25;
  const sourceLabels = { "remote-read": "Lectura remota", catalog: "Catálogo", editorial: "Editorial" };
  const actionLabels = { review: "Registrar revisión", execute: "Ejecutar lectura", publish: "Publicar",
    retire: "Retirar catálogo", prepare: "Preparar borrador", withdraw: "Retirar publicación" };
  const operationLabels = { SchemaRead: "Lectura de esquema", DataRead: "Lectura de datos" };
  const reasonLabels = { PermissionDenied: "Permiso insuficiente", QueryNotAllowed: "Consulta o revisión fuera de contrato",
    InvalidParameters: "Parámetros fuera de contrato", LimitExceeded: "Límite excedido", TimedOut: "Tiempo agotado",
    Cancelled: "Cancelada", ProviderFailure: "Fallo del proveedor", StaleProfile: "Perfil desactualizado",
    ProfileUnavailable: "Perfil no disponible", UnregisteredProvider: "Proveedor sin registrar",
    StorageUnavailable: "Estado no disponible", DestinationNotAllowed: "Destino fuera de contrato", InvalidProfile: "Perfil inválido" };
  const outcomeLabels = { succeeded: "Correcta", rejected: "Rechazada", failed: "Fallida", pending: "Pendiente",
    published: "Publicada", retired: "Retirada", draft: "Borrador", reviewed: "Revisada" };
  Object.assign(actionLabels, { "evidence-assess": "Evaluar evidencia", "evidence-hold": "Retener para revisión" });
  Object.assign(outcomeLabels, { Current: "Vigente al evaluar", Affected: "Evidencia afectada", Indeterminate: "Indeterminado", held: "Retenida para revisión" });
  Object.assign(reasonLabels, { Current: "Vigente al evaluar", Affected: "Evidencia afectada", Indeterminate: "Indeterminado" });
  const recoveryPhaseLabels = { Prepared: "Preparada", ArchiveSealed: "Archivo sellado", ArchiveIndexPublished: "Índice publicado",
    ActiveJournalSwapped: "Diario activo actualizado", Unrecoverable: "No recuperable" };
  const archiveBlockLabels = { LegacyPending: "Hay un intento de escritura heredado sin resolver; se conserva sin repararlo.",
    ArchiveRecoveryRequired: "Hay una transacción de archivo que requiere revisión.", AuditStorageUnavailable: "El almacenamiento no está disponible.",
    NoCompletedAttempts: "No hay intentos terminados para archivar.", ArchiveFileLimit: "El archivo alcanzó el límite de tamaño.",
    ArchiveCountLimit: "Se alcanzó el límite de archivos; no se purga ninguno.", ArchiveStorageLimit: "Se alcanzó el límite total de almacenamiento; no se purga ningún archivo.",
    AlreadyArchived: "Esta vista previa ya está archivada." };
  const view = { offset: 0, snapshot: null, total: 0, hasMore: false, busy: false, request: null, changed: false };
  const archiveView = {
    selectedArchiveId: null,
    preview: null, previewBusy: false, previewRequest: null,
    listOffset: 0, listSnapshot: null, listTotal: 0, listHasMore: false, listBusy: false, listRequest: null, archives: [],
    recovery: null, recoveryBusy: false, recoveryRequest: null, recoveryPostBusy: false,
    archivePostBusy: false, archivePostUncertain: false, uncertainArchiveSourceSha256: null, uncertainArchiveCount: null,
    recoveryPostUncertain: false, uncertainRecoveryTransactionId: null, moduleRefreshBusy: false, generation: 0
  };
  const id = name => document.getElementById("operations-audit-" + name);
  const text = (tag, value, className) => {
    const node = document.createElement(tag);
    if (value !== undefined && value !== null && value !== "") node.textContent = value;
    if (className) node.className = className;
    return node;
  };
  const displayDate = value => {
    if (!value) return "Fecha no disponible";
    const parsed = new Date(value);
    return Number.isNaN(parsed.valueOf()) ? "Fecha no disponible" : new Intl.DateTimeFormat("es-MX", {
      dateStyle: "medium", timeStyle: "short", timeZone: "UTC"
    }).format(parsed) + " UTC";
  };
  const isHash = value => typeof value === "string" && /^[a-f0-9]{64}$/i.test(value);
  const isOrphanId = value => isHash(value) || value === "unknown-file" || value === "directory-limit";
  const isCount = value => Number.isSafeInteger(value) && value >= 0;
  const shortHash = value => isHash(value) ? value.slice(0, 12) + "…" + value.slice(-8) : "No disponible";
  const formatBytes = value => isCount(value) ? new Intl.NumberFormat("es-MX").format(value) + " bytes" : "No disponible";
  const displayId = value => isHash(value) ? value.slice(0, 12) + "…" + value.slice(-8) : "Identificador no disponible";
  const detail = (list, label, value, code = false) => {
    if (value === null || value === undefined || value === "") return;
    const term = text("dt", label);
    const description = document.createElement("dd");
    if (code) description.append(text("code", String(value)));
    else description.textContent = String(value);
    list.append(term, description);
  };
  const setStatus = (node, message, isError = false) => {
    if (!node) return;
    node.textContent = message || "";
    node.classList.toggle("alert", isError);
  };
  async function responseError(response, fallback) {
    let body = null;
    try { body = await response.json(); } catch { }
    const message = body && [body.message, body.error, body.detail, body.blockReason].find(value => typeof value === "string" && value.trim());
    return message ? String(message).trim() : fallback + " Código " + response.status + ".";
  }
  function archiveGenerationCurrent(generation) {
    return archiveView.generation === generation && Boolean(document.getElementById("operations-audit-section"));
  }
  function clearRows() {
    id("results").replaceChildren();
    id("pagination").hidden = true;
  }
  function clearOperationsAudit() {
    view.request?.abort();
    view.request = null;
    view.snapshot = null;
    view.offset = 0;
    view.changed = false;
    view.busy = false;
    clearRows();
    id("status").textContent = "";
    id("reload").hidden = true;
    clearArchiveModule();
  }
  function internalHref(value) {
    if (typeof value !== "string" || !value.startsWith("/") || value.startsWith("//") || value.includes("\\")) return null;
    try {
      const parsed = new URL(value, location.origin);
      return parsed.origin === location.origin ? parsed.pathname + parsed.search + parsed.hash : null;
    } catch { return null; }
  }
  function renderItem(item) {
    const article = text("article", undefined, "operations-audit-card panel");
    article.dataset.auditId = item.id;
    article.dataset.source = item.source;
    article.dataset.outcome = item.outcome;
    const top = text("div", undefined, "operations-audit-top");
    top.append(text("h3", actionLabels[item.action] || "Operación registrada"));
    const outcome = outcomeLabels[item.outcome];
    if (outcome) top.append(text("span", outcome, "badge"));
    article.append(top);
    article.append(text("p", `${displayDate(item.atUtc)} · ${sourceLabels[item.source] || "Origen no disponible"}`, "compact"));
    const details = document.createElement("dl");
    const add = (label, value) => {
      if (value === null || value === undefined || value === "") return;
      details.append(text("dt", label), text("dd", String(value)));
    };
    add(item.source === "editorial" ? "Publicación" : item.source === "catalog" ? "Catálogo" : "Perfil", item.scopeId);
    add("Revisión", item.revision);
    add("Proveedor", item.providerId);
    add("Operación", operationLabels[item.operation]);
    add("Consulta aprobada", item.queryId);
    if (item.source === "remote-read") {
      add("Catálogo", item.catalogId);
      add("Revisión de catálogo solicitada", item.catalogRevision);
      add("Filas", item.rowCount);
      add("Bytes", item.bytesRead);
    }
    if (item.actorKind === "declared") add("Responsable declarado", item.declaredResponsible || "Declarado en el expediente");
    else if (item.actorKind === "local") add("Actor", "Operación local sin identidad verificada");
    add("Motivo registrado", reasonLabels[item.reasonCode]);
    if (details.childElementCount) article.append(details);
    const href = internalHref(item.href);
    if (href) {
      const link = text("a", "Abrir detalle relacionado");
      link.href = href;
      article.append(link);
    }
    return article;
  }
  function filters() {
    const query = new URLSearchParams({ offset: String(view.offset), limit: String(pageSize) });
    const source = id("source").value;
    const outcome = id("outcome").value;
    if (archiveView.selectedArchiveId && isHash(archiveView.selectedArchiveId)) {
      query.set("source", "remote-read");
      query.set("archiveId", archiveView.selectedArchiveId);
    } else if (source) query.set("source", source);
    if (outcome) query.set("outcome", outcome);
    const from = id("from").value;
    const to = id("to").value;
    if (from) query.set("fromUtc", new Date(from + "Z").toISOString());
    if (to) query.set("toUtc", new Date(to + "Z").toISOString());
    if (view.snapshot) query.set("snapshot", view.snapshot);
    return query;
  }
  function showRecovery(message) {
    clearRows();
    view.snapshot = null;
    view.offset = 0;
    view.changed = true;
    id("status").textContent = message;
    id("status").classList.add("alert");
    id("reload").hidden = false;
  }
  function clearArchiveModule() {
    archiveView.generation++;
    archiveView.previewRequest?.abort();
    archiveView.listRequest?.abort();
    archiveView.recoveryRequest?.abort();
    archiveView.previewRequest = archiveView.listRequest = archiveView.recoveryRequest = null;
    archiveView.previewBusy = archiveView.listBusy = archiveView.recoveryBusy = false;
    archiveView.moduleRefreshBusy = false;
    id("archive-refresh").disabled = archiveView.archivePostBusy;
    id("recovery-refresh").disabled = archiveView.recoveryPostBusy;
  }
  function renderArchivePreview(preview) {
    const box = id("archive-preview");
    const fields = id("archive-preview-details");
    const confirm = id("archive-confirm");
    fields.replaceChildren();
    detail(fields, "Intentos terminados elegibles", new Intl.NumberFormat("es-MX").format(preview.eligibleCount));
    detail(fields, "Intentos pendientes que permanecerán activos", new Intl.NumberFormat("es-MX").format(preview.pendingCount));
    detail(fields, "Registros actuales", new Intl.NumberFormat("es-MX").format(preview.activeCount));
    detail(fields, "Tamaño estimado del archivo", formatBytes(preview.archiveBytes));
    detail(fields, "Archivos existentes / tamaño total", `${preview.archiveCount} / ${formatBytes(preview.totalArchiveBytes)}`);
    detail(fields, "Primer intento", displayDate(preview.firstStartedUtc));
    detail(fields, "Último intento terminado", displayDate(preview.lastFinishedUtc));
    detail(fields, "SHA-256 del diario activo", shortHash(preview.activeSha256), true);
    detail(fields, "SHA-256 del índice de archivo", preview.archiveIndexSha256 ? shortHash(preview.archiveIndexSha256)
      : preview.canArchive ? "Aún no existe índice" : "No disponible", true);
    const blockReason = typeof preview.blockReason === "string" && preview.blockReason.trim()
      ? `No se puede archivar: ${archiveBlockLabels[preview.blockReason] || preview.blockReason}` : "";
    id("archive-preview-warning").textContent = `${new Intl.NumberFormat("es-MX").format(preview.pendingCount)} intento(s) pendiente(s) permanecerán en el diario activo. ${blockReason}`.trim();
    confirm.textContent = `Confirmar archivo de ${new Intl.NumberFormat("es-MX").format(preview.eligibleCount)} intentos terminados`;
    confirm.disabled = !preview.canArchive || preview.eligibleCount < 1 || archiveView.archivePostBusy
      || archiveView.moduleRefreshBusy || archiveView.archivePostUncertain;
    box.hidden = false;
  }
  function validPreview(value) {
    return value && typeof value === "object" && typeof value.canArchive === "boolean"
      && (value.previewId === null || isHash(value.previewId))
      && (value.activeSha256 === null || isHash(value.activeSha256))
      && (value.archiveIndexSha256 === null || isHash(value.archiveIndexSha256))
      && isCount(value.eligibleCount) && isCount(value.archiveBytes) && isCount(value.pendingCount)
      && isCount(value.activeCount) && isCount(value.archiveCount) && isCount(value.totalArchiveBytes)
      && (value.firstStartedUtc === null || typeof value.firstStartedUtc === "string")
      && (value.lastFinishedUtc === null || typeof value.lastFinishedUtc === "string")
      && (value.blockReason === null || typeof value.blockReason === "string")
      && (!value.canArchive || typeof value.previewId === "string" && isHash(value.activeSha256) && value.eligibleCount > 0);
  }
  async function loadArchivePreview() {
    if (!document.getElementById("operations-audit-archive")) return null;
    archiveView.previewRequest?.abort();
    const controller = new AbortController();
    archiveView.previewRequest = controller;
    const generation = archiveView.generation;
    archiveView.previewBusy = true;
    id("archive-preview").hidden = true;
    id("archive-confirm").disabled = true;
    setStatus(id("archive-status"), "Consultando vista previa del diario activo.");
    try {
      const response = await fetch("/api/remote-database/audit/archive/preview", {
        headers: { Accept: "application/json" }, signal: controller.signal
      });
      if (!archiveGenerationCurrent(generation) || archiveView.previewRequest !== controller) return null;
      if (response.status === 409) {
        archiveView.preview = null;
        setStatus(id("archive-status"), "El diario cambió durante la vista previa. Actualiza el estado antes de confirmar.", true);
        return null;
      }
      if (response.status === 503) {
        archiveView.preview = null;
        const message = await responseError(response, "El almacenamiento no permite generar la vista previa.");
        setStatus(id("archive-status"), `La vista previa está bloqueada. No se modificó ningún archivo. ${message}`, true);
        return null;
      }
      if (!response.ok) {
        const message = await responseError(response, "No se pudo consultar la vista previa.");
        throw new Error(message);
      }
      const result = await response.json();
      if (!archiveGenerationCurrent(generation) || archiveView.previewRequest !== controller) return null;
      if (!validPreview(result)) {
        archiveView.preview = null;
        setStatus(id("archive-status"), "La respuesta de vista previa no cumple el contrato. No se habilitó la confirmación.", true);
        return null;
      }
      const wasUncertain = archiveView.archivePostUncertain;
      archiveView.preview = result;
      renderArchivePreview(result);
      setStatus(id("archive-status"), wasUncertain
        ? "Se volvió a consultar el estado del servidor; no se repitió la confirmación anterior. Revisa esta nueva vista previa antes de actuar."
        : result.canArchive && result.eligibleCount > 0
          ? "Vista previa lista. Aún no se ha archivado nada; se requiere la confirmación explícita de abajo."
          : archiveBlockLabels[result.blockReason] || result.blockReason || "No hay intentos terminados elegibles para archivar.",
        !result.canArchive && Boolean(result.blockReason && result.blockReason !== "NoCompletedAttempts"));
      return result;
    } catch (error) {
      if (error.name !== "AbortError" && archiveView.previewRequest === controller) {
        archiveView.preview = null;
        id("archive-preview").hidden = true;
        setStatus(id("archive-status"), `No se pudo verificar la vista previa. No se archivó nada. ${error.message}`, true);
      }
      return null;
    } finally {
      if (archiveView.previewRequest === controller) {
        archiveView.previewRequest = null;
        archiveView.previewBusy = false;
      }
    }
  }
  function validateArchiveList(result) {
    return result && Array.isArray(result.items) && typeof result.snapshot === "string" && result.snapshot.length > 0
      && isCount(result.total) && isCount(result.offset) && isCount(result.limit)
      && typeof result.hasMore === "boolean" && result.items.every(item => item && isHash(item.archiveId)
        && isHash(item.sha256) && isHash(item.sourceJournalSha256) && typeof item.archivedUtc === "string"
        && isCount(item.recordCount) && isCount(item.bytes));
  }
  function renderArchiveList(result) {
    const container = id("archives-list");
    container.replaceChildren();
    for (const item of result.items) {
      const card = text("article", undefined, "operations-audit-archive-card panel");
      const heading = text("h5", `Archivo ${displayId(item.archiveId)}`);
      card.append(heading);
      const details = document.createElement("dl");
      details.className = "operations-audit-archive-details";
      detail(details, "Archivado", displayDate(item.archivedUtc));
      detail(details, "Intentos terminados", new Intl.NumberFormat("es-MX").format(item.recordCount));
      detail(details, "Tamaño", formatBytes(item.bytes));
      detail(details, "SHA-256 del archivo", shortHash(item.sha256), true);
      detail(details, "SHA-256 del diario de origen", shortHash(item.sourceJournalSha256), true);
      card.append(details);
      const open = text("button", archiveView.selectedArchiveId === item.archiveId ? "Archivo consultado" : "Consultar registros");
      open.type = "button";
      open.className = "secondary";
      open.disabled = archiveView.selectedArchiveId === item.archiveId;
      open.addEventListener("click", () => selectArchive(item.archiveId));
      card.append(open);
      container.append(card);
    }
    id("archives-page").textContent = result.total === 0 ? "0 archivos" : `${result.offset + 1}-${result.offset + result.items.length} de ${result.total}`;
    id("archives-prev").disabled = result.offset <= 0;
    id("archives-next").disabled = !result.hasMore;
    id("archives-pagination").hidden = false;
    if (archiveView.selectedArchiveId) {
      const selected = result.items.find(item => item.archiveId === archiveView.selectedArchiveId);
      id("archive-selection").textContent = `Consultando registros del archivo ${displayId(archiveView.selectedArchiveId)}${selected ? ` (SHA-256 ${shortHash(selected.sha256)})` : ""}. El filtro de origen está limitado a lecturas remotas.`;
    } else {
      id("archive-selection").textContent = id("source").value === "remote-read"
        ? "Consultando el diario activo de lecturas remotas."
        : "No hay un archivo sellado seleccionado; el listado principal sigue los filtros de Auditoría.";
    }
  }
  async function loadArchiveList(reset = false) {
    if (!document.getElementById("operations-audit-archive")) return null;
    if (reset) {
      archiveView.listOffset = 0;
      archiveView.listSnapshot = null;
    }
    archiveView.listRequest?.abort();
    const controller = new AbortController();
    archiveView.listRequest = controller;
    const generation = archiveView.generation;
    archiveView.listBusy = true;
    const query = new URLSearchParams({ offset: String(archiveView.listOffset), limit: String(pageSize) });
    if (archiveView.listSnapshot) query.set("snapshot", archiveView.listSnapshot);
    setStatus(id("archives-status"), "Cargando archivos sellados.");
    try {
      const response = await fetch("/api/remote-database/audit/archives?" + query, {
        headers: { Accept: "application/json" }, signal: controller.signal
      });
      if (!archiveGenerationCurrent(generation) || archiveView.listRequest !== controller) return null;
      if (response.status === 409) {
        archiveView.listSnapshot = null;
        archiveView.listOffset = 0;
        archiveView.archives = [];
        id("archives-list").replaceChildren();
        id("archives-pagination").hidden = true;
        setStatus(id("archives-status"), "El índice de archivos cambió durante la paginación. Recarga para consultar una sola versión.", true);
        return null;
      }
      if (response.status === 503) {
        const message = await responseError(response, "El índice de archivos no está disponible.");
        archiveView.archives = [];
        id("archives-list").replaceChildren();
        id("archives-pagination").hidden = true;
        setStatus(id("archives-status"), `No se muestran archivos anteriores como actuales. ${message}`, true);
        return null;
      }
      if (!response.ok) throw new Error(await responseError(response, "No se pudo consultar el índice de archivos."));
      const result = await response.json();
      if (!archiveGenerationCurrent(generation) || archiveView.listRequest !== controller) return null;
      if (!validateArchiveList(result) || result.offset !== archiveView.listOffset
          || (archiveView.listSnapshot && result.snapshot !== archiveView.listSnapshot)) {
        archiveView.archives = [];
        id("archives-list").replaceChildren();
        id("archives-pagination").hidden = true;
        setStatus(id("archives-status"), "El índice de archivos no coincide con la página e instantánea solicitadas. Recarga antes de seleccionar un archivo.", true);
        return null;
      }
      archiveView.listSnapshot = result.snapshot;
      archiveView.listTotal = result.total;
      archiveView.listHasMore = result.hasMore;
      archiveView.archives = result.items;
      renderArchiveList(result);
      setStatus(id("archives-status"), result.total ? "Archivos sellados cargados." : "Todavía no hay archivos sellados.");
      return result;
    } catch (error) {
      if (error.name !== "AbortError" && archiveView.listRequest === controller) {
        archiveView.archives = [];
        id("archives-list").replaceChildren();
        id("archives-pagination").hidden = true;
        setStatus(id("archives-status"), `No se pudo consultar el historial. No se muestran datos anteriores como actuales. ${error.message}`, true);
      }
      return null;
    } finally {
      if (archiveView.listRequest === controller) {
        archiveView.listRequest = null;
        archiveView.listBusy = false;
      }
    }
  }
  function selectArchive(archiveIdValue) {
    if (!isHash(archiveIdValue)) {
      setStatus(id("archives-status"), "El identificador del archivo no cumple el formato permitido.", true);
      return;
    }
    archiveView.selectedArchiveId = archiveIdValue;
    id("source").value = "remote-read";
    view.snapshot = null;
    view.offset = 0;
    renderArchiveList({ items: archiveView.archives, total: archiveView.listTotal, offset: archiveView.listOffset, hasMore: archiveView.listHasMore });
    void loadOperationsAudit(true);
  }
  function selectActiveJournal() {
    archiveView.selectedArchiveId = null;
    id("source").value = "remote-read";
    view.snapshot = null;
    view.offset = 0;
    renderArchiveList({ items: archiveView.archives, total: archiveView.listTotal, offset: archiveView.listOffset, hasMore: archiveView.listHasMore });
    void loadOperationsAudit(true);
  }
  function clearArchiveSelectionForOtherSource() {
    archiveView.selectedArchiveId = null;
    view.snapshot = null;
    view.offset = 0;
    renderArchiveList({ items: archiveView.archives, total: archiveView.listTotal, offset: archiveView.listOffset, hasMore: archiveView.listHasMore });
    void loadOperationsAudit(true);
  }
  function validRecoveryStatus(value) {
    return value && typeof value === "object" && typeof value.required === "boolean"
      && typeof value.canResume === "boolean" && typeof value.legacyPending === "boolean"
      && (value.transactionId === null || typeof value.transactionId === "string")
      && (value.phase === null || typeof value.phase === "string")
      && (value.archiveId === null || isHash(value.archiveId))
      && (value.sourceJournalSha256 === null || isHash(value.sourceJournalSha256))
      && (value.archiveSha256 === null || isHash(value.archiveSha256))
      && (value.expectedActiveSha256 === null || isHash(value.expectedActiveSha256))
      && (value.currentJournalSha256 === null || isHash(value.currentJournalSha256))
      && (value.blockReason === null || typeof value.blockReason === "string")
      && Array.isArray(value.orphanArchiveIds) && value.orphanArchiveIds.every(isOrphanId);
  }
  function renderRecoveryStatus(result) {
    const detailsBox = id("recovery-details");
    const fields = id("recovery-fields");
    fields.replaceChildren();
    const button = id("recovery-confirm");
    const hasRecoveryInfo = result.required || result.legacyPending || result.orphanArchiveIds.length > 0;
    detailsBox.hidden = !hasRecoveryInfo;
    detail(fields, "Estado", recoveryPhaseLabels[result.phase] || result.phase
      || (result.legacyPending ? "Pendiente heredado sin transacción" : result.required ? "Requiere recuperación" : "Sin recuperación requerida"));
    if (result.transactionId) detail(fields, "Transacción", result.transactionId);
    if (result.archiveId) detail(fields, "Archivo", displayId(result.archiveId));
    if (result.sourceJournalSha256) detail(fields, "SHA-256 del diario de origen", shortHash(result.sourceJournalSha256), true);
    if (result.archiveSha256) detail(fields, "SHA-256 del archivo", shortHash(result.archiveSha256), true);
    if (result.expectedActiveSha256) detail(fields, "SHA-256 activo esperado", shortHash(result.expectedActiveSha256), true);
    if (result.currentJournalSha256) detail(fields, "SHA-256 activo actual", shortHash(result.currentJournalSha256), true);
    if (result.orphanArchiveIds.length) {
      const orphanLabels = result.orphanArchiveIds.map(value => value === "unknown-file" ? "Elemento desconocido (sin ruta)"
        : value === "directory-limit" ? "Límite de elementos del directorio" : displayId(value));
      detail(fields, "Archivos huérfanos (solo IDs opacos)", orphanLabels.join(", "));
    }
    const canResume = result.required && result.canResume && !result.legacyPending
      && isHash(result.transactionId)
      && isHash(result.sourceJournalSha256) && isHash(result.archiveSha256) && isHash(result.expectedActiveSha256);
    button.disabled = !canResume || archiveView.recoveryPostBusy;
    const why = result.legacyPending
      ? "Hay un marcador .pending heredado sin transacción verificable. Se conserva y no se ofrece recuperación automática."
      : result.blockReason || (result.orphanArchiveIds.length ? "Hay archivos huérfanos; no se puede declarar resuelta la transacción." : "");
    id("recovery-warning").textContent = why;
    return canResume;
  }
  async function loadRecoveryStatus(quiet = false) {
    if (!document.getElementById("operations-audit-archive")) return null;
    archiveView.recoveryRequest?.abort();
    const controller = new AbortController();
    archiveView.recoveryRequest = controller;
    const generation = archiveView.generation;
    archiveView.recoveryBusy = true;
    if (!quiet) setStatus(id("recovery-status"), "Comprobando si hay una transacción que pueda reanudarse.");
    try {
      const response = await fetch("/api/remote-database/audit/archive/recovery", {
        headers: { Accept: "application/json" }, signal: controller.signal
      });
      if (!archiveGenerationCurrent(generation) || archiveView.recoveryRequest !== controller) return null;
      if (response.status === 503) {
        const message = await responseError(response, "El estado de la transacción no está disponible.");
        archiveView.recovery = null;
        id("recovery-details").hidden = true;
        id("recovery-confirm").disabled = true;
        setStatus(id("recovery-status"), `No puede confirmarse el estado. No se ofrece recuperación. ${message}`, true);
        return null;
      }
      if (!response.ok) throw new Error(await responseError(response, "No se pudo comprobar el estado de recuperación."));
      const result = await response.json();
      if (!archiveGenerationCurrent(generation) || archiveView.recoveryRequest !== controller) return null;
      if (!validRecoveryStatus(result)) {
        archiveView.recovery = null;
        id("recovery-details").hidden = true;
        id("recovery-confirm").disabled = true;
        setStatus(id("recovery-status"), "La respuesta de recuperación no cumple el contrato. No se habilitó ninguna acción.", true);
        return null;
      }
      archiveView.recovery = result;
      const canResume = renderRecoveryStatus(result);
      if (!quiet) {
        if (result.legacyPending) setStatus(id("recovery-status"), "Se detectó un .pending heredado sin marcador de transacción. Se conserva sin repararlo.", true);
        else if (result.required && canResume) setStatus(id("recovery-status"), "Vista previa de transacción válida. Confirma explícitamente abajo para reanudarla.");
        else if (result.required) setStatus(id("recovery-status"), result.blockReason || "La transacción requiere atención, pero no puede reanudarse de forma segura.", true);
        else if (result.orphanArchiveIds.length) setStatus(id("recovery-status"), "Hay archivos huérfanos. No se consideran recuperados ni se modificarán automáticamente.", true);
        else setStatus(id("recovery-status"), "No hay una transacción que requiera recuperación.");
      }
      return result;
    } catch (error) {
      if (error.name !== "AbortError" && archiveView.recoveryRequest === controller) {
        archiveView.recovery = null;
        id("recovery-details").hidden = true;
        id("recovery-confirm").disabled = true;
        setStatus(id("recovery-status"), `No se pudo comprobar la recuperación. No se ofrece una acción sin estado verificado. ${error.message}`, true);
      }
      return null;
    } finally {
      if (archiveView.recoveryRequest === controller) {
        archiveView.recoveryRequest = null;
        archiveView.recoveryBusy = false;
      }
    }
  }
  async function confirmArchive() {
    const preview = archiveView.preview;
    if (!preview || !validPreview(preview) || !preview.canArchive || preview.eligibleCount < 1 || archiveView.archivePostBusy) return;
    archiveView.archivePostBusy = true;
    id("archive-confirm").disabled = true;
    id("archive-refresh").disabled = true;
    setStatus(id("archive-status"), `Archivando ${preview.eligibleCount} intentos terminados. Los pendientes permanecen activos.`);
    try {
      const response = await fetch("/api/remote-database/audit/archive/confirm", {
        method: "POST", headers: { Accept: "application/json", "Content-Type": "application/json" },
        body: JSON.stringify({ previewId: preview.previewId, activeSha256: preview.activeSha256, archiveIndexSha256: preview.archiveIndexSha256 })
      });
      if (response.status === 409 || response.status === 503) {
        archiveView.archivePostUncertain = true;
        archiveView.uncertainArchiveSourceSha256 = preview.activeSha256;
        archiveView.uncertainArchiveCount = preview.eligibleCount;
        archiveView.preview = null;
        id("archive-preview").hidden = true;
        const message = await responseError(response, "El servidor no confirmó el resultado.");
        setStatus(id("archive-status"), `La respuesta HTTP ${response.status} no permite inferir si el cambio se completó. No se repetirá el POST; se volverán a consultar la vista previa, el índice y la transacción. ${message}`, true);
        await refreshArchiveModule();
        return;
      }
      if (!response.ok) {
        const message = await responseError(response, "No se pudo confirmar el archivo.");
        if (response.status >= 500) {
          archiveView.archivePostUncertain = true;
          archiveView.uncertainArchiveSourceSha256 = preview.activeSha256;
          archiveView.uncertainArchiveCount = preview.eligibleCount;
          archiveView.preview = null;
          id("archive-preview").hidden = true;
          setStatus(id("archive-status"), `El servidor devolvió un error y no se puede asumir el resultado. No se repetirá el POST; primero se consultará el estado durable. ${message}`, true);
          await refreshArchiveModule();
        } else {
          setStatus(id("archive-status"), `El archivado no fue confirmado. ${message}`, true);
          void refreshArchiveModule();
        }
        return;
      }
      const receipt = await response.json();
      const validReceipt = receipt && typeof receipt === "object" && isHash(receipt.archiveId)
        && isHash(receipt.archiveSha256) && receipt.sourceJournalSha256 === preview.activeSha256
        && isCount(receipt.recordCount) && receipt.recordCount === preview.eligibleCount
        && isCount(receipt.archiveBytes) && typeof receipt.archivedUtc === "string"
        && isHash(receipt.activeSha256) && isCount(receipt.pendingRemaining);
      if (!validReceipt) {
        archiveView.archivePostUncertain = true;
        archiveView.uncertainArchiveSourceSha256 = preview.activeSha256;
        archiveView.uncertainArchiveCount = preview.eligibleCount;
        archiveView.preview = null;
        id("archive-preview").hidden = true;
        setStatus(id("archive-status"), "El servidor respondió, pero el recibo no coincide con la vista previa. No se volverá a enviar automáticamente; se consultará el estado durable.", true);
        await refreshArchiveModule();
        return;
      }
      archiveView.preview = null;
      archiveView.archivePostUncertain = false;
      archiveView.uncertainArchiveSourceSha256 = null;
      archiveView.uncertainArchiveCount = null;
      id("archive-preview").hidden = true;
      setStatus(id("archive-status"), `Archivo sellado y confirmado: ${receipt.recordCount} intento(s), ${formatBytes(receipt.archiveBytes)}, ID ${displayId(receipt.archiveId)}. ${receipt.pendingRemaining} intento(s) pendiente(s) siguen activos.`, false);
      await refreshArchiveModule();
      setStatus(id("archive-status"), `Archivo sellado y confirmado: ${receipt.recordCount} intento(s), ${formatBytes(receipt.archiveBytes)}, ID ${displayId(receipt.archiveId)}. ${receipt.pendingRemaining} intento(s) pendiente(s) siguen activos.`, false);
      return;
    } catch (error) {
      archiveView.archivePostUncertain = true;
      archiveView.uncertainArchiveSourceSha256 = preview.activeSha256;
      archiveView.uncertainArchiveCount = preview.eligibleCount;
      archiveView.preview = null;
      id("archive-preview").hidden = true;
      setStatus(id("archive-status"), `La respuesta del archivado es incierta. No se repetirá el POST; primero se consultará el estado y el historial del servidor. ${error.message}`, true);
      await refreshArchiveModule();
    } finally {
      archiveView.archivePostBusy = false;
      id("archive-refresh").disabled = false;
      if (archiveView.preview) renderArchivePreview(archiveView.preview);
    }
  }
  async function confirmRecovery() {
    const status = archiveView.recovery;
    if (!status || !status.required || !status.canResume || status.legacyPending || archiveView.recoveryPostBusy) return;
    const body = {
      transactionId: status.transactionId,
      sourceJournalSha256: status.sourceJournalSha256,
      archiveSha256: status.archiveSha256,
      expectedActiveSha256: status.expectedActiveSha256
    };
    if (!body.transactionId || !isHash(body.sourceJournalSha256) || !isHash(body.archiveSha256) || !isHash(body.expectedActiveSha256)) return;
    archiveView.recoveryPostBusy = true;
    archiveView.recoveryPostUncertain = false;
    archiveView.uncertainRecoveryTransactionId = body.transactionId;
    id("recovery-confirm").disabled = true;
    id("recovery-refresh").disabled = true;
    setStatus(id("recovery-status"), "Enviando la solicitud explícita de recuperación. Se verificará el estado durable antes de informar el resultado.");
    let receipt = null;
    try {
      const response = await fetch("/api/remote-database/audit/archive/recovery/confirm", {
        method: "POST", headers: { Accept: "application/json", "Content-Type": "application/json" }, body: JSON.stringify(body)
      });
      if (response.status === 409 || response.status === 503) {
        archiveView.recoveryPostUncertain = true;
        const message = await responseError(response, "El servidor no confirmó el resultado.");
        setStatus(id("recovery-status"), `La respuesta HTTP ${response.status} no permite inferir si la transacción se completó. No se repetirá el POST; se consultará el estado durable. ${message}`, true);
        const refreshed = await loadRecoveryStatus(true);
        setRecoveryUncertainMessage(refreshed, body.transactionId);
        return;
      }
      if (!response.ok) {
        const message = await responseError(response, "No se pudo confirmar la recuperación.");
        if (response.status >= 500) {
          archiveView.recoveryPostUncertain = true;
          setStatus(id("recovery-status"), `El servidor devolvió un error y no se puede asumir el resultado. No se repetirá el POST; primero se consultará el estado durable. ${message}`, true);
          const refreshed = await loadRecoveryStatus(true);
          setRecoveryUncertainMessage(refreshed, body.transactionId);
        } else {
          setStatus(id("recovery-status"), `La recuperación no fue confirmada. ${message}`, true);
          await loadRecoveryStatus();
        }
        return;
      }
      receipt = await response.json();
      const validReceipt = receipt && typeof receipt === "object" && receipt.recovered === true
        && receipt.archiveId === status.archiveId && receipt.archiveSha256 === status.archiveSha256
        && receipt.sourceJournalSha256 === status.sourceJournalSha256
        && isHash(receipt.activeSha256) && isCount(receipt.recordCount) && isCount(receipt.pendingRemaining);
      if (!validReceipt) {
        archiveView.recoveryPostUncertain = true;
        setStatus(id("recovery-status"), "La respuesta no contiene un recibo de recuperación válido. Se consultará el estado sin repetir la solicitud.", true);
        const refreshed = await loadRecoveryStatus(true);
        setRecoveryUncertainMessage(refreshed, body.transactionId);
        return;
      }
      const refreshed = await loadRecoveryStatus(true);
      if (refreshed && refreshed.required === false && refreshed.legacyPending === false) {
        archiveView.recoveryPostUncertain = false;
        const orphanNote = refreshed.orphanArchiveIds.length
          ? ` Quedan ${refreshed.orphanArchiveIds.length} archivo(s) huérfano(s) sin resolver; se conservan.` : "";
        setStatus(id("recovery-status"), `Recuperación confirmada por recibo durable para la transacción ${body.transactionId}. El estado actualizado ya no requiere recuperación; ${receipt.pendingRemaining} intento(s) pendiente(s) siguen activos.${orphanNote}`, false);
      } else {
        archiveView.recoveryPostUncertain = true;
        setStatus(id("recovery-status"), "Se recibió un recibo, pero el estado durable aún no confirma que la transacción dejó de requerir recuperación. No se reenviará automáticamente.", true);
      }
    } catch (error) {
      archiveView.recoveryPostUncertain = true;
      setStatus(id("recovery-status"), `La respuesta de recuperación es incierta. No se repetirá el POST; primero se consultará el estado durable. ${error.message}`, true);
      const refreshed = await loadRecoveryStatus(true);
      setRecoveryUncertainMessage(refreshed, body.transactionId);
    } finally {
      archiveView.recoveryPostBusy = false;
      id("recovery-refresh").disabled = false;
      if (archiveView.recovery) renderRecoveryStatus(archiveView.recovery);
    }
  }
  function setRecoveryUncertainMessage(status, attemptedTransactionId) {
    if (status && status.required === false && status.legacyPending === false) {
      archiveView.recoveryPostUncertain = false;
      setStatus(id("recovery-status"), `El estado durable ya no requiere recuperación para el intento ${attemptedTransactionId}. El POST no se reenvió; revisa el diario activo.`, false);
    } else if (status && status.required && status.transactionId === attemptedTransactionId && status.canResume) {
      setStatus(id("recovery-status"), `La transacción ${attemptedTransactionId} sigue marcada como reanudable. No se reintentó automáticamente; revisa la vista previa antes de una nueva confirmación.`, true);
    } else {
      setStatus(id("recovery-status"), "No fue posible confirmar el resultado de la recuperación. El estado permanece visible y no se repetirá la solicitud automáticamente.", true);
    }
  }
  async function refreshArchiveModule() {
    if (archiveView.moduleRefreshBusy) return;
    archiveView.moduleRefreshBusy = true;
    const generation = archiveView.generation;
    id("archive-refresh").disabled = true;
    id("recovery-refresh").disabled = true;
    try {
      const [preview, archives, recovery] = await Promise.all([
        loadArchivePreview(), loadArchiveList(true), loadRecoveryStatus(true)
      ]);
      if (archiveView.archivePostUncertain && preview && archives && recovery && recovery.required === false
          && recovery.legacyPending === false && recovery.orphanArchiveIds.length === 0) {
        const match = archives.items.find(item => item.sourceJournalSha256 === archiveView.uncertainArchiveSourceSha256
          && item.recordCount === archiveView.uncertainArchiveCount);
        if (match) {
          archiveView.archivePostUncertain = false;
          setStatus(id("archive-status"), `Se encontró en el índice durable el archivo ${displayId(match.archiveId)} con el hash de origen y la cantidad previstos. No se repitió el POST.`, false);
        } else {
          setStatus(id("archive-status"), "Estado, vista previa e índice recargados. No se repitió el POST; si aún hay intentos elegibles, revisa la nueva vista previa y vuelve a confirmar explícitamente.", true);
        }
        archiveView.archivePostUncertain = false;
      }
      if (archiveView.recoveryPostUncertain) setRecoveryUncertainMessage(recovery, archiveView.uncertainRecoveryTransactionId || "");
    } finally {
      if (archiveView.generation !== generation) return;
      archiveView.moduleRefreshBusy = false;
      id("archive-refresh").disabled = archiveView.archivePostBusy;
      id("recovery-refresh").disabled = archiveView.recoveryPostBusy;
      if (archiveView.preview) renderArchivePreview(archiveView.preview);
    }
  }
  async function loadOperationsAudit(reset = false) {
    if (!document.getElementById("operations-audit-section") || (view.busy && !reset)) return;
    if (reset) {
      view.request?.abort();
      view.busy = false;
      view.snapshot = null;
      view.offset = 0;
      view.changed = false;
      clearRows();
    }
    view.busy = true;
    const controller = new AbortController();
    view.request = controller;
    id("status").classList.remove("alert");
    id("status").textContent = "Cargando registros de auditoría…";
    id("reload").hidden = true;
    try {
      const response = await fetch("/api/operations-audit?" + filters(), {
        headers: { Accept: "application/json" }, signal: controller.signal
      });
      if (view.request !== controller) return;
      if (response.status === 409) {
        showRecovery("La vista de auditoría cambió durante la paginación. Recarga desde el inicio para ver una sola versión de los registros.");
        return;
      }
      if (response.status === 503) {
        showRecovery("El almacenamiento de auditoría no está disponible. No se muestran registros; vuelve a intentar cuando se recupere.");
        return;
      }
      if (!response.ok) throw new Error("No se pudo consultar la auditoría. Código " + response.status + ".");
      const result = await response.json();
      if (view.request !== controller) return;
      if (!Array.isArray(result.items) || typeof result.snapshot !== "string" || !result.snapshot) {
        showRecovery("La respuesta de auditoría no contiene una instantánea válida. Recarga para volver a consultar.");
        return;
      }
      if (view.snapshot && view.snapshot !== result.snapshot) {
        showRecovery("La instantánea de auditoría cambió. Recarga desde el inicio para evitar mezclar versiones.");
        return;
      }
      view.snapshot = result.snapshot;
      view.total = Number.isFinite(result.total) ? result.total : 0;
      view.hasMore = result.hasMore === true;
      id("results").replaceChildren();
      const rows = result.items.map(renderItem);
      id("results").append(...rows);
      const first = rows.length ? view.offset + 1 : 0;
      const last = view.offset + rows.length;
      id("page").textContent = `${first}–${last} de ${view.total}`;
      id("prev").disabled = view.offset <= 0;
      id("next").disabled = !view.hasMore;
      id("pagination").hidden = false;
      id("status").textContent = rows.length ? "Registros de auditoría cargados." : "No hay registros para estos filtros.";
      view.changed = false;
    } catch (error) {
      if (error.name !== "AbortError" && view.request === controller)
        showRecovery("No fue posible consultar el almacenamiento de auditoría. No se muestran datos anteriores como actuales. " + error.message);
    } finally {
      if (view.request === controller) {
        view.request = null;
        view.busy = false;
      }
    }
  }
  document.addEventListener("DOMContentLoaded", () => {
    id("filters").addEventListener("submit", event => {
      event.preventDefault();
      void loadOperationsAudit(true);
    });
    id("prev").addEventListener("click", () => {
      if (view.offset < pageSize || view.busy) return;
      view.offset -= pageSize;
      void loadOperationsAudit();
    });
    id("next").addEventListener("click", () => {
      if (!view.hasMore || view.busy) return;
      view.offset += pageSize;
      void loadOperationsAudit();
    });
    id("reload").addEventListener("click", () => void loadOperationsAudit(true));
    id("source").addEventListener("change", () => {
      if (archiveView.selectedArchiveId && id("source").value !== "remote-read") clearArchiveSelectionForOtherSource();
    });
    id("archive-refresh").addEventListener("click", () => void refreshArchiveModule());
    id("archive-confirm").addEventListener("click", () => void confirmArchive());
    id("archive-discard").addEventListener("click", () => {
      archiveView.preview = null;
      id("archive-preview").hidden = true;
      id("archive-confirm").disabled = true;
      setStatus(id("archive-status"), "Vista previa descartada. No se modificó el diario ni el índice.");
    });
    id("archives-reload").addEventListener("click", () => void loadArchiveList(true));
    id("archives-prev").addEventListener("click", () => {
      if (archiveView.listOffset < pageSize || archiveView.listBusy) return;
      archiveView.listOffset -= pageSize;
      void loadArchiveList();
    });
    id("archives-next").addEventListener("click", () => {
      if (!archiveView.listHasMore || archiveView.listBusy) return;
      archiveView.listOffset += pageSize;
      void loadArchiveList();
    });
    id("archive-active").addEventListener("click", selectActiveJournal);
    id("recovery-refresh").addEventListener("click", () => void loadRecoveryStatus());
    id("recovery-confirm").addEventListener("click", () => void confirmRecovery());
  }, { once: true });
  window.loadOperationsAudit = () => {
    void refreshArchiveModule();
    return loadOperationsAudit(true);
  };
  window.clearOperationsAudit = clearOperationsAudit;
})();
