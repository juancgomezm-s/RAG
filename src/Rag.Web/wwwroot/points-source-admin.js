"use strict";
// No identity, query, provider URL or credential is accepted by this maintenance.
window.renderPointsSourceAdmin = async function (root) {
  const el = (tag, text) => { const n = document.createElement(tag); if (text) n.textContent = text; return n; };
  const section = el("section"); section.id = "points-source-readiness"; section.className = "panel";
  const h = el("h2", "Fuente de fidelización");
  const note = el("p", "Comprueba el alcance declarado antes de usar Consulta. Esta pantalla no conecta fuentes reales ni envía datos a inferencia.");
  const status = el("p", "Leyendo configuración…"); status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite"); status.dataset.readiness = "Loading";
  const detail = el("p"), time = el("p"); time.className = "compact muted";
  const verify = el("button", "Verificar control sintético"); verify.type = "button"; verify.hidden = true;
  const reload = el("button", "Revisar configuración"); reload.type = "button";
  const link = el("a", "Ir a Consulta"); link.href = "/#consulta";
  const actions = el("p"); actions.append(verify, document.createTextNode(" "), reload, document.createTextNode(" "), link);
  section.append(h, note, status, detail, time, actions); root.append(section);
  const labels = { Disabled: "Deshabilitada", Loaded: "Cargada; sin verificar", Ready: "Lista para el control ficticio", Partial: "Fuente parcial", Changed: "Corte incompatible", AccessDenied: "Acceso rechazado", Unavailable: "Fuente no disponible", Busy: "Comprobación en curso" };
  let sequence = 0, inFlight = false;
  async function request(probe) {
    if (inFlight) return;
    inFlight = true; const own = ++sequence;
    for (const button of [verify, reload]) button.setAttribute("aria-disabled", "true");
    section.setAttribute("aria-busy", "true");
    status.textContent = probe ? "Comprobando control ficticio…" : "Leyendo configuración…"; status.dataset.readiness = "Loading"; detail.textContent = ""; time.textContent = "";
    try {
      const response = await fetch(probe ? "/api/admin/points-source/verify" : "/api/admin/points-source", probe
        ? { method: "POST", headers: { "Content-Type": "application/json" }, body: "{}", cache: "no-store" }
        : { cache: "no-store" });
      if (own !== sequence) return;
      if (!response.ok) throw new Error(response.status === 403 ? "Sin permiso para comprobar esta fuente." : "No se pudo leer el estado. Vuelve a intentarlo.");
      const value = await response.json(); if (own !== sequence) return;
      if (value.contract !== "points-readiness/1" || !labels[value.state]) throw new Error("Estado no reconocido; no se confirma disponibilidad.");
      status.dataset.readiness = value.state; status.textContent = labels[value.state]; detail.textContent = value.message;
      verify.hidden = !value.canVerify;
      time.textContent = value.checkedUtc ? "Comprobación puntual: " + new Date(value.checkedUtc).toLocaleString("es") + ". No garantiza consultas futuras." : "No se ha ejecutado una comprobación de datos.";
    } catch (error) {
      if (own !== sequence) return;
      status.dataset.readiness = "Error"; status.textContent = error.message; verify.hidden = true;
    } finally {
      if (own === sequence) { inFlight = false; for (const button of [verify, reload]) button.setAttribute("aria-disabled", "false"); section.setAttribute("aria-busy", "false"); }
    }
  }
  verify.addEventListener("click", () => request(true)); reload.addEventListener("click", () => request(false));
  await request(false);
};
