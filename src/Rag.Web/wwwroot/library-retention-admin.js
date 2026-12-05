"use strict";
async function renderLibraryRetentionAdmin(root) {
  const element = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
  const panel = element("section"); panel.id = "library-version-retention";
  const heading = element("h3", "Retención de versiones de biblioteca"); heading.tabIndex = -1;
  const label = element("label", "Objetivo de versiones publicadas recientes por recurso (1–20, incluida la activa): ");
  const keep = element("input"); keep.type = "number"; keep.min = "1"; keep.max = "20"; keep.value = "1"; label.append(keep);
  const review = element("button", "Revisar retención"); review.type = "button";
  const status = element("p", "Sólo simulación. No se eliminarán versiones, originales, figuras ni respaldos.");
  status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
  const detail = element("div");
  panel.append(heading, label, review, status, detail); root.append(panel);
  renderLibraryRetentionIndexAction(root, keep);
  renderLibraryCompactionPreview(root);
  renderLibraryGenerationAdmin(root);
  renderLibraryGenerationReview(root);
  renderLibraryGenerationReferences(root);
  renderLibraryGenerationBatch(root);
  let busy = false;
  review.addEventListener("click", async () => {
    if (busy) return;
    const value = Number(keep.value);
    detail.replaceChildren();
    if (!Number.isInteger(value) || value < 1 || value > 20) { status.textContent = "Elige entre 1 y 20 versiones."; return; }
    busy = true; review.setAttribute("aria-disabled", "true"); keep.readOnly = true; status.textContent = "Revisando referencias sin modificar la biblioteca.";
    try {
      const configured = await fetch("/api/library-migration", { cache: "no-store" });
      if (!configured.ok) throw new Error("No se puede revisar la biblioteca con este acceso.");
      const state = await configured.json();
      if (!state.configured || !state.writable) throw new Error("El operador debe habilitar mantenimiento para revisar esta biblioteca.");
      const response = await fetch("/api/library-retention/preview", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ library: state.status.library, keepHistoricalVersions: value }) });
      if (!response.ok) throw new Error("No se pudo verificar la vista previa. Actualiza e intenta de nuevo; no se retiró nada.");
      const plan = await response.json();
      status.textContent = `Biblioteca ${plan.library} · revisión ${plan.stateRevision}. Se conservarían ${plan.totalVersions ?? "las versiones no verificadas"}; se retirarían ${plan.wouldRemove}. Espacio a liberar: 0 bytes. Sólo simulación.`;
      detail.append(element("p", `Publicación ${plan.publication ?? "no disponible"}. Inventario ${plan.inventoryComplete ? "completo" : "parcial o no verificado"}: ${plan.versions.length} versiones mostradas. Punto de recuperación: ${({ VerifiedRetained: "verificado y conservado", UnverifiedRetained: "no verificado; conservar", Unregistered: "sin registro; no se asume ausencia de respaldos" })[plan.recoveryPoint] ?? "no clasificado; conservar"}.`));
      for (const message of [...plan.protections, ...plan.warnings]) detail.append(element("p", message));
      if (plan.versions.length) {
        const table = element("table"); table.className = "doc-table";
        table.append(element("caption", "Versiones conservadas y motivo; sin operación de retirada"));
        const header = element("tr"); for (const text of ["Documento / versión", "Objetivo", "Decisión y protección"]) { const th = element("th", text); th.scope = "col"; header.append(th); }
        const thead = element("thead"); thead.append(header); table.append(thead);
        const body = element("tbody");
        for (const version of plan.versions) {
          const row = element("tr"), name = element("td");
          name.append(element("p", version.path), element("p", version.version));
          const policy = element("td", version.outsidePolicy === true ? "Fuera del objetivo, protegida" : version.outsidePolicy === false ? "Dentro del objetivo" : "No clasificada; conservar");
          row.append(name, policy, element("td", "Conservar. " + version.reasons.join(" "))); body.append(row);
        }
        table.append(body); const overflow = element("div"); overflow.style.overflowX = "auto"; overflow.append(table); detail.append(overflow);
      }
    } catch (error) { detail.replaceChildren(); status.textContent = error.message; }
    finally { busy = false; review.removeAttribute("aria-disabled"); keep.readOnly = false; }
  });
}
if (typeof window !== "undefined") window.renderLibraryRetentionAdmin = renderLibraryRetentionAdmin;

