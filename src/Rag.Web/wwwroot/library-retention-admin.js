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

function renderLibraryCompactionPreview(root) {
  const panel = document.createElement("section"); panel.id = "library-compaction-preview";
  const heading = document.createElement("h3"); heading.textContent = "Espacio del índice SQLite";
  const button = document.createElement("button"); button.type = "button"; button.textContent = "Medir espacio SQLite";
  const detail = document.createElement("div"), status = document.createElement("p"); status.setAttribute("role", "status");
  status.textContent = "Sólo medición. No hay operación de compactación disponible.";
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
