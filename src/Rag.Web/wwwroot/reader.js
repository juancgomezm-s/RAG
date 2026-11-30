"use strict";
// F5 UX-H3: recorrido de lector (UX-036) con conversaciones (UX-034/037), ciclo de envío sin duplicados (UX-040),
// cancelación solicitada frente a confirmada (UX-039) y errores diferenciados (UX-038, ux-errors.js).
// Sin controles administrativos: el servidor decide qué puede leer cada persona.
function rdEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
const readerModeLabels = { lexical: "Por palabras", hybrid: "Híbrida", answer: "Pasajes seleccionados", synthesis: "Síntesis con citas" };
const readerStatusLabels = { Answered: "Respuesta con evidencia", Partial: "Respuesta parcial", InsufficientEvidence: "Evidencia insuficiente", Results: "Resultados", NoResults: "Sin resultados" };

/** Modos que el espacio puede atender, con el mismo criterio que la pantalla principal. */
function readerModes(workspace) {
  if (workspace?.sourcePageQueryMode === "lexical") return ["lexical"];
  const index = workspace?.index, available = [];
  if ((workspace?.corpora ?? []).some(c => c.complete) || index?.current || workspace?.library?.publishedId) available.push("lexical");
  if (index?.current && index.model && index.embeddingsCompatible !== false) { available.push("hybrid"); if (index.generator) available.push("answer", "synthesis"); }
  return available;
}
/** Identificador de la pregunta: se conserva al reenviar, para que el servidor no la ejecute dos veces. */
function newRequestId(random) {
  const r = random ?? (typeof crypto !== "undefined" && crypto.randomUUID ? () => crypto.randomUUID() : () => Date.now().toString(36) + Math.random().toString(36).slice(2) + "-local-id");
  return String(r()).replace(/[^A-Za-z0-9_-]/g, "").padEnd(16, "0").slice(0, 64);
}
/** UX-021: la palabra que se está escribiendo y su sustitución al elegir una sugerencia (rellenar, nunca enviar). */
function lastWord(text) { const m = /([\p{L}\p{Nd}_-]+)$/u.exec(String(text)); return m ? m[1] : ""; }
function replaceLastWord(text, word) { const w = lastWord(text); return String(text).slice(0, String(text).length - w.length) + word + " "; }
function turnStateLabel(state) {
  return ({ Running: "en curso", Completed: "terminada", Cancelled: "cancelada", Failed: "fallida" })[state] ?? state;
}
/** UX-039: qué pasó con una pregunta que se pidió detener, según lo que el servidor guardó. */
function cancellationOutcome(turn) {
  if (!turn) return { final: true, text: "Cancelación confirmada: la pregunta no quedó registrada." };
  if (turn.state === "Cancelled") return { final: true, text: "Cancelación confirmada por el servidor. No se guardó ningún resultado." };
  if (turn.state === "Completed") return { final: true, text: "La consulta terminó antes de cancelarse: el resultado quedó guardado en la conversación." };
  if (turn.state === "Failed") return { final: true, text: "La consulta falló antes de cancelarse: " + (turn.error ?? "sin detalle") };
  return { final: false, text: "Cancelación solicitada; el servidor aún no la confirma." };
}
/** UX-040: tras un fallo de red, decide entre mostrar, esperar o permitir reenviar (con el mismo requestId). */
function uncertainResolution(status, turn) {
  if (status === 404) return { action: "resend", text: "La pregunta no llegó al servidor. Puedes reenviarla; no se duplicará." };
  if (status !== 200) return { action: "check", text: "Aún no se puede comprobar el estado. Vuelve a intentarlo." };
  if (turn.state === "Running") return { action: "check", text: "El servidor sigue procesando la pregunta." };
  return { action: "show", text: "La pregunta sí llegó: se muestra lo que el servidor guardó." };
}