function renderLibraryGenerationBatch(root) {
  const el = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
  const panel = el("section"); panel.id = "library-generation-batch";
  const load = el("button", "Revisar lote de generaciones"), verify = el("button", "Verificar plan guardado"); load.type = verify.type = "button";
  const detail = el("div"), status = el("p"); status.setAttribute("role", "status"); detail.style.overflowWrap = "anywhere";
  panel.append(el("h3", "Lote de generaciones: intención sin movimientos"), el("p", "La preparación durable se confirma localmente en una ventana offline y exige clientes compatibles. Esta pantalla sólo revisa: no mueve archivos ni permite retirar generaciones."), load, verify, status, detail); root.append(panel);
  let saved = null, busy = false; const sync = () => { load.disabled = busy; verify.disabled = busy || !saved; }; sync();
  async function review(checkSaved) {
    if (busy || checkSaved && !saved) return; busy = true; sync(); detail.replaceChildren(); status.textContent = "Revisando el lote.";
    try {
      const configured = await fetch("/api/library-migration", { cache: "no-store" }); if (!configured.ok) throw Error("Administración no disponible."); const c = await configured.json(); if (!c.configured || !c.writable) throw Error("Mantenimiento no disponible.");
      const r = await fetch("/api/library-compaction/generation/batch-plan", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ library: c.status.library, reviewId: checkSaved ? saved : null }) });
      if (!r.ok) throw Error("Plan no verificable u obsoleto; revisa de nuevo. No se movió ningún archivo."); const p = await r.json(); saved = p.id;
      detail.append(el("p", `Biblioteca ${p.library}, revisión ${p.stateRevision}. ${p.eligibleGenerations.length} elegibles; ámbito no acreditado. Protocolo requerido: ${p.requiredClientProtocol}.`));
      for (const message of p.blockers) detail.append(el("p", message));
      if (p.intent) detail.append(el("p", `Intención durable ${p.intent.operation}: preparada, bloqueada y sin movimientos. Recibo ${p.intent.receiptSha256}. Revisión preparada ${p.intent.preparedRevision}. No confirma retiro.`));
      const protections = { ParticipantCoverageUnverified: "participantes sin acreditar", ActiveGeneration: "generación activa", LastRollbackAndBackup: "última reversión y respaldo", UnclassifiedOrUnavailable: "evidencia no clasificada o no disponible", HistoricalOrCurrentEvidence: "evidencia actual o histórica", RecoveryDependency: "punto de recuperación protegido", FormatOutsideClosedScope: "formato fuera del ámbito cerrado" };
      for (const family of p.families) detail.append(el("p", `Familia ${family.generation}, formato ${family.format}, sello ${family.bindingSha256 ?? "no acreditado"}: ${family.files.length} archivos protegidos. Motivos: ${family.protections.map(reason => protections[reason] ?? "protección no clasificada").join(", ")}. Exclusión no acreditada.`));
      detail.append(el("p", `Referencias ${p.references.length}; dependencias ${p.dependencies.length}; puntos de recuperación ${p.recoveryPoints.length}. Espacio movido: ${p.movedBytes} bytes.`));
      status.textContent = "Plan de lote revisado. Retiro bloqueado.";
    } catch (e) { saved = null; detail.replaceChildren(); status.textContent = e.message; }
    finally { busy = false; sync(); }
  }
  load.addEventListener("click", () => void review(false)); verify.addEventListener("click", () => void review(true));
}

