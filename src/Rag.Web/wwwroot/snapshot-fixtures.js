"use strict";

let snapshotFixtureController;
let snapshotFixtureGeneration = 0;
let snapshotFixturePostPending = false;
let snapshotFixturesEnabled = false;
let snapshotFixtureTimer;
const snapshotFixturePublishedIds = new Set();
const snapshotFixtureActionMessages = new Map();

function clearSnapshotFixtures() {
  snapshotFixtureGeneration++;
  snapshotFixtureController?.abort();
  snapshotFixtureController = null;
  clearTimeout(snapshotFixtureTimer);
  snapshotFixtureTimer = null;
}

function snapshotFixtureLabel(status) {
  return ({ Collecting: "Recopilando", Ready: "Lista para confirmar", Running: "Publicación en curso",
    Cancelling: "Cancelación solicitada", Cancelled: "Cancelada", Failed: "Fallida", Published: "Publicada", Stale: "Vista previa vencida" })[status] ?? status ?? "Estado desconocido";
}

function snapshotFixtureOperationLink(id, label) {
  const link = element("a", label);
  link.href = "#mantenimientos?" + new URLSearchParams({ tipo: "documentos", snapshot: id });
  return link;
}

async function loadSnapshotFixtures(params = navigationRoute().params) {
  clearSnapshotFixtures();
  const area = byId("snapshot-fixtures");
  if (params.get("vista") === "acceso") {
    area.hidden = true;
    return;
  }
  if (!snapshotFixturesEnabled) area.hidden = true;
  const selectedId = params.get("snapshot");
  const generation = snapshotFixtureGeneration;
  const controller = new AbortController();
  snapshotFixtureController = controller;
  area.replaceChildren(element("h2", "Snapshots ficticios"), element("p", "Leyendo operaciones guardadas…"));
  try {
    const catalog = await api("/api/snapshot-fixtures", { signal: controller.signal });
    if (controller.signal.aborted || generation !== snapshotFixtureGeneration) return;
    if (!catalog.enabled) {
      snapshotFixturesEnabled = false;
      area.hidden = true;
      area.replaceChildren(element("h2", "Snapshots ficticios"), element("p", "Esta herramienta solo está disponible en el entorno de evaluación ficticio."));
      return;
    }
    snapshotFixturesEnabled = true;
    area.hidden = false;
    renderSnapshotFixtureCatalog(catalog, selectedId, controller.signal, generation);
    if (snapshotFixtureHasActiveImport(catalog)) snapshotFixturePoll(selectedId, controller, generation);
  } catch (error) {
    if (!controller.signal.aborted && generation === snapshotFixtureGeneration) {
      area.hidden = !snapshotFixturesEnabled;
      area.replaceChildren(element("h2", "Snapshots ficticios"), element("p", error.message, "compact"));
    }
  }
}

function renderSnapshotFixtureCatalog(catalog, selectedId, signal, generation) {
  const area = byId("snapshot-fixtures");
  const source = catalog.source ?? {};
  const operations = Array.isArray(catalog.operations) ? catalog.operations : [];
  const selected = operations.find(item => item.id === selectedId);
  if (catalog.publicationId) snapshotFixtureNoticePublished(catalog.publicationId);
  for (const operation of operations) {
    if (operation.status === "Cancelled") {
      if (snapshotFixtureActionMessages.get(operation.id)?.startsWith("Cancelación solicitada"))
        snapshotFixtureActionMessages.set(operation.id, "La operación quedó cancelada.");
    }
    if (operation.status === "Failed") snapshotFixtureActionMessages.delete(operation.id);
  }
  const list = element("div", null, "review-results");
  list.append(element("h3", "Operaciones guardadas"));
  if (!operations.length) list.append(element("p", "Aún no hay snapshots ficticios."));
  else list.append(...operations.map(item => {
    const row = element("p");
    row.append(snapshotFixtureOperationLink(item.id, `${item.revision} · ${snapshotFixtureLabel(item.status)} · ${item.processedPages ?? 0}/${item.totalPages ?? 0} páginas`));
    return row;
  }));
  const detail = selected ? snapshotFixtureDetail(selected, catalog, signal, generation) : snapshotFixtureCreate(catalog, signal, generation);
  area.replaceChildren(element("h2", "Snapshots ficticios"), element("p", `Fuente de prueba: ${source.label ?? source.id ?? "sin identificar"}. Solo usa datos ficticios.`), list, detail);
}

function snapshotFixtureHasActiveImport(catalog) {
  return (catalog.operations ?? []).some(operation => ["Running", "Cancelling"].includes(operation.status));
}

async function snapshotFixturePoll(selectedId, controller, generation) {
  if (controller.signal.aborted || generation !== snapshotFixtureGeneration) return;
  snapshotFixtureTimer = setTimeout(async () => {
    if (snapshotFixturePostPending) { snapshotFixturePoll(selectedId, controller, generation); return; }
    try {
      const catalog = await api("/api/snapshot-fixtures", { signal: controller.signal });
      if (controller.signal.aborted || generation !== snapshotFixtureGeneration) return;
      if (!catalog.enabled) {
        snapshotFixturesEnabled = false;
        byId("snapshot-fixtures").hidden = true;
        return;
      }
      renderSnapshotFixtureCatalog(catalog, selectedId, controller.signal, generation);
      if (snapshotFixtureHasActiveImport(catalog)) snapshotFixturePoll(selectedId, controller, generation);
    } catch (error) {
      if (!controller.signal.aborted && generation === snapshotFixtureGeneration) {
        const area = byId("snapshot-fixtures");
        area.hidden = !snapshotFixturesEnabled;
        const notice = element("p", error.message, "compact");
        notice.setAttribute("role", "status");
        area.append(notice);
        snapshotFixturePoll(selectedId, controller, generation);
      }
    }
  }, 1200);
}

