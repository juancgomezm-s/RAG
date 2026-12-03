"use strict";
// F7-H1: pantalla Preguntar. Una caja de pregunta, la respuesta con fuentes numeradas y las conversaciones propias.
// No hay modos ni parámetros: el servidor elige el mejor modo disponible. Reutiliza el ciclo de envío sin duplicados del lector.
(async function () {
  const root = document.getElementById("ask-root");
  if (!root) return;
  const el = window.ragEl;
  const product = await window.ragProduct;
  const intro = document.getElementById("ask-intro");
  const phase = el("p", { class: "compact muted", role: "status", "aria-live": "polite" });

  if (!product) { root.append(el("p", { class: "product-notice warning", text: "No se pudo conectar con RAG. Recarga la página." })); return; }
  const pointsStatus = await fetch("/api/points-example/status", { cache: "no-store" }).then(r => r.ok ? r.json() : null).catch(() => null);
  if (intro) intro.textContent = pointsStatus?.enabled ? "Pregunta sobre los documentos disponibles o los puntos del ejemplo ficticio." : product.answers.description;
  if (!product.library.configured || !product.library.published) {
    root.append(el("section", { class: "panel empty-state" },
      el("h2", { text: "Aún no hay documentos para consultar" }),
      product.can.documents
        ? el("p", {}, "Empieza subiendo tus documentos en ", el("a", { href: "/documents.html", text: "Documentos" }), ".")
        : el("p", { text: "Cuando se publiquen documentos podrás preguntar aquí." })));
    if (!pointsStatus?.enabled) return;
  }

  let current = null, sending = null;
  const form = el("form", { class: "ask-form panel" });
  const question = el("textarea", { id: "ask-question", rows: "3", maxlength: "2048", placeholder: "Escribe tu pregunta. Por ejemplo: ¿en cuántos días se reportan los viáticos?" });
  const send = el("button", { type: "submit", text: "Preguntar" });
  const stop = el("button", { type: "button", class: "secondary", text: "Detener", disabled: true });
  form.append(el("label", { for: "ask-question", text: "Tu pregunta" }), question, el("div", { class: "ask-actions" }, send, stop, phase));

  const thread = el("section", { class: "ask-thread", "aria-label": "Conversación", "aria-live": "polite" });
  const side = el("aside", { class: "ask-side panel", "aria-label": "Conversaciones" });
  const list = el("ul", { class: "ask-sessions" });
  const fresh = el("button", { type: "button", class: "secondary", text: "Nueva conversación" });
  side.append(el("h2", { text: "Tus conversaciones" }), fresh, list);
  root.append(el("div", { class: "ask-layout" }, el("div", { class: "ask-main" }, form, thread), side));

  function post(path, body, signal) { return uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal }); }
  function lock(on) { question.disabled = send.disabled = fresh.disabled = on; stop.disabled = !on; }

  async function loadSessions() {
    const r = await uxFetch("/api/sessions?pageSize=12");
    list.replaceChildren();
    if (r.outcome.kind !== "ok") { list.append(el("li", { class: "compact muted", text: r.outcome.message })); return; }
    for (const s of r.value.items) {
      const open = el("button", { type: "button", class: "link-button", "aria-current": current?.id === s.id ? "true" : null, text: s.title });
      open.addEventListener("click", () => void openSession(s.id));
      list.append(el("li", {}, open));
    }
    if (!r.value.items.length) list.append(el("li", { class: "compact muted", text: "Aún no tienes conversaciones." }));
  }

  function citationList(view) {
    if (!view.citations.length) return null;
    const ol = el("ol", { class: "ask-sources" });
    for (const c of view.citations) {
      const li = el("li", { id: null });
      if (c.withheld) { li.append(el("span", { class: "muted", text: "Fuente que ya no puedes consultar." })); ol.append(li); continue; }
      const more = el("button", { type: "button", class: "link-button", text: "Ver el pasaje completo" });
      const detail = el("div", { class: "ask-source-detail", hidden: true });
      more.addEventListener("click", () => void toggleEvidence(c, detail, more));
      li.append(el("p", { class: "ask-source-place" }, el("strong", { text: citationPlace(c) })), el("blockquote", { text: c.quote }), more, detail);
      ol.append(li);
      void showFigures(c, li, view.question);
    }
    return el("div", {}, el("h3", { text: view.answer ? "Fuentes" : "Pasajes" }), ol);
  }

  async function showFigures(citation, host, text) {
    const base = `/api/evidence/${encodeURIComponent(citation.resultId)}/${encodeURIComponent(citation.id)}`;
    const result = await uxFetch(base + "/figures?query=" + encodeURIComponent(text || ""));
    if (!host.isConnected) return;
    if (result.outcome.kind !== "ok") { if (citation.page) host.append(el("p", { class: "muted", text: "Ilustración no disponible para esta cita." })); return; }
    for (const figure of (result.value.figures || []).slice(0, 4)) {
      const image = new URL(figure.imageUrl, location.origin);
      if (image.origin !== location.origin || !image.pathname.startsWith(base + "/")) continue;
      const img = el("img", { src: image.href, alt: figure.caption || citation.document, class: "product-figure" });
      const box = el("figure", {}, img, el("figcaption", { text: `${citation.document} · página ${figure.page}` }));
      img.addEventListener("error", () => box.replaceChildren(el("p", { class: "muted", text: "Ilustración no disponible para esta cita." })));
      host.append(box);
    }
  }

  // The same bounded resolver as Consulta. Names never enter a documentary session or inference.
  async function askPoints(text, choice) {
    if (sending) return;
    const job = { controller: new AbortController(), stopping: false }; sending = job; lock(true);
    const host = el("div"), evidence = el("aside", { class: "panel" });
    thread.replaceChildren(host, evidence); phase.textContent = "Consultando la fuente de puntos.";
    try {
      const value = await window.pointsQuery.read(text, choice, job.controller.signal);
      if (sending !== job || job.stopping) return;
      phase.textContent = window.pointsQuery.render(value, host, evidence,
        () => thread.contains(host) && !sending, selected => void askPoints(text, selected));
    } catch (error) {
      host.replaceChildren(); evidence.replaceChildren();
      phase.textContent = job.stopping ? "Consulta interrumpida; no se muestran datos pendientes." : "Fuente de puntos no disponible. Intenta de nuevo.";
    } finally { if (sending === job) { sending = null; lock(false); if (job.stopping) phase.textContent = "Consulta interrumpida; no se muestran datos pendientes."; } }
  }

  async function toggleEvidence(c, detail, button) {
    if (!detail.hidden) { detail.hidden = true; button.textContent = "Ver el pasaje completo"; return; }
    detail.hidden = false; button.textContent = "Ocultar el pasaje"; detail.replaceChildren(el("p", { class: "compact muted", text: "Abriendo…" }));
    const r = await uxFetch(`/api/evidence/${encodeURIComponent(c.resultId)}/${encodeURIComponent(c.id)}`);
    if (r.outcome.kind !== "ok") { detail.replaceChildren(el("p", { class: "product-notice warning", text: r.outcome.message })); return; }
    const children = [el("pre", { class: "ask-passage", text: r.value.text ?? c.quote })];
    if (r.value.link) children.push(el("p", {}, el("a", { href: r.value.link, target: "_blank", rel: "noopener", text: "Abrir el documento original" })));
    detail.replaceChildren(...children);
  }

  function renderTurn(turn) {
    const view = describeTurn(turn, { generation: product.answers.generation });
    const box = el("article", { class: "ask-turn ask-" + view.state });
    box.append(el("p", { class: "ask-asked" }, el("span", { class: "visually-hidden", text: "Pregunta: " }), turn.question));
    const body = el("div", { class: "ask-reply" });
    body.append(el("p", { class: view.answer ? "ask-title" : "ask-title muted", text: view.title }));
    if (view.answer) body.append(el("div", { class: "ask-answer", text: view.answer }));
    const sources = citationList({ ...view, question: turn.question });
    if (sources) body.append(sources);
    box.append(body);
    return box;
  }

  function renderSession() {
    thread.replaceChildren();
    if (!current) return;
    for (const turn of [...current.turns].reverse()) thread.append(renderTurn(turn));
  }

  async function openSession(id) {
    if (sending) return;
    const r = await uxFetch("/api/sessions/" + encodeURIComponent(id));
    if (r.outcome.kind !== "ok") { phase.textContent = r.outcome.message; return; }
    current = r.value; renderSession(); void loadSessions(); question.focus();
  }

  async function ensureSession(text) {
    if (current && !current.retiredUtc) return true;
    const r = await post("/api/sessions", { title: text.length > 60 ? text.slice(0, 57) + "…" : text });
    if (r.outcome.kind !== "ok") { phase.textContent = r.outcome.message; return false; }
    current = r.value; return true;
  }

  async function ask(requestId, text) {
    if (!(await ensureSession(text))) return;
    const controller = new AbortController();
    sending = { requestId, text, controller, stopping: false }; lock(true);
    phase.textContent = "Buscando en los documentos…";
    thread.prepend(renderTurn({ question: text, state: "Running", citations: [] }));
    const r = await post(`/api/sessions/${current.id}/ask`, { requestId, question: text }, controller.signal);
    const job = sending; sending = null; lock(false);
    if (job.stopping || r.outcome.kind === "aborted") {
      const check = await uxFetch(`/api/sessions/${current.id}/turns/${job.requestId}`);
      phase.textContent = cancellationOutcome(check.status === 200 ? check.value : null).text;
    } else if (r.status === null) {
      const check = await uxFetch(`/api/sessions/${current.id}/turns/${job.requestId}`);
      phase.textContent = uncertainResolution(check.status, check.value).text;
    } else if (r.outcome.kind !== "ok") phase.textContent = r.outcome.kind === "quota" ? "Hay otra consulta en curso. Inténtalo de nuevo en unos segundos." : r.outcome.message;
    else { phase.textContent = ""; question.value = ""; }
    await openSession(current.id);
  }

  form.addEventListener("submit", (event) => {
    event.preventDefault();
    if (sending) return;
    const text = question.value.trim();
    if (!text) { phase.textContent = "Escribe una pregunta."; question.focus(); return; }
    if (window.pointsQuery?.matches(text)) void askPoints(text);
    else void ask(newRequestId(), text);
  });
  question.addEventListener("keydown", (event) => { if (event.key === "Enter" && !event.shiftKey) { event.preventDefault(); form.requestSubmit(); } });
  stop.addEventListener("click", () => { if (sending) { sending.stopping = true; sending.controller.abort(); } });
  fresh.addEventListener("click", () => { if (sending) return; current = null; renderSession(); void loadSessions(); phase.textContent = ""; question.focus(); });
  await loadSessions();
  question.focus();
})();
