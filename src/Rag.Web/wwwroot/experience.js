"use strict";
// F5 UX-H6: experiencia interna publicada (UX-025) con idioma, tema y tamaño configurables y accesibles (UX-026) y voz opcional
// solo local (UX-027). El mensaje personalizado de datos insuficientes nunca sustituye a un fallo técnico, y la consulta por texto
// funciona igual con la voz deshabilitada o sin permisos de micrófono.
const experienceText = {
  es: { ask: "Preguntar", question: "Tu pregunta", stop: "Detener", asking: "Consultando…", insufficient: "Datos insuficientes", answered: "Respuesta",
    evidence: "Evidencias", preview: "Vista previa: no publicada", failure: "No se pudo responder", cancelled: "Consulta detenida.", read: "Leer en voz alta",
    stopReading: "Detener lectura", dictate: "Dictar", stopDictation: "Cancelar dictado", consent: "Autorizo usar el micrófono para dictar; el audio se procesa en este equipo.",
    noLocalVoice: "No hay voces en español instaladas en el equipo: la lectura en voz alta no está disponible.", noSynthesis: "Este navegador no lee en voz alta.",
    noRecognition: "Este navegador no ofrece dictado.", noLocalRecognition: "El dictado local no está disponible en este navegador; no se usa reconocimiento en la nube.",
    micDenied: "Permiso de micrófono denegado; puedes escribir la pregunta.", dictationCancelled: "Dictado cancelado.", listening: "Escuchando…", empty: "Escribe una pregunta antes de preguntar." },
  en: { ask: "Ask", question: "Your question", stop: "Stop", asking: "Searching…", insufficient: "Not enough data", answered: "Answer",
    evidence: "Evidence", preview: "Preview: not published", failure: "Could not answer", cancelled: "Query stopped.", read: "Read aloud",
    stopReading: "Stop reading", dictate: "Dictate", stopDictation: "Cancel dictation", consent: "I allow microphone use for dictation; audio is processed on this device.",
    noLocalVoice: "No English voices are installed on this device: reading aloud is unavailable.", noSynthesis: "This browser cannot read aloud.",
    noRecognition: "This browser offers no dictation.", noLocalRecognition: "On-device dictation is not available in this browser; cloud recognition is never used.",
    micDenied: "Microphone permission denied; you can type the question.", dictationCancelled: "Dictation cancelled.", listening: "Listening…", empty: "Type a question before asking." }
};
function experienceStrings(lang) { return experienceText[lang] ?? experienceText.es; }

/**
 * Estado semántico que se muestra. El mensaje propio solo acompaña a «datos insuficientes» con una respuesta correcta del servidor;
 * ante un fallo técnico se muestra el fallo, nunca el mensaje propio.
 */
function experienceNotice(status, body, customMessage, lang) {
  const t = experienceStrings(lang);
  if (status !== 200) {
    const outcome = typeof classifyOutcome === "function" ? classifyOutcome(status, body) : { message: body?.error ?? "" };
    return { kind: "failure", title: t.failure, message: outcome.message || body?.error || "", custom: null };
  }
  const result = body?.result ?? {};
  const insufficient = result.status === "InsufficientEvidence" || !(result.citations ?? []).length;
  return insufficient ? { kind: "insufficient", title: t.insufficient, message: result.message ?? "", custom: customMessage || null }
    : { kind: "answered", title: t.answered, message: result.answer ?? result.message ?? "", custom: null };
}