function snapshotFixtureNoticePublished(publishedId) {
  if (snapshotFixturePublishedIds.has(publishedId)) return;
  snapshotFixturePublishedIds.add(publishedId);
  void refresh();
}

function snapshotFixtureCreate(catalog, signal, generation) {
  const panel = element("section", null, "review-results");
  panel.append(element("h3", "Preparar vista previa"), element("p", `Publicación de referencia: ${catalog.publicationId ?? "sin publicación"}.`),
    element("p", "Elige una revisión ficticia. La vista previa reúne sus cambios antes de publicar."));
  const status = element("p", "", "compact");
  status.setAttribute("role", "status");
  for (const [revision, label] of [["g1", "Previsualizar revisión G1"], ["g2", "Previsualizar revisión G2"]]) {
    panel.append(codeButton(label, async event => {
      if (snapshotFixturePostPending) return;
      await snapshotFixturePost("/api/snapshot-fixtures/preview", { revision, requestId: crypto.randomUUID() }, status, signal, generation,
        operation => { location.hash = snapshotFixtureOperationLink(operation.id, "").getAttribute("href"); });
    }));
  }
  panel.append(status);
  return panel;
}

function snapshotFixtureDetail(operation, catalog, signal, generation) {
  const panel = element("section", null, "review-results");
  const status = element("p", snapshotFixtureActionMessages.get(operation.id) ?? operation.message ?? "", "compact");
  status.setAttribute("role", "status");
  panel.append(element("h3", `Revisión ${operation.revision} · ${snapshotFixtureLabel(operation.status)}`),
    element("p", `Páginas procesadas: ${operation.processedPages ?? 0} de ${operation.totalPages ?? 0}.`),
    element("p", `Publicación base: ${operation.basePublicationId ?? "sin publicación"}.`));
  if (operation.message) panel.append(element("p", operation.message, "compact"));
  if (Array.isArray(operation.changes) && operation.changes.length) {
    panel.append(element("h4", "Cambios de la vista previa"), codeTable(["Identificador", "Elemento", "Acción", "Acceso"], operation.changes.map(change =>
      [change.externalId, change.label, change.action, change.access]), "Sin cambios registrados."));
  } else if (["Collecting", "Running", "Cancelling"].includes(operation.status)) {
    panel.append(element("p", "La revisión aún no tiene una vista previa completa."));
  }
  const actions = element("div", null, "snapshot-fixture-actions");
  const act = (label, endpoint, body, after) => actions.append(codeButton(label, async () => {
    if (snapshotFixturePostPending) return;
    await snapshotFixturePost(`/api/snapshot-fixtures/${encodeURIComponent(operation.id)}/${endpoint}`, body, status, signal, generation, after,
      operation.id);
  }));
  if (operation.status === "Collecting") act("Procesar página 2 y actualizar vista previa", "advance", {}, next => { if (next) void loadSnapshotFixtures(new URLSearchParams({ snapshot: next.id })); });
  if (operation.status === "Ready") act("Confirmar publicación", "confirm", { previewSha256: operation.previewSha256 }, next => { if (next) void loadSnapshotFixtures(new URLSearchParams({ snapshot: next.id })); });
  if (["Collecting", "Ready", "Running"].includes(operation.status)) act("Solicitar cancelación", "cancel", {}, next => {
    if (!next) return;
    status.textContent = next.status === "Cancelled" ? "La operación quedó cancelada." : "Cancelación solicitada. La operación aún no está confirmada como cancelada.";
    void loadSnapshotFixtures(new URLSearchParams({ snapshot: next.id }));
  });
  if (["Cancelled", "Failed", "Stale"].includes(operation.status)) act("Reanudar operación", "resume", {}, next => { if (next) void loadSnapshotFixtures(new URLSearchParams({ snapshot: next.id })); });
  if (operation.status === "Published") {
    panel.append(element("p", `Publicación confirmada: ${operation.publishedId ?? "identificador no disponible"}.`), snapshotFixtureConsultaLink(catalog.publicationId));
  }
  if (actions.childElementCount) panel.append(actions);
  const back = element("a", "Volver a las revisiones ficticias");
  back.href = "#mantenimientos?tipo=documentos";
  panel.append(back);
  panel.append(status);
  return panel;
}

function snapshotFixtureConsultaLink(publishedId) {
  const link = element("a", "Abrir Consulta");
  link.href = "#consulta";
  if (publishedId) link.dataset.publishedId = publishedId;
  link.addEventListener("click", () => { if (link.dataset.publishedId) snapshotFixtureNoticePublished(link.dataset.publishedId); });
  return link;
}

async function snapshotFixturePost(path, body, status, signal, generation, onSuccess, operationId) {
  if (snapshotFixturePostPending) return;
  snapshotFixturePostPending = true;
  status.textContent = "Guardando la solicitud…";
  try {
    const operation = await api(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    if (signal.aborted || generation !== snapshotFixtureGeneration) return;
    const message = operation.status === "Cancelling"
      ? "Cancelación solicitada. La operación aún no está confirmada como cancelada."
      : operation.status === "Cancelled" ? "La operación quedó cancelada."
        : operation.message ?? `Estado: ${snapshotFixtureLabel(operation.status)}.`;
    snapshotFixtureActionMessages.set(operation.id, message);
    status.textContent = message;
    onSuccess?.(operation);
  } catch (error) {
    if (!signal.aborted && generation === snapshotFixtureGeneration) {
      status.textContent = error.message;
      if (operationId) {
        snapshotFixtureActionMessages.set(operationId, error.message);
        void loadSnapshotFixtures(new URLSearchParams({ snapshot: operationId }));
      }
    }
  } finally { snapshotFixturePostPending = false; }
}
