"use strict";
// F7-H1: cómo se presenta un turno de conversación a la persona. Lógica pura (sin DOM) para poder probarla con Node.
// Nunca promete una respuesta redactada si no la hay, y distingue «sin respuesta» de «sin resultados» y de un fallo.
function describeTurn(turn, options) {
  const generation = Boolean(options && options.generation);
  const citations = (turn.citations || []).map((c, i) => ({
    n: i + 1, document: c.unitPath, page: c.page ?? null, quote: c.text || "", resultId: c.resultId, id: c.id, withheld: Boolean(c.withheld)
  }));
  if (turn.state === "Running") return { state: "running", title: "Buscando en los documentos…", answer: null, citations: [] };
  if (turn.state === "Cancelled") return { state: "cancelled", title: "Pregunta detenida antes de terminar.", answer: null, citations: [] };
  if (turn.state === "Failed") return { state: "failed", title: "No se pudo responder: " + (turn.error || "error del servidor."), answer: null, citations: [] };
  if (turn.withheld) return { state: "withheld", title: "Esta respuesta citaba un documento que ya no puedes consultar, así que no se muestra.", answer: null, citations };
  const answer = typeof turn.answer === "string" && turn.answer.trim() ? turn.answer : null;
  if (answer) return { state: turn.status === "Partial" ? "partial" : "answer", title: turn.status === "Partial" ? "Respuesta parcial: los documentos solo cubren parte de la pregunta." : "Respuesta", answer, citations };
  if (citations.length > 0) {
    const title = turn.status === "NoAnswer"
      ? "No hay evidencia suficiente para redactar una respuesta segura. Estos son los pasajes más cercanos."
      : generation ? "Estos son los pasajes más relevantes." : "Pasajes encontrados en los documentos.";
    return { state: "passages", title, answer: null, citations };
  }
  return { state: "none", title: "No encontré información sobre esto en los documentos que puedes consultar.", answer: null, citations: [] };
}

/** Texto de ubicación de una cita: documento y página si la hay. */
function citationPlace(citation) {
  const name = String(citation.document || "").split("/").pop();
  return citation.page ? `${name}, página ${citation.page}` : name;
}

if (typeof module !== "undefined") module.exports = { describeTurn, citationPlace };
