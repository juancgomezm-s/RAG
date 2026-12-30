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

  let current = null, sending = null, navigation = 0, listing = 0, rendering = 0;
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
    const ticket = ++listing;
    const r = await uxFetch("/api/sessions?pageSize=12");
    if (ticket !== listing) return;
    if (r.outcome.kind !== "ok") { list.replaceChildren(el("li", { class: "compact muted", text: r.outcome.message })); return; }
    const focused = list.contains(document.activeElement) ? document.activeElement : null;
    const existing = new Map([...list.children].filter(li => li.dataset.sessionId).map(li => [li.dataset.sessionId, li]));
    const keep = new Set();
    for (const [index, session] of r.value.items.entries()) {
      let li = existing.get(session.id);
      if (!li) {
        const open = el("button", { type: "button", class: "link-button" });
        open.addEventListener("click", () => void openSession(session.id));
        li = el("li", {}, open); li.dataset.sessionId = session.id;
      }
      const open = li.firstElementChild;
      open.textContent = session.title;
      if (current?.id === session.id) open.setAttribute("aria-current", "true");
      else open.removeAttribute("aria-current");
      if (list.children[index] !== li) list.insertBefore(li, list.children[index] || null);
      keep.add(li);
    }
    for (const li of [...list.children]) if (!keep.has(li)) li.remove();
    if (!r.value.items.length) list.append(el("li", { class: "compact muted", text: "Aún no tienes conversaciones." }));
    // Restore only focus lost by this synchronous list reorder, never focus after a network wait.
    if (focused?.isConnected && document.activeElement === document.body) focused.focus({ preventScroll: true });
  }

  function citationList(view) {
    const card=view.sourcePage;
    const citations=view.citations.filter(c=>!c.walkthrough&&!(card?.citation&&c.resultId===card.citation.resultId&&c.id===card.citation.id));
    if (!citations.length) return null;
    const ol = el("ol", { class: "ask-sources" });
    for (const c of citations) {
      const li = el("li", { id: null });
      if (c.withheld) { li.append(el("span", { class: "muted", text: "Fuente que ya no puedes consultar." })); ol.append(li); continue; }
      const more = el("button", { type: "button", class: "link-button", text: "Ver el pasaje completo" });
      const detail = el("div", { class: "ask-source-detail", hidden: true });
      more.addEventListener("click", () => void toggleEvidence(c, detail, more));
      if (c.queryWordMatch === false) li.append(el("p", {class:"muted",text:"Coincidencia sin confirmar para esta pregunta."}));
      li.dataset.citation = c.resultId + "/" + c.id;
      const correct = product.can.remember && !c.code ? el("a", { class: "ask-correct", href: "/memory.html#corregir=" + encodeURIComponent(c.resultId + "/" + c.id), text: "Corregir un dato" }) : null;
      li.append(el("p", { class: "ask-source-place" }, el("strong", { text: citationPlace(c) })), el("p", { class: "compact muted", text: "Extracto del pasaje" }), el("blockquote", { text: c.quote }), more, correct, detail);
      ol.append(li);
      if (!card?.citation && !c.code && c.queryWordMatch !== false) void showFigures(c, li, view.question);
    }
    if (view.state === "unverified") return el("details", {class:"ask-unverified-candidates"},
      el("summary", {text:`Revisar coincidencias no confirmadas (${citations.length})`}),ol);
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
    const job = { kind: "points", controller: new AbortController(), stopping: false }; ++navigation; sending = job; lock(true);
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

  // Lo que el equipo ya anotó sobre la pregunta y las correcciones de los pasajes citados. Se pide al mostrar la respuesta, no se
  // guarda en la conversación: una nota puede cambiar o cerrarse después.
  async function showTeam(turn, view, host, box) {
    const cited = view.citations.filter((c) => !c.withheld && !c.code).slice(0, 20).map((c) => c.resultId + "/" + c.id);
    const r = await post("/api/team-memory/relevant", { pregunta: turn.question, citas: cited });
    if (!host.isConnected || r.outcome.kind !== "ok") return;
    const { correcciones, notas, masNotas, aviso } = r.value;
    const open = (entry, text) => el("a", { href: "/memory.html#entrada=" + encodeURIComponent(entry.id), text });
    const signed = (entry) => `${entry.por.nombre}${entry.por.agente ? " con " + entry.por.agente : ""}, ${new Date(entry.actualizado).toLocaleDateString("es", { dateStyle: "medium" })}`;
    if (correcciones.length) host.append(el("div", { class: "product-notice warning ask-corrections" }, el("h3", { text: "El equipo corrigió datos de estos documentos" }),
      el("ul", {}, ...correcciones.map((c) => el("li", {}, el("strong", { text: c.documento }), `: donde dice «${c.dice}» debe decir «${c.debeDecir}». ${c.motivo} `, open(c, "Ver la corrección"), el("span", { class: "compact", text: " · " + signed(c) }))))));
    for (const c of correcciones) for (const n of c.fuentes) for (const li of box.querySelectorAll(".ask-sources > li")) if (li.dataset.citation === cited[n - 1])
      li.querySelector("blockquote").after(el("p", { class: "ask-corrected", text: `Corregido por el equipo: «${c.debeDecir}», no «${c.dice}».` }));
    if (notas.length) host.append(el("details", { class: "ask-notes", open: true }, el("summary", { text: "Lo que el equipo ya anotó" }),
      el("ul", {}, ...notas.map((n) => el("li", {}, open(n, n.titulo), n.certeza === "hipotesis" ? el("span", { class: "doc-badge hidden-doc", text: "Hipótesis" }) : null,
        n.porRevisar ? el("span", { class: "doc-badge hidden-doc", text: "Por revisar" }) : null, n.cuerpo ? el("p", { class: "ask-note-body", text: n.cuerpo }) : null, el("p", { class: "compact muted", text: `${n.proyecto} · ${signed(n)}` })))),
      masNotas ? el("p", { class: "compact muted" }, `Hay ${masNotas} más en `, el("a", { href: "/memory.html", text: "Memoria del equipo" }), ".") : null));
    if (aviso) host.append(el("p", { class: "compact muted", text: aviso }));
  }

  async function toggleEvidence(c, detail, button) {
    if (!detail.hidden) { detail.hidden = true; button.textContent = button.dataset.closedLabel || "Ver el pasaje completo"; return; }
    if (!button.dataset.closedLabel) button.dataset.closedLabel = button.textContent;
    detail.hidden = false; button.textContent = "Ocultar el pasaje"; detail.replaceChildren(el("p", { class: "compact muted", text: "Abriendo…" }));
    const locator = c.sourcePage && typeof c.sourcePage === "object"
      ? `?sourcePage=${encodeURIComponent(c.sourcePage.page)}&sourceVersion=${encodeURIComponent(c.sourcePage.sourceSha256)}` : "";
    const url = c.code ? `/api/sessions/${encodeURIComponent(c.sessionId)}/turns/${encodeURIComponent(c.requestId)}/code-evidence/${encodeURIComponent(c.id)}`
      : `/api/evidence/${encodeURIComponent(c.resultId)}/${encodeURIComponent(c.id)}` + locator;
    const r = await uxFetch(url);
    if (r.outcome.kind !== "ok") { detail.replaceChildren(el("p", { class: "product-notice warning", text: r.outcome.message })); return; }
    const children = [el("pre", { class: "ask-passage", text: r.value.text ?? c.quote })];
    if (r.value.link) children.push(el("p", {}, el("a", { href: r.value.link, target: "_blank", rel: "noopener", text: "Abrir el documento original" })));
    // Only a fresh, access-checked evidence response supplies origin metadata; never session history.
    const wiki = r.value.wikipedia;
    if (wiki && Number.isSafeInteger(wiki.oldId) && wiki.oldId > 0) {
      let verified = false;
      try {
        const url = new URL(wiki.url);
        verified = url.origin === "https://es.wikipedia.org" && url.pathname === "/w/index.php" && !url.username && !url.password
          && url.search === `?oldid=${wiki.oldId}` && decodeURIComponent(url.hash.slice(1)) === wiki.section;
      } catch { /* A malformed origin is never rendered as a link. */ }
      if (verified) {
        children.push(el("p", { class: "ask-native-source" }, el("a", { href: wiki.url, target: "_blank", rel: "noopener noreferrer", text: `${wiki.title} · revisión ${wiki.oldId}` })));
        children.push(el("p", { class: "compact muted", text: `${wiki.attribution} · ${wiki.license}` }));
        const figure = wiki.figure;
        // Metadata is fetched again with the citation, not cached in history. An unconfirmed match never loads a figure.
        if (c.queryWordMatch !== false && figure && /^[a-f0-9]{64}$/.test(figure.id) && ["original", "thumbnail"].includes(figure.variant)) {
          const src = `/api/evidence/${encodeURIComponent(c.resultId)}/${encodeURIComponent(c.id)}/wikipedia/figures/${figure.id}`;
          const img = el("img", { src, alt: figure.caption || wiki.title, class: "product-figure" });
          const variant = figure.variant === "original" ? "Original" : "Miniatura";
          const box = el("figure", { class: "ask-wikipedia-figure" }, img,
            el("figcaption", { text: `${variant} ${figure.width}×${figure.height} · ${figure.commonsFile} · ${figure.author} · ${figure.license}` }),
            el("p", { class: "compact muted", text: figure.commonsUrl }));
          if (figure.credit) box.append(el("p", { class: "compact muted", text: figure.credit }));
          img.addEventListener("error", () => box.replaceChildren(el("p", { class: "muted", text: "Ilustración no disponible para esta cita." })));
          children.push(box);
        }
      }
    }
    detail.replaceChildren(...children);
  }

  const TEAM_TURNS = 5;
  function renderTurn(turn, position = TEAM_TURNS) {
    const view = describeTurn(turn, { generation: product.answers.generation });
    const box = el("article", { class: "ask-turn ask-" + view.state });
    box.append(el("p", { class: "ask-asked" }, el("span", { class: "visually-hidden", text: "Pregunta: " }), turn.question));
    const body = el("div", { class: "ask-reply" });
    body.append(el("p", { class: view.answer ? "ask-title" : "ask-title muted", text: view.title }));
    const team = turn.state === "Completed" && !turn.withheld && position < TEAM_TURNS ? el("div", { class: "ask-team", "aria-live": "off" }) : null;
    if (team) { body.append(team); void Promise.resolve().then(() => showTeam(turn, view, team, box)); }
    if (view.answer) body.append(el("div", { class: "ask-answer", text: view.answer }));
    const card = turn.withheld || turn.state !== "Completed" ? null : turn.sourcePage;
    let cardRendered = false;
    if (card?.state === "Ambiguous" && !card.citation) body.append(el("p", { class: "product-notice", text: card.message }));
    if (card?.state === "NoVerifiedIllustration" && !card.fields?.length && !card.passages?.length)
      body.append(el("p", { class: "product-notice", text: "Ilustración no disponible para esta ficha." }));
    if (card?.citation && card.origin && window.renderSourcePageAnswer) {
      const area = el("div", { class: "ask-product-card" }), epoch = rendering;
      let building = true;
      window.renderSourcePageAnswer({ area, answer: card, compact: true,
        element: (tag, text, cls) => el(tag, { text, class: cls }),
        isCurrent: () => rendering === epoch && (building || thread.contains(area)),
        openEvidence: () => {
          if (!thread.contains(area)) return;
          let detail = area.querySelector(".ask-source-detail");
          if (!detail) { detail = el("div", { class: "ask-source-detail", hidden: true }); area.append(detail); }
          const citation = card.citation.page == null ? { ...card.citation, sourcePage: card.origin } : card.citation;
          void toggleEvidence(citation, detail, area.querySelector("button"));
        } });
      if (area.childElementCount) { body.append(area); cardRendered = true; }
      building = false;
    }
    const sources = citationList({ ...view, citations:view.citations.map(c=>({...c,sessionId:current.id,requestId:turn.requestId})),question: turn.question, sourcePage: cardRendered ? card : null });
    if (sources) body.append(sources);
    if(view.citations.some(c=>!c.withheld&&!c.code)&&window.renderVisualWalkthrough){
      const visual=el("div",{class:"ask-walkthroughs"}),epoch=rendering;body.append(visual);
      void window.renderVisualWalkthrough({area:visual,citations:view.citations.filter(c=>!c.withheld&&!c.code),compact:true,canIngest:false,
        isCurrent:()=>rendering===epoch&&thread.contains(visual),
        api:async url=>{const r=await uxFetch(url,{cache:"no-store"});if(r.outcome.kind!=="ok")throw new Error("Recorrido no disponible.");return r.value;},
        element:(tag,text,cls)=>el(tag,{text,class:cls})});
    }
    const web = webList(view.web);
    if (web) body.append(web);
    else if (product.web?.enabled && turn.state === "Completed" && !view.answer && turn.requestId) {
      const again = el("button", { type: "button", class: "secondary", text: "Buscar también en la web" });
      again.addEventListener("click", () => { if (!sending) void ask(newRequestId(), turn.question, true); });
      body.append(el("p", { class: "compact" }, again));
    }
    if (product.can.quality && turn.state === "Completed" && !turn.withheld) {
      // La pregunta viaja por la sesión del navegador, no por la dirección.
      const keep = el("button", { type: "button", class: "link-button", text: "Guardar en el banco de preguntas" });
      keep.addEventListener("click", () => {
        const cited = view.state === "unverified" ? [] : view.citations.filter((c) => !c.withheld && !c.code && c.queryWordMatch !== false);
        sessionStorage.setItem("rag.quality.draft", JSON.stringify({ question: turn.question, documents: [...new Set(cited.map((c) => c.document))].slice(0, 10) }));
        location.assign("/quality.html");
      });
      body.append(el("p", { class: "compact ask-keep" }, keep));
    }
    box.append(body);
    return box;
  }

  // F8-W: resultados web aparte de los documentos, con enlace y aviso; nunca como respuesta.
  function webList(web) {
    if (!web) return null;
    const blocked = web.status === "blocked";
    const box = el("section", { class: "ask-web", "aria-label": blocked ? "Estado de la búsqueda web" : "Resultados de la web" });
    box.append(el("h3", { text: blocked ? "Búsqueda web no realizada" : "De la web · " + web.provider }));
    if (!web.results.length) { box.append(el("p", { class: web.status === "failed" ? "product-notice warning" : "compact muted", text: web.message })); return box; }
    box.append(el("p", { class: "compact muted", text: "No proceden de tus documentos. Comprueba la fuente antes de usarlos" + (web.retrieved ? ` (consultado ${web.retrieved}).` : ".") }));
    const ol = el("ol", { class: "ask-web-results" });
    for (const r of web.results) {
      ol.append(el("li", {},
        el("p", { class: "ask-source-place" }, el("a", { href: r.url, target: "_blank", rel: "noopener noreferrer nofollow", text: r.title })),
        el("p", { class: "compact muted", text: r.host + (r.published ? " · " + r.published : "") }),
        r.snippet ? el("blockquote", { text: r.snippet }) : null));
    }
    box.append(ol);
    return box;
  }

  function renderSession() {
    ++rendering;
    thread.replaceChildren();
    if (!current) return;
    for (const [position, turn] of [...current.turns].reverse().entries()) thread.append(renderTurn(turn, position));
  }

  async function openSession(id) {
    if (sending) return;
    const ticket = ++navigation;
    const r = await uxFetch("/api/sessions/" + encodeURIComponent(id));
    if (ticket !== navigation || sending) return;
    if (r.outcome.kind !== "ok") { phase.textContent = r.outcome.message; return; }
    current = r.value; renderSession(); void loadSessions();
  }

  async function ensureSession(job) {
    if (job.sessionId) return true;
    phase.textContent = "Creando la conversación.";
    // Stop suppresses the question, but does not pretend to undo a create already sent to the server.
    // Await its confirmation so an acknowledged session can be reused rather than duplicated.
    const r = await post("/api/sessions", { title: job.text.length > 60 ? job.text.slice(0, 57) + "…" : job.text });
    if (sending !== job) return false;
    if (r.outcome.kind !== "ok" || typeof r.value.id !== "string") {
      phase.textContent = r.outcome.message || "No se pudo confirmar la creación de la conversación. Revisa tus conversaciones antes de repetir.";
      return false;
    }
    job.sessionId = r.value.id; job.created = true;
    current = r.value; renderSession();
    return true;
  }

  async function refreshSession(job) {
    const r = await uxFetch("/api/sessions/" + encodeURIComponent(job.sessionId));
    if (sending !== job || navigation !== job.navigation) return;
    if (r.outcome.kind !== "ok") {
      phase.textContent += " No se pudo actualizar la conversación: " + r.outcome.message;
      return;
    }
    current = r.value; renderSession();
  }

  async function ask(requestId, text, web) {
    if (sending) return;
    const job = { kind: "document", requestId, text, web: web === true, sessionId: current && !current.retiredUtc ? current.id : null,
      navigation: ++navigation, controller: new AbortController(), stopping: false, askStarted: false };
    sending = job; lock(true); // Reserve before the first await, including conversation creation.
    try {
      if (!(await ensureSession(job))) return;
      if (job.stopping) { phase.textContent = "Conversación creada; no se envió la pregunta. El borrador se conserva."; return; }
      phase.textContent = job.web ? "Buscando en los documentos y en la web…" : "Buscando en los documentos…";
      thread.prepend(renderTurn({ question: text, state: "Running", citations: [] }));
      job.askStarted = true;
      const base = "/api/sessions/" + encodeURIComponent(job.sessionId);
      const r = await post(base + "/ask", { requestId: job.requestId, question: job.text, web: job.web }, job.controller.signal);
      if (sending !== job) return;
      if (job.stopping || r.outcome.kind === "aborted") {
        const check = await uxFetch(base + "/turns/" + encodeURIComponent(job.requestId));
        phase.textContent = cancellationOutcome(check.status === 200 ? check.value : null).text;
      } else if (r.status === null) {
        const check = await uxFetch(base + "/turns/" + encodeURIComponent(job.requestId));
        phase.textContent = uncertainResolution(check.status, check.value).text;
      } else if (r.outcome.kind !== "ok") phase.textContent = r.outcome.kind === "quota" ? "Hay otra consulta en curso. Inténtalo de nuevo en unos segundos." : r.outcome.message;
      else { phase.textContent = ""; if (question.value === job.text) question.value = ""; }
      await refreshSession(job);
    } finally {
      if (sending === job) { sending = null; lock(false); void loadSessions(); }
    }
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
  stop.addEventListener("click", () => {
    if (!sending) return;
    sending.stopping = true; sending.controller.abort(); stop.disabled = true;
    phase.textContent = sending.kind === "document" && !sending.askStarted
      ? "Deteniendo el envío; esperando la confirmación de la conversación." : "Comprobando el resultado de la consulta interrumpida.";
  });
  fresh.addEventListener("click", () => { if (sending) return; ++navigation; current = null; renderSession(); void loadSessions(); phase.textContent = ""; question.focus(); });
  const draft = sessionStorage.getItem("rag.ask.draft");
  if (draft !== null) { sessionStorage.removeItem("rag.ask.draft"); question.value = draft; }
  await loadSessions();
  if (document.activeElement === document.body) question.focus();
})();
