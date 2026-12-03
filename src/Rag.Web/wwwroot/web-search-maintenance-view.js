"use strict";
// F8-W: Mantenimientos › Búsqueda web. Lógica pura (sin DOM) para poder probarla con Node: estado, miniguía de Brave y
// presentación de la prueba. La clave nunca pasa por la pantalla: solo el NOMBRE de la variable de entorno.

const webSearchSuggestedBraveVariable = "BRAVE_SEARCH_API_KEY";
const webSearchBraveDashboard = "https://api-dashboard.search.brave.com/";

/** Resumen del estado efectivo que devuelve GET /api/web-search. */
function webSearchStatus(data) {
  if (!data || !data.enabled) {
    return { tone: "muted", title: "Desactivada", detail: "El RAG no consulta la web. Sigue la guía para activar Brave o usa SearXNG interno.", ready: false };
  }
  const missing = [data.key, data.engine].filter((v) => v && !v.defined).map((v) => v.name);
  if (data.libraryAllowed === false) {
    return { tone: "muted", title: "No permitida para esta biblioteca",
      detail: "El proveedor está configurado, pero esta biblioteca no puede consultar la web. Revisa las bibliotecas autorizadas en Configuración.", ready: false };
  }
  if (missing.length) {
    return { tone: "warn", title: data.label + " sin clave",
      detail: "La variable " + missing.join(" y ") + " no está definida para este servidor. Defínela y reinicia el RAG.", ready: false };
  }
  return { tone: "ok", title: "Activa con " + data.label,
    detail: (data.external ? "Las preguntas sin respuesta en tus documentos salen a " + data.host + "." : "Proveedor interno: la pregunta llega primero a " + data.host + ".")
      + (data.description ? " " + data.description : ""), ready: true };
}

/** Pasos de la miniguía de Brave. «done» marca lo que el servidor ya puede comprobar. */
function webSearchBraveGuide(data, variable) {
  const name = variable || (data && data.provider === "brave" && data.key ? data.key.name : webSearchSuggestedBraveVariable);
  const braveActive = Boolean(data && data.enabled && data.provider === "brave");
  const defined = Boolean(data && ((data.probe && data.probe.name === name && data.probe.defined) || (data.key && data.key.name === name && data.key.defined)));
  return [
    { id: "cuenta", title: "Crea la cuenta y la clave en Brave",
      text: "Entra en el panel de la API de Brave Search con tu correo, elige el plan «Search» y crea una clave en «API Keys». Brave pide una tarjeta, pero cada mes incluye un crédito gratuito que cubre unas mil búsquedas. Comprueba los precios vigentes en el panel.",
      link: webSearchBraveDashboard, done: braveActive && defined },
    { id: "variable", title: "Guarda la clave en una variable de entorno, no aquí",
      text: "En el equipo del RAG, abre PowerShell con la misma cuenta que ejecuta el RAG y pega esta orden. Sustituye el texto entre comillas por tu clave:",
      command: "[Environment]::SetEnvironmentVariable('" + name + "', 'PEGA_AQUI_TU_CLAVE', 'User')",
      after: "Después reinicia el RAG: un proceso solo ve las variables que existían cuando arrancó. Con «Comprobar variable» sabrás si este servidor ya la ve (nunca se muestra su valor).",
      variable: name, done: defined },
    { id: "configurar", title: "Activa Brave en Configuración",
      text: "En Configuración › Búsqueda web marca «Buscar en la web cuando tus documentos no tengan la respuesta», elige Brave y escribe " + name + " en «Variable con la clave». Si quieres, limita dominios o antigüedad. Pulsa Vista previa, después Aplicar, y reinicia el RAG.",
      link: "/settings.html", done: braveActive },
    { id: "probar", title: "Prueba la búsqueda",
      text: "Vuelve aquí y pulsa «Probar búsqueda». Si Brave responde 401 o 403, la clave es incorrecta o está revocada. Si responde 429, alcanzaste el límite o se agotó el crédito.",
      done: false }
  ];
}

/** Solo enlaces http(s) en los resultados de prueba. */
function webSearchSafeUrl(url) {
  try { const u = new URL(String(url)); return u.protocol === "http:" || u.protocol === "https:" ? u.href : null; } catch { return null; }
}

/** Presentación del resultado de POST /api/web-search/test. */
function webSearchTestView(outcome) {
  const results = ((outcome && outcome.results) || []).map((r) => ({ n: r.n, title: r.title || r.host || r.url, url: webSearchSafeUrl(r.url), host: r.host || "", snippet: r.snippet || "" }))
    .filter((r) => r.url);
  const provider = (outcome && (outcome.providerLabel || outcome.provider)) || "el proveedor";
  if (!outcome || outcome.status === "failed") return { ok: false, title: "La prueba falló", message: (outcome && outcome.message) || "Sin respuesta.", results: [] };
  if (!results.length) return { ok: true, title: provider + " respondió sin resultados", message: (outcome && outcome.message) || "Prueba con otra búsqueda.", results: [] };
  return { ok: true, title: provider + " respondió con " + results.length + (results.length === 1 ? " resultado" : " resultados"), message: "", results };
}

if (typeof module !== "undefined") module.exports = { webSearchStatus, webSearchBraveGuide, webSearchSafeUrl, webSearchTestView, webSearchSuggestedBraveVariable };
