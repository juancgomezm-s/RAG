"use strict";
// F7-H1: cómo se presenta un turno de conversación a la persona. Lógica pura (sin DOM) para poder probarla con Node.
// Nunca promete una respuesta redactada si no la hay, y distingue «sin respuesta» de «sin resultados» y de un fallo.
function describeTurn(turn, options) {
  const generation = Boolean(options && options.generation);
  const citations = (turn.citations || []).map((c, i) => ({
    n: i + 1, document: c.unitPath, unitPath: c.unitPath, page: c.page ?? null, sourcePage: c.sourcePage, quote: previewPassage(c), resultId: c.resultId, id: c.id, withheld: Boolean(c.withheld),sourceSha256:c.sourceSha256,contentVersionId:c.contentVersionId,walkthrough:Boolean(c.walkthrough),queryWordMatch:c.queryWordMatch,code:c.code
  }));
  const done = describeDocuments(turn, generation, citations);
  done.web = describeWeb(turn.web);
  if (done.state === "none" && done.web && done.web.results.length) {
    done.state = "web";
    done.title = "No encontré esto en tus documentos. Esto es lo que encontré en la web:";
  }
  return done;
}

// Display only. The evidence expander always fetches the complete, unchanged source.
function previewPassage(c) {
  if (c.withheld) return "";
  const raw = c.preview?.text ?? c.text ?? "";
  if (!/\.(?:pdf|md|markdown)$/i.test(c.unitPath || c.document || "")) return raw;
  const blocks = []; let paragraph = "", fenced = false;
  const flush = () => { if (paragraph) { blocks.push(paragraph); paragraph = ""; } };
  for (const line of raw.replace(/\r\n?/g, "\n").split("\n")) {
    const s = line.trim();
    if (s.startsWith("```")) { flush(); fenced = !fenced; blocks.push(line); continue; }
    if (fenced) { blocks.push(line); continue; }
    if (!s) { flush(); if (blocks.at(-1) !== "") blocks.push(""); continue; }
    const structural = /^(?:#{1,6}\s|[-*+•]\s|\d+[.)]\s|>|\|)/u.test(s)
      || /^[\p{Lu}\p{N}][\p{Lu}\p{N}\s®™()/-]{2,80}$/u.test(s);
    if (structural) { flush(); blocks.push(s); }
    else paragraph += (paragraph ? " " : "") + s;
  }
  flush();
  const text = blocks.join("\n").trim();
  return (c.preview?.prefixOmitted ? "… " : "") + text + (c.preview?.suffixOmitted || !c.preview && raw.length >= 600 ? " …" : "");
}

/** F8-W: resultados web del turno, siempre aparte de las fuentes documentales. Nunca se presentan como respuesta. */
function describeWeb(web) {
  if (!web) return null;
  const results = (web.results || []).map((r) => ({
    n: r.n, title: r.title || r.host || r.url, url: safeUrl(r.url), host: r.host || "", snippet: r.snippet || "", published: r.published || null
  })).filter((r) => r.url);
  const when = web.retrievedUtc ? new Date(web.retrievedUtc) : null;
  return {
    provider: web.providerLabel || web.provider || "la web", status: web.status, message: web.message || "",
    requested: web.trigger === "requested", retrieved: when && !isNaN(when) ? when.toISOString().slice(0, 16).replace("T", " ") + " UTC" : null, results
  };
}

/** Solo enlaces http(s): un resultado web no puede convertirse en javascript: ni data:. */
function safeUrl(url) {
  try { const u = new URL(String(url)); return u.protocol === "http:" || u.protocol === "https:" ? u.href : null; } catch { return null; }
}

function describeDocuments(turn, generation, citations) {
  if (turn.state === "Running") return { state: "running", title: "Buscando en los documentos…", answer: null, citations: [] };
  if (turn.state === "Cancelled") return { state: "cancelled", title: "Pregunta detenida antes de terminar.", answer: null, citations: [] };
  if (turn.state === "Failed") return { state: "failed", title: "No se pudo responder: " + (turn.error || "error del servidor."), answer: null, citations: [] };
  if (turn.withheld) return { state: "withheld", title: turn.message || "La fuente citada ya no se puede verificar para esta versión o acceso.", answer: null, citations };
  if (turn.status === "Clarification") return {state:"clarification",title:turn.message||"Precisa la aplicación, versión o rol del recorrido.",answer:null,citations:[]};
  const answer = typeof turn.answer === "string" && turn.answer.trim() ? turn.answer : null;
  if(answer && (turn.status === "ProposedRelation" || turn.status === "ObservedRelation")) return {state:"proposed",title:turn.message || "Relación propuesta; explicación determinista, sin generación.",answer,citations};
  if (answer) return { state: turn.status === "Partial" ? "partial" : "answer", title: turn.status === "Partial" ? "Respuesta parcial: los documentos solo cubren parte de la pregunta." : "Respuesta", answer, citations };
  if (turn.status === "UnverifiedMatches") return {state:"unverified",title:turn.message,answer:null,citations};
  if (citations.length > 0) {
    if(citations.every(c=>c.walkthrough))return {state:"passages",title:"Recorrido",answer:null,citations};
    const title = turn.status === "EvidenceOnly" || turn.status === "PartialMatches" ? turn.message || "Pasajes verificados, sin respuesta generada." : turn.status === "NoAnswer"
      ? turn.message || "No hay evidencia suficiente para redactar una respuesta segura. Estos son los pasajes más cercanos."
      : generation ? "Estos son los pasajes más relevantes." : "Pasajes encontrados en los documentos.";
    return { state: "passages", title, answer: null, citations };
  }
  return { state: "none", title: (turn.status === "NoVerifiedMatch" || turn.status === "EvidenceOnly") && turn.message
    ? turn.message : "No encontré información sobre esto en los documentos que puedes consultar.", answer: null, citations: [] };
}

/** Texto de ubicación de una cita: documento y página si la hay. */
function citationPlace(citation) {
  const name = String(citation.document || "").split("/").pop();
  if(citation.code) return `${name} · código · revisión ${String(citation.contentVersionId || "").slice(0,12)}`;
  return citation.page ? `${name}, página ${citation.page}` : name;
}

if (typeof module !== "undefined") module.exports = { describeTurn, describeWeb, safeUrl, citationPlace, previewPassage };