/** Qué voz se puede ofrecer, sin pedir permisos ni descargar nada. env: { speechSynthesis, SpeechRecognition } (inyectable en pruebas). */
async function voiceSupport(env, settings, lang) {
  const t = experienceStrings(lang);
  const out = { readAloud: { enabled: !!settings?.readAloud, available: false, reason: null, voices: [] }, dictation: { enabled: !!settings?.dictation, available: false, reason: null } };
  if (out.readAloud.enabled) {
    if (!env.speechSynthesis) out.readAloud.reason = t.noSynthesis;
    else {
      // Algunos navegadores cargan las voces después de abrir la página: se espera un momento a «voiceschanged».
      if (!(env.speechSynthesis.getVoices() ?? []).length && typeof env.speechSynthesis.addEventListener === "function")
        await new Promise(resolve => { const done = () => { clearTimeout(timer); resolve(); }; const timer = setTimeout(done, 1500); env.speechSynthesis.addEventListener("voiceschanged", done, { once: true }); });
      const voices = (env.speechSynthesis.getVoices() ?? []).filter(v => v.localService && (v.lang ?? "").toLowerCase().startsWith(lang));
      out.readAloud.voices = voices; out.readAloud.available = voices.length > 0; out.readAloud.reason = voices.length ? null : t.noLocalVoice;
    }
  }
  if (out.dictation.enabled) {
    const Recognition = env.SpeechRecognition;
    if (!Recognition) out.dictation.reason = t.noRecognition;
    else if (typeof Recognition.available !== "function") out.dictation.reason = t.noLocalRecognition;
    else {
      // Solo si el reconocimiento en el equipo ya está disponible; nunca se instala ni se recurre a la nube.
      let state = "unavailable";
      try { state = await Recognition.available({ langs: [lang === "en" ? "en-US" : "es-ES"], processLocally: true }); } catch { state = "unavailable"; }
      out.dictation.available = state === "available"; out.dictation.reason = out.dictation.available ? null : t.noLocalRecognition;
    }
  }
  return out;
}
function dictationError(code, lang) { const t = experienceStrings(lang); return code === "not-allowed" || code === "service-not-allowed" ? t.micDenied : code === "aborted" ? t.dictationCancelled : `${t.noRecognition} (${code})`; }

function xEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }

