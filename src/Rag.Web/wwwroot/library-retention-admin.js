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