function renderLibraryCompactionPreview(root) {
  const panel = document.createElement("section"); panel.id = "library-compaction-preview";
  const heading = document.createElement("h3"); heading.textContent = "Espacio del índice SQLite";
  const button = document.createElement("button"); button.type = "button"; button.textContent = "Medir espacio SQLite";
  const detail = document.createElement("div"), status = document.createElement("p"); status.setAttribute("role", "status");
  status.textContent = "Sólo medición. La promoción por generación requiere un plan y confirmación independientes.";
  panel.append(heading, button, status, detail); root.append(panel); let busy = false;
  button.addEventListener("click", async () => {
    if (busy) return; busy = true; button.setAttribute("aria-disabled", "true"); detail.replaceChildren(); status.textContent = "Midiendo sin modificar el índice.";
    try {
      const configured = await fetch("/api/library-migration", { cache: "no-store" }); if (!configured.ok) throw new Error("Mantenimiento no disponible.");
      const state = await configured.json(); if (!state.configured || !state.writable) throw new Error("Mantenimiento no disponible.");
      const r = await fetch("/api/library-compaction/preview", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ library: state.status.library }) });
      if (!r.ok) throw new Error("No se pudo medir. No se compactó ni modificó la biblioteca."); const value = await r.json();
      const add = text => { const p = document.createElement("p"); p.textContent = text; detail.append(p); };
      if (value.metrics) { const m = value.metrics; add(`Biblioteca ${value.library}, revisión ${value.stateRevision}.`); add(`Páginas: ${m.pageCount}; reutilizables: ${m.reusablePages}; bytes por página: ${m.pageSize}.`); add(`Bytes lógicos: ${m.logicalBytes}; bytes en páginas reutilizables: ${m.reusablePageBytes}.`); add(`Bytes físicos del archivo SQLite: ${m.databaseBytes}; WAL: ${m.walBytes}; SHM: ${m.sharedMemoryBytes}.`); }
      value.warnings.forEach(add); status.textContent = "Medición lista. Espacio liberado por esta operación: 0 bytes.";
    } catch (error) { detail.replaceChildren(); status.textContent = error.message; }
    finally { busy = false; button.removeAttribute("aria-disabled"); }
  });
}

