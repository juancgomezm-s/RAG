"use strict";

(() => {
  const allowedCheckIds = new Set(["workspace", "queue", "publication", "audit", "external"]);
  const checkStatuses = new Set(["ok", "attention", "unavailable", "not_checked"]);
  const globalStatuses = new Set(["local_ok", "attention", "unavailable"]);
  const actionRoutes = new Map([
    ["#mantenimientos?tipo=documentos", "Revisar documentos"],
    ["#mantenimientos?tipo=auditoria", "Abrir auditoría"]
  ]);
  const statusLabels = {
    ok: "Sin incidencias observadas",
    attention: "Requiere atención",
    unavailable: "No disponible",
    not_checked: "No comprobado"
  };
  const statusTone = { ok: "good", attention: "warning", unavailable: "bad", not_checked: "" };
  const globalLabels = {
    local_ok: "Sin incidencias locales observadas.",
    attention: "Se observaron incidencias locales.",
    unavailable: "El estado local no está disponible."
  };
  const view = { request: null, generation: 0 };
  const byId = id => document.getElementById(id);

  function node(tag, value, className) {
    const item = document.createElement(tag);
    if (value !== undefined && value !== null) item.textContent = String(value);
    if (className) item.className = className;
    return item;
  }

  function validText(value, maxLength) {
    return typeof value === "string" && value.length > 0 && value.length <= maxLength;
  }

  function validPayload(data) {
    if (!data || typeof data !== "object" || Array.isArray(data)
        || data.scope !== "personal-local" || !globalStatuses.has(data.status)
        || typeof data.observedUtc !== "string" || !Number.isFinite(Date.parse(data.observedUtc))
        || !(data.workspaceRevision === null
          || Number.isSafeInteger(data.workspaceRevision) && data.workspaceRevision >= 0)
        || !Array.isArray(data.checks) || data.checks.length < 1 || data.checks.length > 8
        || !Array.isArray(data.limitations) || data.limitations.length > 8
        || !data.limitations.every(item => validText(item, 2048))) return false;

    const seen = new Set();
    let externalFound = false;
    for (const check of data.checks) {
      if (!check || typeof check !== "object" || Array.isArray(check)
          || !allowedCheckIds.has(check.id) || seen.has(check.id)
          || !validText(check.label, 120) || !checkStatuses.has(check.status)
          || !validText(check.code, 100) || !validText(check.summary, 2048)
          || !Array.isArray(check.metrics) || check.metrics.length > 8
          || !(check.actionHref === null || check.actionHref === undefined || typeof check.actionHref === "string")) return false;
      seen.add(check.id);
      if (check.id === "external") {
        externalFound = true;
        if (check.status !== "not_checked") return false;
      }
      for (const metric of check.metrics) {
        if (!metric || typeof metric !== "object" || Array.isArray(metric)
            || !validText(metric.name, 100) || !validText(metric.unit, 40)
            || !(metric.value === null || Number.isSafeInteger(metric.value) && metric.value >= 0)) return false;
      }
    }
    return externalFound;
  }

  function dateLabel(value) {
    const parsed = new Date(value);
    if (Number.isNaN(parsed.valueOf())) return "Fecha observada no disponible.";
    return "Observado " + new Intl.DateTimeFormat("es-MX", {
      dateStyle: "medium", timeStyle: "short", timeZone: "UTC"
    }).format(parsed) + " UTC";
  }

  function metricValue(metric) {
    if (metric.value === null || metric.value === undefined) return "No disponible";
    const formatted = new Intl.NumberFormat("es-MX").format(metric.value);
    return metric.unit === "count" ? formatted : formatted + " " + metric.unit;
  }

  function renderCheck(check) {
    const card = node("article", null, "panel operations-status-check");
    const heading = node("div", null, "operations-status-check-heading");
    heading.append(node("h3", check.label));
    heading.append(node("span", statusLabels[check.status], "badge" + (statusTone[check.status] ? " " + statusTone[check.status] : "")));
    card.append(heading, node("p", check.summary, "operations-status-summary"));

    const details = document.createElement("dl");
    details.className = "operations-status-details";
    const codeTerm = node("dt", "Código");
    const codeValue = node("dd");
    codeValue.append(node("code", check.code));
    details.append(codeTerm, codeValue);
    for (const metric of check.metrics) {
      details.append(node("dt", metric.name), node("dd", metricValue(metric)));
    }
    card.append(details);

    const actionLabel = actionRoutes.get(check.actionHref);
    if (actionLabel) {
      const link = node("a", actionLabel, "operations-status-action");
      link.href = check.actionHref;
      card.append(link);
    }
    return card;
  }

  function render(data) {
    const status = byId("operations-status-state");
    const observed = byId("operations-status-observed");
    const checks = byId("operations-status-checks");
    const limitations = byId("operations-status-limitations");
    status.classList.remove("alert", "operations-status-attention");
    status.textContent = globalLabels[data.status];
    if (data.status === "unavailable") status.classList.add("alert");
    else if (data.status === "attention") status.classList.add("operations-status-attention");
    const revision = data.workspaceRevision === null
      ? "Revisión del espacio no disponible"
      : "Revisión del espacio " + new Intl.NumberFormat("es-MX").format(data.workspaceRevision);
    observed.textContent = dateLabel(data.observedUtc) + " · " + revision;
    checks.replaceChildren(...data.checks.map(renderCheck));
    limitations.replaceChildren(...data.limitations.map(item => node("li", item)));
  }

  function current(controller, generation) {
    return view.request === controller && view.generation === generation;
  }

  function clearOperationsStatus() {
    view.generation += 1;
    view.request?.abort();
    view.request = null;
    const status = byId("operations-status-state");
    const observed = byId("operations-status-observed");
    const checks = byId("operations-status-checks");
    const limitations = byId("operations-status-limitations");
    const button = byId("operations-status-refresh");
    if (status) {
      status.textContent = "";
      status.classList.remove("alert", "operations-status-attention");
    }
    if (observed) observed.textContent = "";
    if (checks) {
      checks.replaceChildren();
      checks.setAttribute("aria-busy", "false");
    }
    if (limitations) limitations.replaceChildren();
    if (button) button.disabled = false;
  }

  async function loadOperationsStatus() {
    if (!byId("operations-status-section")) return;
    view.request?.abort();
    const controller = new AbortController();
    const generation = ++view.generation;
    view.request = controller;
    const status = byId("operations-status-state");
    const observed = byId("operations-status-observed");
    const checks = byId("operations-status-checks");
    const limitations = byId("operations-status-limitations");
    const button = byId("operations-status-refresh");
    if (button) button.disabled = true;
    status.classList.remove("alert", "operations-status-attention");
    status.textContent = "Consultando el estado operativo local.";
    observed.textContent = "";
    checks.replaceChildren();
    checks.setAttribute("aria-busy", "true");
    limitations.replaceChildren();

    try {
      const response = await fetch("/api/operations-status", {
        method: "GET",
        cache: "no-store",
        headers: { Accept: "application/json" },
        signal: controller.signal
      });
      if (!current(controller, generation)) return;
      if (!response.ok) throw new Error("status");
      const data = await response.json();
      if (!current(controller, generation)) return;
      if (!validPayload(data)) throw new Error("shape");
      render(data);
    } catch (error) {
      if (!current(controller, generation) || error?.name === "AbortError") return;
      status.textContent = "No fue posible consultar el estado operativo. No se muestran datos anteriores como actuales.";
      status.classList.add("alert");
      observed.textContent = "";
      checks.replaceChildren();
      limitations.replaceChildren();
    } finally {
      if (current(controller, generation)) {
        view.request = null;
        checks.setAttribute("aria-busy", "false");
        if (button) button.disabled = false;
      }
    }
  }

  function bind() {
    const button = byId("operations-status-refresh");
    if (button) button.addEventListener("click", () => void loadOperationsStatus());
  }

  window.loadOperationsStatus = loadOperationsStatus;
  window.clearOperationsStatus = clearOperationsStatus;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", bind, { once: true });
  else bind();
})();