async function startReader(root) {
  const status = rdEl("p", "Iniciando…", "compact muted"); status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
  const layout = rdEl("div", null, "reader-layout"), side = rdEl("aside", null, "panel reader-side"), main = rdEl("section", null, "panel reader-main"), evidence = rdEl("aside", null, "panel reader-evidence");
  evidence.hidden = true; evidence.setAttribute("aria-label", "Evidencia");
  layout.append(side, main, evidence); root.append(status, layout);

  // Inicialización (UX-040): nada se puede enviar hasta conocer el espacio.
  const ws = await uxFetch("/api/workspace");
  if (ws.outcome.kind !== "ok") { status.textContent = ws.outcome.message; return; }
  const modes = readerModes(ws.value);
  if (!modes.length) { status.textContent = "Este espacio aún no tiene contenido consultable."; return; }

  let sessionsPage = 1, current = null, sending = null;
  const search = rdEl("input"), showRetired = rdEl("input"), newButton = rdEl("button", "Nueva conversación"), list = rdEl("ul", null, "reader-sessions"), pager = rdEl("div", null, "code-actions");
  search.placeholder = "buscar conversaciones"; search.setAttribute("aria-label", "Buscar conversaciones"); showRetired.type = "checkbox"; newButton.type = "button";
  const retiredLabel = rdEl("label", " ver retiradas"); retiredLabel.prepend(showRetired);
  side.append(rdEl("h2", "Conversaciones"), newButton, search, retiredLabel, list, pager);

  const title = rdEl("h2", "Elige o crea una conversación"), turns = rdEl("div", null, "reader-turns"), form = rdEl("form", null, "reader-form");
  const question = rdEl("textarea"), mode = rdEl("select"), send = rdEl("button", "Enviar"), stop = rdEl("button", "Detener", "secondary"), phase = rdEl("p", "", "compact");
  question.rows = 3; question.maxLength = 2048; question.setAttribute("aria-label", "Pregunta"); mode.setAttribute("aria-label", "Modo de consulta"); send.type = "submit"; stop.type = "button"; stop.disabled = true; phase.setAttribute("role", "status");
  for (const m of modes) { const o = rdEl("option", readerModeLabels[m] ?? m); o.value = m; mode.append(o); }
  const hints = rdEl("div", null, "reader-hints"); hints.setAttribute("aria-live", "polite");
  form.append(question, hints, mode, send, stop, phase); main.append(title, turns, form);

  function lock(on) { question.disabled = mode.disabled = send.disabled = on || !current || !!current.retiredUtc; stop.disabled = !on; }
  lock(false); status.textContent = "Listo.";

  async function loadSessions() {
    const q = new URLSearchParams({ page: String(sessionsPage), pageSize: "15" });
    if (search.value.trim()) q.set("text", search.value.trim()); if (showRetired.checked) q.set("retired", "true");
    const { value, outcome } = await uxFetch("/api/sessions?" + q);
    list.replaceChildren(); pager.replaceChildren();
    if (outcome.kind !== "ok") { list.append(rdEl("li", outcome.message, "badge bad")); return; }
    for (const s of value.items) {
      const li = rdEl("li"), open = rdEl("button", s.title, "secondary reader-open"); open.type = "button";
      open.setAttribute("aria-label", `Abrir ${s.title}, ${s.turns} preguntas`);
      open.addEventListener("click", () => void openSession(s.id));
      li.append(open, rdEl("span", ` ${s.turns} · ${new Date(s.updatedUtc).toLocaleString("es-MX")}`, "compact muted"));
      list.append(li);
    }
    if (!value.items.length) list.append(rdEl("li", showRetired.checked ? "No hay conversaciones retiradas." : "Aún no tienes conversaciones.", "compact muted"));
    const pages = Math.max(1, Math.ceil(value.total / value.pageSize));
    const prev = rdEl("button", "‹", "secondary"), next = rdEl("button", "›", "secondary"); prev.type = next.type = "button";
    prev.disabled = sessionsPage <= 1; next.disabled = sessionsPage >= pages; prev.setAttribute("aria-label", "Página anterior"); next.setAttribute("aria-label", "Página siguiente");
    prev.addEventListener("click", () => { sessionsPage--; void loadSessions(); }); next.addEventListener("click", () => { sessionsPage++; void loadSessions(); });
    pager.append(prev, rdEl("span", ` ${sessionsPage}/${pages} `, "compact"), next);
  }

  function post(path, body, signal) { return uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal }); }

  function renderSession() {
    title.textContent = current.title + (current.retiredUtc ? " (retirada)" : "");
    turns.replaceChildren();
    const actions = rdEl("div", null, "code-actions"), rename = rdEl("button", "Renombrar", "secondary"), retire = rdEl("button", current.retiredUtc ? "Restaurar" : "Retirar", "secondary");
    rename.type = retire.type = "button"; actions.append(rename, retire);
    rename.addEventListener("click", async () => {
      const name = prompt("Nuevo título", current.title); if (!name) return;
      const r = await post(`/api/sessions/${current.id}/rename`, { expectedRevision: current.revision, title: name });
      if (r.outcome.kind === "ok") { current = r.value; renderSession(); void loadSessions(); } else phase.textContent = r.outcome.message;
    });
    retire.addEventListener("click", async () => {
      const r = await post(`/api/sessions/${current.id}/${current.retiredUtc ? "restore" : "retire"}`, { expectedRevision: current.revision });
      if (r.outcome.kind === "ok") { current = r.value; renderSession(); void loadSessions(); } else phase.textContent = r.outcome.message;
    });
    if (current.retiredUtc) {
      const purge = rdEl("button", "Borrar definitivamente", "secondary"); purge.type = "button";
      purge.addEventListener("click", async () => {
        if (!confirm("Borrar esta conversación no se puede deshacer. Los documentos y sus evidencias no cambian. ¿Continuar?")) return;
        const r = await post(`/api/sessions/${current.id}/purge`, { expectedRevision: current.revision });
        phase.textContent = r.outcome.kind === "ok" ? r.value.notice : r.outcome.message;
        if (r.outcome.kind === "ok") { current = null; title.textContent = "Elige o crea una conversación"; turns.replaceChildren(); lock(false); void loadSessions(); }
      });
      actions.append(purge, rdEl("span", " Retirar solo la oculta; restaurarla la recupera tal cual.", "compact muted"));
    }
    turns.append(actions);
    for (const t of current.turns) turns.append(renderTurn(t));
    lock(false);
  }

  function renderTurn(t) {
    const box = rdEl("article", null, "reader-turn"), ask = rdEl("p", null, "reader-question"), reuse = rdEl("button", "Usar de nuevo", "secondary"); reuse.type = "button";
    ask.append(rdEl("strong", t.question), rdEl("span", ` · ${turnStateLabel(t.state)}`, "compact muted"));
    // Rellenar no es enviar: el texto queda en la caja para revisarlo.
    reuse.addEventListener("click", () => { question.value = t.question; question.focus(); });
    box.append(ask, reuse);
    if (t.state === "Completed") {
      box.append(rdEl("p", readerStatusLabels[t.status] ?? t.status ?? "", "badge " + (t.citations.length ? "good" : "warning")));
      if (t.answer) box.append(rdEl("p", t.answer));
      else if (t.message) box.append(rdEl("p", t.message, "compact"));
      if (!t.citations.length) box.append(rdEl("p", uxErrorKinds.empty, "compact muted"));
      const cites = rdEl("ul");
      for (const c of t.citations) {
        const li = rdEl("li"), open = rdEl("button", c.unitPath + (c.page ? " · página " + c.page : ""), "secondary citation-button"); open.type = "button";
        open.addEventListener("click", () => void showEvidence(c));
        li.append(open, rdEl("p", c.text, "compact muted")); cites.append(li);
      }
      box.append(cites);
    } else if (t.error) box.append(rdEl("p", t.error, "badge warning"));
    return box;
  }

  async function showEvidence(c) {
    evidence.hidden = false; evidence.replaceChildren(rdEl("h2", "Evidencia"), rdEl("p", "Verificando el original…", "compact muted"));
    const close = rdEl("button", "Cerrar vista", "secondary"); close.type = "button";
    // Cerrar la vista no cancela ni borra nada.
    close.addEventListener("click", () => { evidence.hidden = true; question.focus(); });
    const r = await uxFetch(`/api/evidence/${encodeURIComponent(c.resultId)}/${encodeURIComponent(c.id)}`);
    evidence.replaceChildren(rdEl("h2", "Evidencia"), close);
    if (r.outcome.kind !== "ok") { evidence.append(rdEl("p", r.outcome.message, "badge bad"), rdEl("p", c.text, "compact")); close.focus(); return; }
    const where = r.value.page ? "Página " + r.value.page : r.value.byteOffset !== undefined ? `Bytes ${r.value.byteOffset}+${r.value.byteLength}` : "";
    evidence.append(rdEl("h3", r.value.unitPath ?? c.unitPath), rdEl("p", "Original verificado " + where, "badge good"), rdEl("pre", r.value.text ?? c.text));
    close.focus();
  }

  async function openSession(id) {
    const r = await uxFetch("/api/sessions/" + encodeURIComponent(id));
    if (r.outcome.kind !== "ok") { phase.textContent = r.outcome.message; return; }
    current = r.value; phase.textContent = ""; renderSession(); question.focus();
  }

  async function ask(requestId, text) {
    const controller = new AbortController();
    sending = { requestId, text, controller, stopping: false }; lock(true);
    phase.textContent = "Enviando…";
    const r = await post(`/api/sessions/${current.id}/ask`, { requestId, question: text, mode: mode.value }, controller.signal);
    const job = sending; sending = null;
    if (job.stopping || r.outcome.kind === "aborted") return confirmCancellation(job);
    if (r.status === null) return resolveUncertain(job);
    lock(false);
    if (r.outcome.kind !== "ok") { phase.textContent = r.outcome.message; if (r.outcome.kind === "quota") offerResend(job, "Reenviar cuando termine"); return void openSessionKeep(); }
    phase.textContent = r.value.replayed ? "Esta pregunta ya se había enviado; se muestra el resultado guardado." : "";
    question.value = "";
    await openSessionKeep();
  }
  async function openSessionKeep() { const r = await uxFetch("/api/sessions/" + encodeURIComponent(current.id)); if (r.outcome.kind === "ok") { current = r.value; const p = phase.textContent; renderSession(); phase.textContent = p; } void loadSessions(); }

  async function confirmCancellation(job) {
    phase.textContent = "Cancelación solicitada…";
    for (let attempt = 0; attempt < 8; attempt++) {
      const r = await uxFetch(`/api/sessions/${current.id}/turns/${job.requestId}`);
      const outcome = cancellationOutcome(r.status === 200 ? r.value : r.status === 404 ? null : { state: "Running" });
      phase.textContent = outcome.text;
      if (outcome.final) break;
      await new Promise(resolve => setTimeout(resolve, 400));
    }
    lock(false); await openSessionKeep();
  }
  async function resolveUncertain(job) {
    phase.textContent = uxErrorKinds.uncertain + " Comprobando…";
    const r = await uxFetch(`/api/sessions/${current.id}/turns/${job.requestId}`);
    const decision = uncertainResolution(r.status, r.value);
    phase.textContent = decision.text; lock(false);
    if (decision.action === "show") return void openSessionKeep();
    if (decision.action === "resend") return offerResend(job, "Reenviar");
    const check = rdEl("button", "Comprobar de nuevo", "secondary"); check.type = "button";
    check.addEventListener("click", () => { check.remove(); void resolveUncertain(job); }); phase.append(" ", check);
  }
  function offerResend(job, label) {
    const again = rdEl("button", label, "secondary"); again.type = "button";
    again.addEventListener("click", () => { again.remove(); void ask(job.requestId, job.text); }); phase.append(" ", again);
  }

  let hintTimer = null;
  question.addEventListener("input", () => { clearTimeout(hintTimer); hintTimer = setTimeout(() => void suggest(), 250); });
  async function suggest() {
    const word = lastWord(question.value); hints.replaceChildren();
    if (word.length < 2) return;
    const r = await uxFetch("/api/library/suggest?prefix=" + encodeURIComponent(word) + "&limit=6");
    if (r.outcome.kind !== "ok" || !r.value.items?.length || lastWord(question.value) !== word) return;
    hints.append(rdEl("span", "Sugerencias (completan, no responden): ", "compact muted"));
    for (const s of r.value.items) {
      const b = rdEl("button", s.text, "secondary"); b.type = "button"; b.title = "De " + s.kind;
      b.addEventListener("click", () => { question.value = replaceLastWord(question.value, s.text); hints.replaceChildren(); question.focus(); });
      hints.append(b);
    }
  }

  form.addEventListener("submit", event => {
    event.preventDefault();
    if (sending || !current) return; // doble clic o Enter repetido: no hay segunda petición
    const text = question.value.trim(); if (!text) { phase.textContent = "Escribe una pregunta."; return; }
    void ask(newRequestId(), text);
  });
  question.addEventListener("keydown", event => { if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) { event.preventDefault(); form.requestSubmit(); } });
  stop.addEventListener("click", () => { if (sending) { sending.stopping = true; phase.textContent = "Cancelación solicitada…"; sending.controller.abort(); } });
  newButton.addEventListener("click", async () => {
    const r = await post("/api/sessions", {});
    if (r.outcome.kind !== "ok") { status.textContent = r.outcome.message; return; }
    current = r.value; renderSession(); void loadSessions(); question.focus();
  });
  let searchTimer = null;
  search.addEventListener("input", () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => { sessionsPage = 1; void loadSessions(); }, 250); });
  showRetired.addEventListener("change", () => { sessionsPage = 1; void loadSessions(); });
  await loadSessions();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("reader-root")) void startReader(document.getElementById("reader-root"));
if (typeof module !== "undefined") module.exports = { lastWord, replaceLastWord, readerModes, newRequestId, turnStateLabel, cancellationOutcome, uncertainResolution };
