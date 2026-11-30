"use strict";
// F5 UX-038: una misma clasificación de fallos para todas las pantallas. Distingue autenticación caducada, permiso denegado,
// validación, conflicto, cuota u ocupación, indisponibilidad, inexistente, vacío legítimo y resultado incierto.
const uxErrorKinds = {
  auth: "Tu autenticación caducó o no se presentó. Vuelve a iniciar sesión en Windows o recarga la página.",
  forbidden: "No tienes permiso para esta acción en este espacio.",
  validation: "La solicitud no es válida",
  conflict: "Otra persona o proceso cambió esto desde que lo leíste",
  quota: "El servidor está ocupado con otra operación o alcanzaste un límite. Espera y vuelve a intentarlo.",
  unavailable: "El servicio o el archivo original no está disponible ahora.",
  missing: "Ya no existe o no es visible para ti.",
  empty: "La consulta terminó bien, pero no hay resultados que mostrar.",
  uncertain: "No se sabe si la operación llegó al servidor (red interrumpida o tiempo agotado). Comprueba su estado antes de repetirla.",
  unexpected: "Error inesperado del servidor."
};

/** Clasifica la respuesta: status HTTP (o null si la red falló), cuerpo JSON y, para respuestas 200, si hay contenido. */
function classifyOutcome(status, body, options) {
  const detail = body && (body.message || body.error);
  const withDetail = (kind) => ({ kind, retryable: ["quota", "unavailable", "uncertain"].includes(kind), message: detail && kind !== "auth" ? `${uxErrorKinds[kind]}: ${detail}` : uxErrorKinds[kind] });
  if (status === null || status === undefined || status === 0) return withDetail("uncertain");
  if (status >= 200 && status < 300) return options?.empty ? { kind: "empty", retryable: false, message: uxErrorKinds.empty } : { kind: "ok", retryable: false, message: "" };
  if (status === 401) return withDetail("auth");
  if (status === 403) return withDetail("forbidden");
  if (status === 404) return withDetail("missing");
  if (status === 409) return withDetail("conflict");
  if (status === 429) return withDetail("quota");
  if ([400, 413, 415, 422].includes(status)) return withDetail("validation");
  if ([502, 503, 504].includes(status)) return withDetail("unavailable");
  if (status === 408) return withDetail("uncertain");
  return withDetail("unexpected");
}

/** fetch con clasificación; nunca lanza: devuelve { status, value, outcome }. */
async function uxFetch(path, init) {
  let response;
  try { response = await fetch(path, { cache: "no-store", ...init }); }
  catch (error) {
    if (error && error.name === "AbortError") return { status: null, value: {}, outcome: { kind: "aborted", retryable: false, message: "Detenido por ti." } };
    return { status: null, value: {}, outcome: classifyOutcome(null) };
  }
  const value = await response.json().catch(() => ({}));
  return { status: response.status, value, outcome: classifyOutcome(response.status, value) };
}
if (typeof module !== "undefined") module.exports = { classifyOutcome, uxErrorKinds };