function renderLibraryGenerationReferences(root) {
  const el = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
  const panel = el("section"); panel.id = "library-generation-references";
  const load = el("button", "Revisar referencias y recuperación"), verify = el("button", "Verificar referencias guardadas"); load.type = verify.type = "button";
  const detail = el("div"), status = el("p"); status.setAttribute("role", "status");
  panel.append(el("h3", "Evidencia que protege las generaciones"), el("p", "Revisión administrada acotada. Una copia duplicada no acredita independencia ni autoriza retiro. Los datos no clasificados quedan protegidos."), load, verify, detail, status); root.append(panel);
  let saved = null, busy = false;
  const sync = () => { load.disabled = busy; verify.disabled = busy || !saved; }; sync();
  async function review(checkSaved) {
    if (busy || checkSaved && !saved) return; busy = true; sync(); detail.replaceChildren(); status.textContent = "Verificando referencias administradas.";
    try {
      const configured = await fetch("/api/library-migration", { cache: "no-store" }); if (!configured.ok) throw Error("Mantenimiento no disponible."); const c = await configured.json(); if (!c.configured || !c.writable) throw Error("Mantenimiento no disponible.");
      const r = await fetch("/api/library-compaction/generation/references", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ library: c.status.library, reviewId: checkSaved ? saved : null }) });
      if (!r.ok) throw Error("Referencias no verificadas o revisión obsoleta. Revisa de nuevo; todo se conserva.");
      const v = await r.json(); saved = v.reviewId;
      detail.append(el("p", `Revisión ${v.stateRevision}. Inventario ${v.inventoryComplete ? "acotado verificado" : "parcial; conservar lo no clasificado"}. Historia externa no acreditada. Espacio movido: ${v.movedBytes} bytes; ahorro neto: ${v.netReclaimedBytes} bytes.`));
      for (const reason of v.blockers) detail.append(el("p", reason));
      const table = el("table"); table.className = "doc-table"; table.append(el("caption", "Referencias lógicas y copias físicas observadas; todas protegidas"));
      const head = el("tr"); for (const title of ["Publicación / versión", "Evidencia", "Copias físicas", "Dependencias"]) { const cell = el("th", title); cell.scope = "col"; head.append(cell); } const thead = el("thead"); thead.append(head); table.append(thead); const body = el("tbody");
      for (const x of v.references) {
        const copies = x.physicalCopies.map(id => { const a = v.generations.find(g => g.id === id); return a ? `${a.generation ?? "original"} · ${a.kind}` : "sin clasificar"; }).join("; ");
        const access = x.currentAccess === "RecheckAtRead" ? "revalidar al abrir" : "denegado o fuera del corte", original = x.original === "ManagedOriginalVerified" ? "original administrado verificado" : "original no verificado; conservar", figures = x.figures === "VersionedReportVerified" ? "expediente de esta versión verificado" : "sin expediente PDF verificado; otras evidencias no clasificadas";
        const row = el("tr"); row.append(el("td", `${x.kind === "HistoricalPublication" ? "Histórica" : "Vigente"}: ${x.publication} / ${x.contentVersion}`), el("td", `${x.evidenceCount} citas · conjunto ${x.evidenceSetSha256 ?? "no verificado"}`), el("td", `${x.physicalCopies.length} copias; independencia no acreditada. ${copies}`), el("td", `Acceso: ${access}. ${original}. Figuras: ${figures}. Dependencias: ${x.managedDependencies.join(", ")}. Conservar.`)); for (const cell of row.children) cell.style.wordBreak = "break-word"; body.append(row);
      }
      table.append(body); const scroll = el("div"); scroll.style.overflowX = "auto"; scroll.append(table); detail.append(scroll);
      detail.append(el("p", "Dependencias administradas compartidas (identidad opaca, sin rutas ni contenido):"));
      for (const d of v.managedDependencies) detail.append(el("p", `${d.kind === "ManagedOriginal" ? "Original administrado" : "Expediente visual PDF"} · ${d.id} · SHA-256 ${d.contentSha256}. Protegida; revalidar al usar.`));
      for (const point of v.recoveryPoints) {
        const kind = point.kind === "ManagedPortablePackage" ? "Paquete portable registrado" : point.kind === "MigrationRecoveryPoint" ? "Migración previa" : point.kind === "GenerationRollbackAndBackup" ? "Reversión de generación y respaldo" : "Punto de recuperación sin clasificar", state = point.status === "RecordedDependencyProtected" ? "dependencia protegida; disponibilidad externa y autonomía no acreditadas" : point.status === "BackupBytesVerifiedRollbackNotAuthorized" ? "bytes del respaldo verificados; no autoriza revertir" : point.status === "RegisteredBackupVerifiedCurrentAccessRequired" ? "respaldo registrado verificado; exige acceso vigente al usarlo" : "no verificado; conservar";
        detail.append(el("p", `${kind} · ${point.id}: ${state}. Protege ${point.physicalCopies.length} artefactos. Comprobante SHA-256: ${point.receiptSha256 ?? "no verificado"}.`));
        if (point.kind === "ManagedPortablePackage") {
          detail.append(el("p", `Paquete SHA-256: ${point.backupSha256}. Revisión exportada: ${point.exportRevision}. No concede acceso ni permite retirar generaciones.`));
          for (const reference of point.portableReferences) detail.append(el("p", `Publicación ${reference.publication}, versión ${reference.version}: ${reference.evidenceCount} ${reference.evidenceCount === 1 ? "evidencia" : "evidencias"}, conjunto ${reference.evidenceSetSha256}; ${reference.match === "ExactProtected" ? "correspondencia exacta protegida" : "dependencia no clasificada, protegida"}.`));
          const list = el("details"), summary = el("summary", `${point.portableFiles.length} archivos necesarios en el paquete/estado`); list.append(summary);
          const fileKinds = { Index: "Índice SQLite", IndexAuxiliary: "Auxiliar SQLite (WAL/SHM/journal)", Original: "Original administrado", FigureReport: "Expediente de figuras", ManagedState: "Estado administrado", PackageMember: "Miembro del paquete" };
          for (const file of point.portableFiles) list.append(el("p", `${fileKinds[file.kind] ?? "Dependencia no clasificada"} · ${file.id}: ${file.bytes} bytes, SHA-256 ${file.sha256}.`)); detail.append(list);
        }
      }
      status.textContent = "Referencias revisadas. Todas protegidas; retiro no habilitado.";
    } catch (e) { saved = null; detail.replaceChildren(); status.textContent = e.message; }
    finally { busy = false; sync(); }
  }
  load.addEventListener("click", () => void review(false)); verify.addEventListener("click", () => void review(true));
}