async function startExperience(root) {
  const params = new URLSearchParams(location.search), id = params.get("id"), preview = params.get("preview") === "1";
  const response = await fetch(`/api/experiences/${encodeURIComponent(id ?? "")}/runtime${preview ? "?preview=true" : ""}`, { cache: "no-store" }).catch(() => null);
  const config = response ? await response.json().catch(() => ({})) : {};
  if (!response || response.status !== 200) { root.append(xEl("p", config.error ?? "La experiencia no está disponible.", "badge warning")); return; }
  const lang = config.appearance.language, t = experienceStrings(lang);
  document.documentElement.lang = lang;
  if (config.appearance.theme !== "system") document.documentElement.dataset.theme = config.appearance.theme;
  root.classList.add("experience-" + config.appearance.size);
  document.title = config.name;
  root.append(xEl("h1", config.name));
  if (preview) root.append(xEl("p", `${t.preview}. ${config.notice ?? ""}`, "badge warning"));
  for (const d of config.diagnostics ?? []) root.append(xEl("p", `${d.path}: ${d.message}`, "badge warning"));
  const form = xEl("form", null, "experience-form"), label = xEl("label", t.question), question = document.createElement("textarea");
  question.rows = 3; question.maxLength = 2048; question.id = "experience-question"; label.htmlFor = question.id;
  const ask = xEl("button", t.ask, "primary"); ask.type = "submit";
  const stop = xEl("button", t.stop, "secondary"); stop.type = "button"; stop.disabled = true;
  const status = xEl("p", "", "compact"); status.setAttribute("role", "status"); status.setAttribute("aria-live", "polite");
  const answer = xEl("section", null, "experience-answer"); answer.setAttribute("aria-live", "polite");
  const voiceBar = xEl("div", null, "experience-voice");
  form.append(label, question, ask, stop, voiceBar);
  root.append(form, status, answer);
  let controller = null, lastText = "";

  const support = await voiceSupport({ speechSynthesis: window.speechSynthesis, SpeechRecognition: window.SpeechRecognition ?? window.webkitSpeechRecognition }, config.voice, lang);
  const read = xEl("button", t.read, "secondary"); read.type = "button";
  if (support.readAloud.enabled) {
    if (!support.readAloud.available) voiceBar.append(xEl("p", support.readAloud.reason, "compact muted"));
    else {
      voiceBar.append(read); read.disabled = true;
      read.addEventListener("click", () => {
        if (speechSynthesis.speaking) { speechSynthesis.cancel(); read.textContent = t.read; return; }
        const u = new SpeechSynthesisUtterance(lastText); u.voice = support.readAloud.voices[0]; u.lang = u.voice.lang;
        u.onend = u.onerror = () => { read.textContent = t.read; };
        read.textContent = t.stopReading; speechSynthesis.speak(u);
      });
    }
  }
  if (support.dictation.enabled) {
    if (!support.dictation.available) voiceBar.append(xEl("p", support.dictation.reason, "compact muted"));
    else {
      const consent = document.createElement("input"); consent.type = "checkbox"; consent.id = "experience-consent";
      const consentLabel = xEl("label", t.consent); consentLabel.htmlFor = consent.id;
      const dictate = xEl("button", t.dictate, "secondary"); dictate.type = "button"; dictate.disabled = true;
      consent.addEventListener("change", () => { dictate.disabled = !consent.checked; });
      let recognition = null;
      dictate.addEventListener("click", () => {
        if (recognition) { recognition.abort(); return; }
        const Recognition = window.SpeechRecognition ?? window.webkitSpeechRecognition;
        recognition = new Recognition(); recognition.lang = lang === "en" ? "en-US" : "es-ES"; recognition.processLocally = true; recognition.interimResults = false;
        recognition.onresult = (e) => { question.value = (question.value + " " + e.results[0][0].transcript).trim(); };
        recognition.onerror = (e) => { status.textContent = dictationError(e.error, lang); };
        recognition.onend = () => { recognition = null; dictate.textContent = t.dictate; };
        dictate.textContent = t.stopDictation; status.textContent = t.listening; recognition.start();
      });
      voiceBar.append(consent, consentLabel, dictate);
    }
  }

  stop.addEventListener("click", () => controller?.abort());
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (controller) return;
    // UX-043: un envío vacío se explica y el foco vuelve a la pregunta, en vez de no hacer nada.
    if (!question.value.trim()) { status.textContent = t.empty; question.setAttribute("aria-invalid", "true"); question.focus(); return; }
    question.removeAttribute("aria-invalid");
    controller = new AbortController(); ask.disabled = true; stop.disabled = false; status.textContent = t.asking; answer.replaceChildren();
    let status_ = 0, body = {};
    try {
      const r = await fetch(`/api/experiences/${encodeURIComponent(id)}/ask`, { method: "POST", headers: { "Content-Type": "application/json" }, signal: controller.signal,
        body: JSON.stringify({ question: question.value, preview }) });
      status_ = r.status; body = await r.json().catch(() => ({}));
    } catch (error) { status_ = error?.name === "AbortError" ? -1 : 0; }
    controller = null; ask.disabled = false; stop.disabled = true;
    // UX-043: el botón se deshabilita durante la consulta y el foco se perdería; vuelve a la pregunta (la respuesta se anuncia sola).
    if (document.activeElement === document.body || document.activeElement === ask) question.focus();
    if (status_ === -1) { status.textContent = t.cancelled; return; }
    const notice = experienceNotice(status_, body, config.appearance.insufficientMessage, lang);
    status.textContent = "";
    answer.append(xEl("h2", notice.title, notice.kind === "failure" ? "badge warning" : null));
    if (notice.custom) answer.append(xEl("p", notice.custom));
    if (notice.message) answer.append(xEl("p", notice.message, notice.kind === "insufficient" ? "compact muted" : null));
    const citations = body?.result?.citations ?? [];
    if (citations.length) {
      answer.append(xEl("h3", t.evidence));
      const list = xEl("ol"); for (const c of citations) list.append(xEl("li", `${c.unitPath}${c.page ? " · p. " + c.page : ""}: ${c.text}`)); answer.append(list);
    }
    lastText = [notice.title, notice.custom, notice.message, ...citations.map(c => c.text)].filter(Boolean).join(". ");
    read.disabled = !lastText;
  });
  question.focus();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("experience-root")) void startExperience(document.getElementById("experience-root"));
if (typeof module !== "undefined") module.exports = { experienceStrings, experienceNotice, voiceSupport, dictationError };
