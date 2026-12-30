"use strict";
// Calidad: el banco de preguntas y la revisión de los documentos. El servidor hace un trabajo a la vez, de fondo; la pantalla lo
// pide, muestra su avance y su resultado. Nada de esto cambia los documentos.
const qualityTasks = { busqueda: "Midiendo la búsqueda", respuesta: "Midiendo la respuesta completa", revision: "Revisando los documentos" };
const qualityParts = { carpeta: "comparando la carpeta", textos: "leyendo documentos", parecidos: "buscando repetidos", correcciones: "mirando correcciones", preguntas: "pregunta" };
const qualityDays = ["lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo"];
const qualityKinds = [
  { kind: "sin-publicar", title: "Cambios sin publicar", link: ["/documents.html", "Abrir Documentos"] },
  { kind: "vigencia", title: "Vencidos o por vencer", link: ["/documents.html", "Abrir Documentos"] },
  { kind: "repetido", title: "Documentos casi iguales", link: ["/documents.html", "Abrir Documentos"] },
  { kind: "correccion", title: "Correcciones del equipo sin aplicar", link: ["/memory.html", "Abrir Memoria del equipo"] },
  { kind: "ilegible", title: "Documentos sin texto", link: ["/documents.html", "Abrir Documentos"] }
];
function qualityProgress(job) {
  const name = qualityTasks[job.task] ?? job.task;
  if (job.state === "Stopping") return name + ": deteniendo…";
  if (!job.part) return name + "…";
  const part = qualityParts[job.part] ?? job.part, number = (value) => value.toLocaleString("es");
  if (!job.total) return name + ": " + part + "…";
  return name + ": " + part + " " + number(job.part === "preguntas" ? Math.min(job.done + 1, job.total) : job.done) + " de " + number(job.total) + ".";
}
/** Las que no se pudieron medir no cuentan ni a favor ni en contra. */
function qualityScore(run) {
  const measured = run.right + run.wrong;
  if (!measured) return "ninguna pregunta se pudo medir";
  return run.right + " de " + measured + (measured === 1 ? " pregunta bien" : " preguntas bien") + (run.unmeasured ? " (" + run.unmeasured + " sin medir)" : "");
}
function qualityChange(summary) {
  if (!summary.before) return "";
  const parts = [];
  if (summary.better) parts.push(summary.better === 1 ? "1 mejora" : summary.better + " mejoran");
  if (summary.worse) parts.push(summary.worse === 1 ? "1 empeora" : summary.worse + " empeoran");
  return "Antes, " + summary.before.right + " de " + (summary.before.right + summary.before.wrong) + ": " + (parts.length ? parts.join(" y ") : "ninguna cambia de resultado") + "."
    + (summary.changed.length ? " Entre las dos cambiaron " + summary.changed.join(" y ") + "." : "");
}
/** Lo que cambió desde la medición: sus resultados ya no dicen cómo responde RAG ahora. */
function qualityOutdated(summary) {
  return summary.outdated?.length ? "Después de esta medición cambiaron " + summary.outdated.join(" y ") + ". Vuelve a medir para saber cómo responde ahora." : "";
}
function qualityPace(milliseconds) {
  if (milliseconds === null) return "";
  return " · " + (milliseconds < 100 ? "menos de 0,1" : (milliseconds / 1000).toLocaleString("es", { maximumFractionDigits: 1 })) + " s por pregunta";
}
/** Primero lo que empeora, luego lo que está mal; al final lo que va bien. */
function qualityWeight(question) {
  const results = [question.search, question.answer].filter(Boolean);
  if (!question.active) return 5;
  if (results.some((r) => r.change === "Worse")) return 0;
  if (results.some((r) => r.outcome === "mal")) return 1;
  if (!results.length) return 2;
  return results.some((r) => r.outcome === "bien") ? 4 : 3;
}
if (typeof module !== "undefined") module.exports = { qualityProgress, qualityScore, qualityChange, qualityOutdated, qualityPace, qualityWeight };