function renderLibraryGenerationReview(root) {
  const el = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
  const panel = el("section"); panel.id = "library-generation-review";
  const load = el("button", "Revisar generaciones conservadas"), verify = el("button", "Verificar revisión guardada"); load.type = verify.type = "button";
  const detail = el("div"), status = el("p"); status.setAttribute("role", "status");
  panel.append(el("h3", "Generaciones conservadas y protecciones"), el("p", "Sólo revisión. No mueve ni elimina índices, WAL, respaldos, originales o figuras. Ninguna generación se declara retirable por antigüedad o por una sonda de lectores."), load, verify, detail, status); root.append(panel);
  let saved = null, busy = false; const sync = () => { load.disabled = busy; verify.disabled = busy || !saved; }; sync();
  async function review(checkSaved) {
    if (busy || checkSaved && !saved) return; busy = true; sync(); status.textContent = "Revisando el estado y archivos conservados.";
    try {
      const configured = await fetch("/api/library-migration", { cache: "no-store" }); if (!configured.ok) throw Error("Mantenimiento no disponible."); const c = await configured.json(); if (!c.configured || !c.writable) throw Error("Mantenimiento no disponible en este host.");
      const response = await fetch("/api/library-compaction/generation/review", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ library: c.status.library, reviewId: checkSaved ? saved : null }) });
      if (!response.ok) throw Error("La revisión no se pudo confirmar o quedó obsoleta. Revisa de nuevo; no se movió nada.");
      const value = await response.json(); saved = value.reviewId; detail.replaceChildren();
      detail.append(el("p", `Biblioteca ${value.library}, revisión ${value.stateRevision}. Generación activa: ${value.activeGeneration ?? "original"}. Inventario ${value.inventoryComplete ? "observado" : "parcial"}; ${value.registeredOperations} promociones en el registro durable. El registro no acredita historia completa.`));
      detail.append(el("p", `Tamaño del último candidato al crearlo: ${value.candidateBytes ?? "no disponible"} bytes. Espacio movido: ${value.movedBytes} bytes. Ahorro neto: ${value.netReclaimedBytes} bytes.`));
      for (const reason of value.blockers) detail.append(el("p", reason));
      const table = el("table"); table.className = "doc-table"; table.append(el("caption", "Artefactos conservados; ninguna autorización de retiro")); const head = el("tr");
      for (const title of ["Generación / archivo", "Clasificación", "Bytes observados", "Protecciones"]) { const cell = el("th", title); cell.scope = "col"; head.append(cell); } const thead = el("thead"); thead.append(head); table.append(thead);
      const names = { Active: "Activa", RecoveryDependency: "Dependencia de reversión/respaldo", RegisteredRetained: "Promoción registrada; conservar", Unclassified: "Sin clasificar; conservar" }, kinds = { Index: "índice", WAL: "WAL", SHM: "SHM", Backup: "respaldo", Unclassified: "artefacto no clasificado" }, body = el("tbody");
      for (const item of value.artifacts) { const row = el("tr"); row.append(el("td", `${item.generation ?? "original o sin identidad verificada"} · ${kinds[item.kind] ?? "desconocido"}`), el("td", names[item.classification] ?? "Sin clasificar; conservar"), el("td", item.bytes == null ? "No verificables" : String(item.bytes)), el("td", item.protections.join(" "))); body.append(row); } table.append(body); const scroll = el("div"); scroll.style.overflowX = "auto"; scroll.append(table); detail.append(scroll);
      status.textContent = "Revisión lista. Retiro bloqueado; no se movió ningún archivo.";
    } catch (error) { saved = null; detail.replaceChildren(); status.textContent = error.message; }
    finally { busy = false; sync(); }
  }
  load.addEventListener("click", () => void review(false)); verify.addEventListener("click", () => void review(true));
}