if (typeof document !== "undefined") (async function () {
  const root = document.getElementById("quality-root");
  if (!root) return;
  const el = window.ragEl;
  const product = await window.ragProduct;
  if (!product?.can?.quality) { root.append(el("p", { class: "product-notice warning", role: "alert", text: "Solo un administrador ve la calidad de una biblioteca." })); return; }
  const post = (path, body) => uxFetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const why = (r) => r.value?.error ?? r.outcome.message;
  const when = (value) => new Date(value).toLocaleString("es", { dateStyle: "medium", timeStyle: "short" });
  const fill = (node, ...children) => node.replaceChildren(...children.flat().filter(Boolean));
  const button = (text, action, attrs) => { const b = el("button", { type: "button", class: "secondary", ...attrs, text }); b.addEventListener("click", () => action(b)); return b; };
  const field = (id, label, input, hint) => el("div", { class: "settings-field" }, el("label", { for: id, text: label }), input, hint ? el("p", { class: "compact muted", id: id + "-hint", text: hint }) : null);
  const section = (id, title, ...nodes) => el("section", { class: "panel doc-section", id, "aria-labelledby": id + "-title" }, el("h2", { id: id + "-title", text: title }), ...nodes);

  const status = el("p", { role: "status", "aria-live": "polite", class: "compact", id: "quality-status" });
  const stop = button("Detener", async (b) => {
    if (!data?.running) return;
    b.disabled = true;
    const r = await post("/api/quality/cancel", { job: data.running.id });
    b.disabled = false;
    if (r.outcome.kind !== "ok") status.textContent = why(r);
    await refresh();
  }, { id: "quality-stop", hidden: true });
  const search = button("Medir la búsqueda", () => begin("busqueda"), { id: "quality-search", class: null });
  const answer = button("Medir la respuesta completa", () => begin("respuesta"), { id: "quality-answer" });
  const review = button("Revisar ahora", () => begin("revision"), { id: "quality-review", class: null });
  const measures = el("div"), editor = el("div"), list = el("div"), findings = el("div"), weekly = el("div");
  root.append(el("div", { class: "settings-actions" }, status, stop),
    section("quality-bank", "Banco de preguntas", el("p", { class: "compact muted", text: "Preguntas cuya respuesta conoces. Mídelas antes y después de publicar documentos o de cambiar el modelo para ver si RAG mejora o empeora. Nunca salen a la web." }),
      measures, el("div", { class: "settings-actions" }, search, answer, button("Añadir una pregunta", () => form(null), { id: "quality-add" })), editor, list),
    section("quality-documents", "Documentos por revisar", el("p", { class: "compact muted", text: "Busca cambios sin publicar, documentos vencidos, casi iguales o sin texto, y correcciones que siguen esperando. Solo avisa: no retira ni cambia nada." }),
      findings, el("div", { class: "settings-actions" }, review)),
    section("quality-weekly", "Revisión semanal", weekly));

  let data = null, timer = 0;
  async function begin(task) {
    for (const b of [search, answer, review]) b.disabled = true;
    const r = await post("/api/quality/start", { task });
    await refresh();
    if (r.outcome.kind !== "ok") status.textContent = why(r);
  }

  // ---------------------------------------------------------------- mediciones y preguntas
  function measure(title, summary) {
    if (!summary.last && !summary.attempt) return null;
    const box = el("div", { class: "quality-measure" }, el("h3", { text: title }));
    if (summary.last) {
      box.append(el("p", {}, el("strong", { text: qualityScore(summary.last) }), " · " + when(summary.last.startedUtc) + qualityPace(summary.milliseconds)));
      const change = qualityChange(summary);
      if (change) box.append(el("p", { class: summary.worse ? "product-notice warning" : "compact", text: change }));
      if (summary.outdated.length) box.append(el("p", { class: "product-notice", text: qualityOutdated(summary) }));
      if (summary.history.length > 2) box.append(el("details", {}, el("summary", { text: "Mediciones anteriores" }), el("ul", { class: "compact" }, ...summary.history.slice(1).map((h) => el("li", { text: when(h.startedUtc) + ": " + qualityScore(h) + (h.scheduled ? ", semanal" : "") })))));
    }
    if (summary.attempt) box.append(el("p", { class: summary.attempt.state === "Cancelled" ? "compact muted" : "product-notice warning", text: "Último intento, " + when(summary.attempt.startedUtc) + ": " + summary.attempt.message }));
    return box;
  }
  const outcomes = { bien: "Bien", mal: "Mal", "sin-medir": "Sin medir" };
  function outcome(name, result) {
    if (!result) return null;
    const badge = result.change === "Worse" ? el("span", { class: "doc-badge hidden-doc", text: "Empeora" }) : result.change === "Better" ? el("span", { class: "doc-badge", text: "Mejora" }) : null;
    return el("p", { class: result.outcome === "mal" ? "quality-bad" : null }, el("strong", { text: name + ": " + outcomes[result.outcome] + ". " }), result.reason, badge ? " " : null, badge,
      result.outcome === "mal" && result.found.length ? el("span", { class: "compact muted", text: " Encontró: " + result.found.slice(0, 4).join(", ") + (result.found.length > 4 ? "…" : "") + "." }) : null);
  }
  function expected(q) {
    if (!q.answerable) return "Los documentos no tienen la respuesta: no debe responder.";
    return [q.documents.length ? "Debe salir de " + q.documents.map((d) => d.path + (d.published ? "" : " (ya no está publicado)")).join(" o ") : null,
      q.texts.length ? "debe decir " + q.texts.map((t) => "«" + t + "»").join(" y ") : null].filter(Boolean).join(" y ").replace(/^d/, "D") + ".";
  }
  function item(q) {
    const actions = el("div", { class: "quality-actions" }, button("Preguntar", () => { sessionStorage.setItem("rag.ask.draft", q.question); location.assign("/ask.html"); }, { class: "link-button" }),
      button("Cambiar", () => form(q), { class: "link-button" }), eraser(q));
    return el("li", { "data-question": q.id }, el("p", { class: "quality-question" }, q.question, q.active ? null : el("span", { class: "doc-badge hidden-doc", text: "En pausa" })), outcome("Búsqueda", q.search), outcome("Respuesta", q.answer),
      el("p", { class: "compact muted", text: expected(q) + (q.note ? " " + q.note : "") }), actions);
  }
  function eraser(q) {
    const box = el("span");
    box.append(button("Borrar", () => {
      const yes = button("Sí, borrar la pregunta", async () => {
        yes.disabled = true;
        const r = await post("/api/quality/questions/delete", { id: q.id, revision: q.revision });
        if (r.outcome.kind !== "ok") { box.replaceChildren(el("span", { role: "alert", class: "compact", text: why(r) })); return; }
        await refresh();
      }, { class: "link-button" });
      box.replaceChildren(el("span", { class: "compact", text: "Se borran también sus resultados. " }), yes); yes.focus();
    }, { class: "link-button" }));
    return box;
  }
  function paintQuestions() {
    const questions = [...data.questions].sort((a, b) => qualityWeight(a) - qualityWeight(b));
    const look = questions.filter((q) => qualityWeight(q) < 4), fine = questions.filter((q) => qualityWeight(q) === 4), paused = questions.filter((q) => !q.active);
    const group = (title, items) => items.length ? el("details", {}, el("summary", { text: title + " (" + items.length + ")" }), el("ul", { class: "quality-list" }, ...items.map(item))) : null;
    if (!questions.length) { fill(list, el("p", { class: "muted", text: "Todavía no hay preguntas. Empieza con diez que la gente haga de verdad. También puedes guardarlas desde Preguntar, debajo de cada respuesta." })); return; }
    fill(list, look.length ? el("ul", { class: "quality-list" }, ...look.map(item)) : null, group("Salen bien", fine), group("En pausa", paused));
    if (!look.length && !fine.length) list.querySelector("details").open = true;
  }

  function form(q, draft) {
    const value = q ?? { question: draft?.question ?? "", answerable: true, documents: (draft?.documents ?? []).map((path) => ({ path, published: true })), texts: [], note: "", active: true };
    const text = el("textarea", { id: "quality-text", rows: "2", maxlength: "2048" }); text.value = value.question;
    const has = el("select", { id: "quality-answerable" }, el("option", { value: "yes", text: "Está en los documentos", selected: value.answerable }), el("option", { value: "no", text: "No está: RAG no debe responder", selected: !value.answerable }));
    let chosen = value.documents.map((d) => d.path);
    const picked = el("ul", { class: "quality-picked" });
    const paint = () => fill(picked, chosen.map((path) => el("li", {}, path + " ", button("Quitar", () => { chosen = chosen.filter((c) => c !== path); paint(); finder.focus(); }, { class: "link-button", "aria-label": "Quitar " + path }))));
    const options = el("datalist", { id: "quality-options" }), finder = el("input", { id: "quality-finder", list: "quality-options", maxlength: "1024", autocomplete: "off", "aria-describedby": "quality-finder-hint" });
    const add = () => { const path = finder.value.trim(); if (path && !chosen.includes(path)) { chosen.push(path); paint(); } finder.value = ""; };
    let wait = 0, asked = 0;
    finder.addEventListener("input", () => {
      clearTimeout(wait);
      if ([...options.children].some((o) => o.value === finder.value)) { add(); return; }
      wait = setTimeout(async () => {
        const ticket = ++asked, r = await uxFetch("/api/documents?list=true&limit=20&filter=" + encodeURIComponent(finder.value.trim()));
        if (ticket === asked && r.outcome.kind === "ok") options.replaceChildren(...(r.value.published ?? []).map((d) => el("option", { value: d.path })));
      }, 250);
    });
    finder.addEventListener("keydown", (event) => { if (event.key === "Enter") { event.preventDefault(); add(); } });
    paint();
    const texts = el("textarea", { id: "quality-texts", rows: "3", "aria-describedby": "quality-texts-hint" }); texts.value = value.texts.join("\n");
    const note = el("input", { id: "quality-note", maxlength: "1000", value: value.note ?? "" });
    const active = el("input", { type: "checkbox", id: "quality-active", checked: value.active });
    const right = el("div", {}, el("div", { class: "settings-field" }, el("label", { for: "quality-finder", text: "Documentos que la responden" }), picked, el("div", { class: "quality-find" }, finder, options, button("Añadir", () => { add(); finder.focus(); })),
      el("p", { class: "compact muted", id: "quality-finder-hint", text: "Escribe parte del nombre y elígelo. Si pones varios, basta con que salga uno." })),
      field("quality-texts", "Qué debe decir la respuesta, una cosa por línea", texts, "Palabras o cifras exactas. Separa con | las formas que también valen: 30 días | un mes."));
    const toggle = () => { right.hidden = has.value === "no"; }; toggle(); has.addEventListener("change", toggle);
    const problem = el("p", { role: "alert", class: "product-notice warning", hidden: true }), save = el("button", { type: "submit", id: "quality-save", text: "Guardar" });
    const box = el("form", { class: "quality-form" }, el("h3", { text: q ? "Cambiar la pregunta" : "Nueva pregunta" }), draft?.documents?.length ? el("p", { class: "product-notice", text: "Estos son los documentos que citó la respuesta. Quita los que no la respondan y añade el que falte." }) : null,
      field("quality-text", "Pregunta", text), field("quality-answerable", "La respuesta", has), right, field("quality-note", "Nota (opcional)", note), q ? el("label", { class: "settings-check" }, active, "Incluirla en las mediciones") : null,
      problem, el("div", { class: "settings-actions" }, save, button("Cancelar", () => editor.replaceChildren())));
    box.addEventListener("submit", async (event) => {
      event.preventDefault(); add(); save.disabled = true; problem.hidden = true;
      const yes = has.value === "yes";
      const r = await post("/api/quality/questions/save", { id: q?.id ?? null, revision: q?.revision ?? null, question: text.value, answerable: yes, documents: yes ? chosen : [], texts: yes ? texts.value.split("\n") : [], note: note.value, active: active.checked });
      save.disabled = false;
      if (r.outcome.kind !== "ok") { problem.textContent = why(r); problem.hidden = false; return; }
      editor.replaceChildren(); await refresh(); status.textContent = "Pregunta guardada."; document.getElementById("quality-add").focus();
    });
    editor.replaceChildren(box); box.scrollIntoView({ block: "nearest" }); text.focus();
  }

  // ---------------------------------------------------------------- documentos
  async function accept(items, accepted) {
    const r = await post("/api/quality/findings/accept", { findings: items.map((f) => ({ key: f.key, stamp: f.stamp })), accepted });
    await refresh();
    if (r.outcome.kind !== "ok") status.textContent = why(r);
  }
  function finding(f) {
    return el("li", { "data-finding": f.kind }, f.document ? el("p", { class: "quality-question" }, f.document, f.new && data.review.last ? el("span", { class: "doc-badge hidden-doc", text: "Nuevo" }) : null) : null,
      f.kind === "repetido" ? el("p", { class: "compact", text: "Con: " + f.others.slice(0, 8).join(", ") + (f.others.length > 8 ? " y " + (f.others.length - 8) + " más" : "") }) : null, el("p", { text: f.detail }),
      el("div", { class: "quality-actions" }, f.kind === "correccion" ? el("a", { href: "/memory.html#entrada=" + encodeURIComponent(f.others[0]), text: "Ver la corrección" }) : null,
        f.acceptedUtc ? button("Volver a avisar", () => accept([f], false), { class: "link-button" }) : button("Está bien así", () => accept([f], true), { class: "link-button" }),
        f.acceptedUtc ? el("span", { class: "compact muted", text: "Lo dio por bueno " + f.acceptedBy + ", " + when(f.acceptedUtc) + "." }) : null));
  }
  function paintFindings() {
    const { last, attempt } = data.review, open = data.review.findings.filter((f) => !f.acceptedUtc), accepted = data.review.findings.filter((f) => f.acceptedUtc);
    const groups = qualityKinds.map((k) => ({ ...k, items: open.filter((f) => f.kind === k.kind) })).filter((k) => k.items.length);
    fill(findings, last ? el("p", { class: "compact", text: "Última revisión: " + when(last.startedUtc) + (last.scheduled ? ", semanal" : "") + ". " + last.message }) : el("p", { class: "muted", text: "Sin revisar todavía." }),
      attempt ? el("p", { class: attempt.state === "Cancelled" ? "compact muted" : "product-notice warning", text: "Último intento, " + when(attempt.startedUtc) + ": " + attempt.message }) : null,
      last && !open.length ? el("p", { text: "No hay nada pendiente de mirar." }) : null,
      groups.map((g) => el("div", { class: "quality-group" }, el("h3", { text: g.title + " (" + g.items.length + ")" }), el("ul", { class: "quality-list" }, ...g.items.slice(0, 20).map(finding)),
        g.items.length > 20 ? el("details", {}, el("summary", { text: "Ver los otros " + (g.items.length - 20) }), el("ul", { class: "quality-list" }, ...g.items.slice(20).map(finding))) : null,
        el("p", { class: "quality-actions" }, el("a", { href: g.link[0], text: g.link[1] }), g.items.length > 3 ? button("Todos están bien así", () => accept(g.items, true), { class: "link-button" }) : null))),
      accepted.length ? el("details", {}, el("summary", { text: "Dados por buenos (" + accepted.length + ")" }), el("p", { class: "compact muted", text: "Vuelven a avisar si el documento cambia." }), el("ul", { class: "quality-list" }, ...accepted.map(finding))) : null);
  }

  // ---------------------------------------------------------------- semana
  function paintWeekly() {
    if (weekly.contains(document.activeElement)) return;
    const s = data.schedule;
    const on = el("input", { type: "checkbox", id: "weekly-on", checked: s.enabled }), questions = el("input", { type: "checkbox", id: "weekly-questions", checked: s.questions });
    const day = el("select", { id: "weekly-day" }, ...qualityDays.map((d, i) => el("option", { value: String(i + 1), text: d, selected: s.day === i + 1 })));
    const hour = el("select", { id: "weekly-hour" }, ...Array.from({ length: 24 }, (_, h) => el("option", { value: String(h), text: h + ":00", selected: s.hour === h })));
    const save = el("button", { type: "submit", text: "Guardar" }), message = el("p", { class: "compact", role: "status", text: s.enabled ? "Próxima: " + when(s.next) + ". Si RAG está cerrado a esa hora, la hace al abrirse." : "Desactivada: solo se revisa cuando lo pides." });
    const box = el("form", {}, el("label", { class: "settings-check" }, on, "Revisar los documentos cada semana"), el("div", { class: "quality-when" }, field("weekly-day", "Día", day), field("weekly-hour", "Hora de este equipo", hour)),
      el("label", { class: "settings-check" }, questions, "Medir también la búsqueda con el banco de preguntas"), message, el("div", { class: "settings-actions" }, save));
    box.addEventListener("submit", async (event) => {
      event.preventDefault(); save.disabled = true;
      const r = await post("/api/quality/schedule", { enabled: on.checked, day: Number(day.value), hour: Number(hour.value), questions: questions.checked });
      save.disabled = false; save.blur();
      if (r.outcome.kind !== "ok") { message.textContent = why(r); return; }
      await refresh();
    });
    weekly.replaceChildren(box);
  }

  // ---------------------------------------------------------------- lectura
  function paintRunning() {
    const running = data.running;
    status.textContent = running ? qualityProgress(running) : "";
    stop.hidden = !running; stop.disabled = running?.state === "Stopping";
    for (const b of [search, answer]) b.disabled = Boolean(running) || !data.published || !data.questions.some((q) => q.active);
    review.disabled = Boolean(running) || !data.published;
    answer.hidden = !data.canMeasureAnswers;
  }
  async function poll() {
    const r = await uxFetch("/api/quality/status");
    if (r.outcome.kind !== "ok") { status.textContent = why(r); timer = setTimeout(poll, 5000); return; }
    // Al pasar de la revisión a las preguntas ya hay resultados que enseñar.
    if (!r.value.running || r.value.running.task !== data.running?.task) { await refresh(); return; }
    data.running = r.value.running; paintRunning(); timer = setTimeout(poll, 1500);
  }
  async function refresh() {
    clearTimeout(timer);
    const r = await uxFetch("/api/quality");
    if (r.outcome.kind !== "ok") { status.textContent = why(r); if (data?.running) timer = setTimeout(refresh, 5000); return; }
    data = r.value;
    paintRunning(); fill(measures, measure("Búsqueda", data.search), measure("Respuesta completa", data.answer)); paintQuestions(); paintFindings(); paintWeekly();
    document.dispatchEvent(new CustomEvent("rag:reviewing", { detail: data.review.findings.filter((f) => !f.acceptedUtc).length }));
    if (data.running) timer = setTimeout(poll, 1000);
  }
  await refresh();
  const saved = sessionStorage.getItem("rag.quality.draft");
  if (saved && data) { sessionStorage.removeItem("rag.quality.draft"); try { form(null, JSON.parse(saved)); } catch { /* Un borrador dañado se descarta. */ } }
})();