function renderLibraryGenerationAdmin(root) {
  const el = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
  const panel = el("section"); panel.id = "library-index-generation";
  const review = el("button", "Revisar generación compacta"), apply = el("button", "Promover generación"), undo = el("button", "Revertir generación");
  for (const b of [review, apply, undo]) b.type = "button";
  const detail = el("div"), status = el("p"); status.setAttribute("role", "status");
  const confirm = el("input"), confirmUndo = el("input"); confirm.type = confirmUndo.type = "checkbox";
  const label = el("label"), undoLabel = el("label");
  label.append(confirm, el("span", " Confirmo este plan y el formato sqlite-index-generation/2: exige clientes RAG/MCP compatibles; mantiene el índice anterior y no libera espacio neto."));
  undoLabel.append(confirmUndo, el("span", " Confirmo la reversión revisada, conservando permisos y revocaciones vigentes."));
  panel.append(el("h3", "Promoción recuperable por generación"), el("p", "Crea y verifica otra generación. No reemplaza archivos abiertos ni elimina versiones, originales, figuras o WAL anteriores. Corte acotado: 32 MiB, 200 versiones y 32 publicaciones; bloquea puntos de migración y trabajo pendiente."), review, detail, label, apply, undoLabel, undo, status); root.append(panel);
  let plan = null, busy = false;
  const sync = () => { review.disabled = busy; confirm.disabled = busy || !plan?.canApply; confirmUndo.disabled = busy || !plan?.rollbackPlanId; apply.disabled = busy || !plan?.canApply || !confirm.checked; undo.disabled = busy || !plan?.rollbackPlanId || !confirmUndo.checked; };
  const clear = () => { plan = null; confirm.checked = confirmUndo.checked = false; detail.replaceChildren(); sync(); };
  const request = async (action, body) => { const r = await fetch("/api/library-compaction/generation/" + action, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }); if (!r.ok) throw new Error("No se confirmó el cambio. Revisa otra vez el plan y el recibo: una respuesta perdida no demuestra que se haya cancelado."); return r.json(); };
  const load = async () => {
    clear(); const r = await fetch("/api/library-migration", { cache: "no-store" }); if (!r.ok) throw new Error("Mantenimiento no disponible."); const c = await r.json(); if (!c.configured || !c.writable) throw new Error("Mantenimiento no disponible.");
    plan = await request("plan", { library: c.status.library });
    detail.append(el("p", `Biblioteca ${plan.library}, revisión ${plan.stateRevision}. Generación ${plan.generation ?? "original"}. Espacio neto liberado: 0 bytes.`));
    for (const message of plan.blockers) detail.append(el("p", message));
    if (plan.metrics) detail.append(el("p", `Páginas reutilizables: ${plan.metrics.reusablePages}; bytes lógicos: ${plan.metrics.logicalBytes}.`));
    if (plan.lastOperation) { const op = plan.lastOperation; detail.append(el("p", `Operación ${op.operation}: ${op.state}. Archivo candidato: ${op.candidateBytes} bytes; instantánea: ${op.snapshotBytes}. Uso observado antes: ${op.beforeObservedBytes}; preparado con archivos retenidos: ${op.preparedObservedBytes}. Son muestras, no pico ni ahorro neto.`)); }
    sync();
  };
  review.addEventListener("click", async () => { if (busy) return; busy = true; sync(); try { await load(); status.textContent = "Plan de generación revisado. Confirma por separado."; } catch (e) { clear(); status.textContent = e.message; } finally { busy = false; sync(); } });
  async function run(rollback) {
    if (busy || !plan || (rollback ? !plan.rollbackPlanId || !confirmUndo.checked : !plan.canApply || !confirm.checked)) return;
    const selected = plan; busy = true; sync(); status.textContent = "Verificando generación, barreras y estado.";
    try { const result = await request(rollback ? "rollback" : "apply", { library: selected.library, planId: rollback ? selected.rollbackPlanId : selected.planId, operation: rollback ? selected.lastOperation.operation : null, confirm: true }); await load(); status.textContent = result.state === "Promoted" ? "Generación promovida. El índice anterior y el respaldo se conservan; espacio neto liberado: 0 bytes." : "Generación revertida. Se conservan los permisos actuales y todos los archivos."; }
    catch (e) { clear(); status.textContent = e.message; } finally { busy = false; sync(); }
  }
  apply.addEventListener("click", () => void run(false)); undo.addEventListener("click", () => void run(true)); confirm.addEventListener("change", sync); confirmUndo.addEventListener("change", sync); clear();
}

function renderLibraryRetentionIndexAction(root, keep) {
  const el = (tag, text) => { const n = document.createElement(tag); if (text !== undefined) n.textContent = text; return n; };
  const panel = el("section"); panel.id = "library-retention-index-action";
  panel.append(el("h3", "Aplicación recuperable al índice"), el("p", "Esta operación retira sólo registros de publicaciones redundantes y conserva todas las versiones, citas, fragmentos, vectores, originales y figuras. No compacta archivos ni guarda una política futura. Publicar cambios posteriores impide revertir este corte."));
  const review = el("button", "Revisar aplicación al índice"); review.type = "button";
  const detail = el("div"), outcome = el("p"); outcome.setAttribute("role", "status"); outcome.setAttribute("aria-live", "polite");
  const label = el("label"), confirm = el("input"), text = el("span"); confirm.type = "checkbox"; label.append(confirm, text);
  const apply = el("button", "Aplicar retención al índice"); apply.type = "button";
  const undoLabel = el("label"), undoConfirm = el("input"), undoText = el("span"); undoConfirm.type = "checkbox"; undoLabel.append(undoConfirm, undoText);
  const undo = el("button", "Revertir índice"); undo.type = "button";
  panel.append(review, detail, label, apply, undoLabel, undo, outcome); root.append(panel);
  let plan = null, busy = false;
  const sync = () => { apply.disabled = busy || !plan?.canApply || !confirm.checked; undo.disabled = busy || !plan?.rollbackPlanId || !undoConfirm.checked; confirm.disabled = busy || !plan?.canApply; undoConfirm.disabled = busy || !plan?.rollbackPlanId; review.disabled = busy; };
  const clear = () => { plan = null; confirm.checked = undoConfirm.checked = false; detail.replaceChildren(); text.textContent = "Primero revisa un plan."; undoText.textContent = "La reversión requiere un resultado y respaldo verificables."; sync(); };
  const request = async (action, body) => {
    const r = await fetch("/api/library-retention/" + action, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    if (!r.ok) throw new Error("No se confirmó la operación. Revisa de nuevo el estado y el respaldo."); return r.json();
  };
  async function load() {
    clear();
    const r = await fetch("/api/library-migration", { cache: "no-store" }); if (!r.ok) throw new Error("Acceso no disponible."); const configured = await r.json();
    if (!configured.configured || !configured.writable) throw new Error("Mantenimiento no disponible en este host.");
    plan = await request("plan", { library: configured.status.library, keepHistoricalVersions: Number(keep.value) });
    detail.append(el("p", `Biblioteca ${plan.library}, revisión ${plan.stateRevision}. Registros redundantes a retirar: ${plan.redundantPublications.length}. Versiones a retirar: 0.`));
    for (const id of plan.redundantPublications) detail.append(el("p", id));
    for (const message of plan.blockers) detail.append(el("p", message));
    text.textContent = `Confirmo retirar sólo ${plan.redundantPublications.length} registros redundantes de la biblioteca ${plan.library}, según este plan y con respaldo verificado.`;
    if (plan.lastOperation) detail.append(el("p", `Operación ${plan.lastOperation.operation}: ${plan.lastOperation.state === "Applied" ? "aplicada" : "revertida"}. Respaldo SHA-256 ${plan.lastOperation.backupSha256}.`));
    undoText.textContent = plan.rollbackPlanId ? `Confirmo revertir sólo los metadatos de la operación ${plan.lastOperation.operation}. Se conserva el acceso vigente.` : "No hay reversión verificable para este corte.";
    sync();
  }
  review.addEventListener("click", async () => { if (busy) return; busy = true; sync(); outcome.textContent = "Verificando el plan."; try { await load(); outcome.textContent = "Plan revisado. La confirmación es independiente y no inicia la operación."; } catch (e) { clear(); outcome.textContent = e.message; } finally { busy = false; sync(); } });
  async function run(rollback) {
    if (busy || !plan || (rollback ? !plan.rollbackPlanId || !undoConfirm.checked : !plan.canApply || !confirm.checked)) return;
    const selected = plan; busy = true; sync(); outcome.textContent = "Verificando respaldo y operación.";
    try {
      const value = await request(rollback ? "rollback" : "apply", { library: selected.library, keepHistoricalVersions: selected.keepHistoricalVersions, planId: rollback ? selected.rollbackPlanId : selected.planId, operation: rollback ? selected.lastOperation.operation : null, confirm: true });
      await load(); outcome.textContent = `${value.state === "Applied" ? "Retención aplicada" : "Índice revertido"}. ${value.removedPublications} ${value.removedPublications === 1 ? "registro" : "registros"} ${value.state === "Applied" ? "retirados" : "restituidos"}; 0 versiones eliminadas. Respaldo verificado ${value.backupSha256}.`;
    } catch (e) { clear(); outcome.textContent = e.message + " Si se perdió la respuesta, revisa el plan para conocer el resultado duradero antes de reintentar."; }
    finally { busy = false; sync(); }
  }
  apply.addEventListener("click", () => void run(false)); undo.addEventListener("click", () => void run(true)); confirm.addEventListener("change", sync); undoConfirm.addEventListener("change", sync);
  keep.addEventListener("input", clear); clear();
}
