"use strict";
// F5 UX-H8: alta guiada de espacio (UX-003). Cada paso muestra lo que hay de verdad (modelos, anonimización, permisos) y no deja
// avanzar con una selección inválida. La confirmación exige la vista previa revisada y queda bloqueada mientras se guarda.
const setupSteps = ["Datos del espacio", "Fuente", "Modelos", "Datos personales", "Permisos", "Revisión"];

/** Problemas del paso con los datos actuales; un paso con problemas no deja avanzar. */
function stepProblems(step, draft, options) {
  const p = [];
  if (step === 0) {
    if (!/^[a-z0-9_-]{1,64}$/.test(draft.id ?? "")) p.push("Identificador: 1-64 minúsculas, dígitos, guion o guion bajo.");
    if (!(draft.name ?? "").trim()) p.push("El nombre es obligatorio.");
    if (!(draft.scope ?? "").trim()) p.push("Indica el alcance organizativo.");
  }
  if (step === 1 && !/^([a-zA-Z]:[\\/]|\\\\)/.test(draft.sourcePath ?? "")) p.push("Indica la ruta absoluta de la carpeta de documentos.");
  if (step === 2) {
    if (draft.embeddings === "vigente" && !options?.models?.embeddings?.available) p.push("No hay embeddings configurados: elige «ninguno».");
    if (draft.generation === "vigente" && !options?.models?.generation?.available) p.push("No hay generación configurada: elige «ninguno».");
    if (draft.generation === "vigente" && draft.embeddings !== "vigente") p.push("La respuesta generada necesita también los embeddings.");
  }
  if (step === 3) {
    const a = (options?.anonymization ?? []).find(x => x.id === draft.anonymization);
    if (!a) p.push("Elige cómo se tratan los datos personales."); else if (!a.available) p.push(a.detail);
  }
  if (step === 4) {
    if ((draft.members ?? []).length && !options?.identity) p.push("Sin identidad Windows no hay permisos por persona.");
    for (const m of draft.members ?? []) if (!["reader", "contributor"].includes(m.role)) p.push(`Rol inválido para ${m.principal}: lector o contribuidor.`);
  }
  return p;
}
/** Una línea por miembro: cuenta, rol. */
function parseMembers(text) {
  return String(text ?? "").split(/\r?\n/).map(l => l.trim()).filter(l => l && !l.startsWith("#")).map(l => { const [principal, role] = l.split(",").map(x => x.trim()); return { principal, role: role || "reader" }; });
}
/** Confirmar solo con vista previa válida, de estos mismos datos, y sin otro guardado en curso. */
function canConfirm(preview, draftKey, saving) { return !!preview && preview.valid && preview.key === draftKey && !saving; }

function sEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
async function sRequest(path, body) {
  let r;
  try { r = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }); }
  catch { return { status: 0, value: {}, message: "No se sabe si la operación llegó al servidor; revisa los espacios declarados antes de repetirla." }; }
  const value = await r.json().catch(() => ({}));
  return { status: r.status, value, message: r.ok ? "" : (typeof classifyOutcome === "function" ? classifyOutcome(r.status, value).message : value.error) };
}

async function startSetup(root) {
  const o = await sRequest("/api/space-setup/options");
  if (o.status !== 200) { root.append(sEl("p", o.message || "El alta de espacios requiere administración.", "badge warning")); return; }
  const options = o.value;
  const draft = { id: "", name: "", description: "", scope: "", sourcePath: "", embeddings: options.models.embeddings.available ? "vigente" : "ninguno", generation: "ninguno", anonymization: "", members: [] };
  let step = 0, preview = null, saving = false;
  const nav = sEl("ol", null, "setup-steps"), body = sEl("section", null, "panel"), problems = sEl("ul", null, "compact"), controls = sEl("div");
  const status = sEl("p", "", "compact"); status.setAttribute("role", "status");
  root.append(nav, body, problems, controls, status);
  const key = () => JSON.stringify(draft);
  const field = (label, prop, attrs) => { const l = sEl("label", label + " "), i = document.createElement(attrs?.multiline ? "textarea" : "input"); i.value = draft[prop] ?? ""; Object.assign(i, attrs?.props ?? {}); i.addEventListener("input", () => { draft[prop] = i.value; preview = null; renderProblems(); }); l.append(i); return l; };
  const radio = (name, value, label, available, detail) => {
    const l = sEl("label", null, "compact"), i = document.createElement("input"); i.type = "radio"; i.name = name; i.value = value; i.checked = draft[name] === value; i.disabled = available === false;
    i.addEventListener("change", () => { draft[name] = value; preview = null; renderProblems(); });
    l.append(i, ` ${label}${available === false ? " — no disponible" : ""}`); if (detail) l.append(sEl("span", ` · ${detail}`, "muted")); return l;
  };
  function renderProblems() {
    problems.replaceChildren(); for (const p of stepProblems(step, draft, options)) problems.append(sEl("li", p, "badge warning"));
    next.disabled = problems.childElementCount > 0 || step === setupSteps.length - 1;
    confirm.disabled = !canConfirm(preview, key(), saving);
  }
  const back = sEl("button", "Anterior", "secondary"), next = sEl("button", "Siguiente", "primary"), review = sEl("button", "Revisar en el servidor", "secondary"), confirm = sEl("button", "Confirmar alta", "primary");
  for (const b of [back, next, review, confirm]) b.type = "button";
  controls.append(back, next, review, confirm);
  back.addEventListener("click", () => { if (step > 0) { step--; render(); } });
  next.addEventListener("click", () => { if (!stepProblems(step, draft, options).length && step < setupSteps.length - 1) { step++; render(); } });
  review.addEventListener("click", async () => {
    review.disabled = true; const r = await sRequest("/api/space-setup/preview", draft); review.disabled = false;
    if (r.status !== 200) { status.textContent = r.message; return; }
    preview = { ...r.value, key: key() }; step = setupSteps.length - 1; render();
  });
  confirm.addEventListener("click", async () => {
    if (!canConfirm(preview, key(), saving)) return;
    saving = true; confirm.disabled = true; review.disabled = true; back.disabled = true; status.textContent = "Guardando el alta… no cierres la página.";
    const r = await sRequest("/api/space-setup/confirm", { ...draft, previewId: preview.previewId });
    saving = false; review.disabled = false; back.disabled = false;
    if (r.status !== 200) { status.textContent = r.value.detail?.diagnostics?.map(d => `${d.path}: ${d.message}`).join(" · ") || r.message; preview = null; renderProblems(); return; }
    body.replaceChildren(sEl("h2", "Espacio declarado"), sEl("p", r.value.notice), sEl("p", r.value.next, "compact"));
    controls.replaceChildren(); problems.replaceChildren(); status.textContent = "";
  });
  function render() {
    nav.replaceChildren(...setupSteps.map((s, i) => { const li = sEl("li", `${i + 1}. ${s}`); if (i === step) li.setAttribute("aria-current", "step"); return li; }));
    body.replaceChildren(sEl("h2", setupSteps[step]));
    if (step === 0) body.append(field("Identificador", "id", { props: { maxLength: 64 } }), field("Nombre", "name", { props: { maxLength: 80 } }), field("Descripción", "description", { multiline: true, props: { maxLength: 500 } }), field("Alcance organizativo", "scope", { props: { maxLength: 120 } }));
    if (step === 1) body.append(field("Carpeta de documentos (ruta absoluta)", "sourcePath", { props: { maxLength: 260 } }), sEl("p", `El índice y los derivados se guardan en ${options.storage}\\<identificador>.`, "compact muted"));
    if (step === 2) {
      if (options.explanation) body.append(sEl("p", options.explanation, "badge warning"));
      body.append(sEl("h3", "Embeddings"), radio("embeddings", "vigente", `Vigentes${options.models.embeddings.model ? ": " + options.models.embeddings.model : ""}`, options.models.embeddings.available, options.models.embeddings.detail), radio("embeddings", "ninguno", "Ninguno (solo búsqueda por palabras)", true),
        sEl("h3", "Generación"), radio("generation", "vigente", `Vigente${options.models.generation.model ? ": " + options.models.generation.model : ""}`, options.models.generation.available, options.models.generation.detail), radio("generation", "ninguno", "Ninguna", true));
    }
    if (step === 3) body.append(...options.anonymization.map(a => radio("anonymization", a.id, a.label, a.available, a.detail)));
    if (step === 4) {
      if (!options.identity) body.append(sEl("p", "Sin identidad Windows no hay permisos por persona: el espacio queda para el usuario local.", "compact muted"));
      else {
        const t = document.createElement("textarea"); t.rows = 5; t.value = draft.members.map(m => `${m.principal}, ${m.role}`).join("\n"); t.setAttribute("aria-label", "Miembros: una línea por cuenta, rol");
        t.addEventListener("input", () => { draft.members = parseMembers(t.value); preview = null; renderProblems(); });
        body.append(sEl("p", "Una línea por persona: CUENTA, reader|contributor. Reciben una invitación; el acceso rige cuando la aceptan.", "compact"), t);
      }
    }
    if (step === 5) {
      if (!preview) body.append(sEl("p", "Pulsa «Revisar en el servidor» para validar todo antes de confirmar.", "compact"));
      else {
        body.append(sEl("p", preview.valid ? "La propuesta es válida." : "La propuesta tiene errores: corrígelos en su paso.", preview.valid ? "compact" : "badge warning"));
        for (const d of preview.diagnostics) body.append(sEl("p", `${d.path}: ${d.message}`, "badge warning"));
        for (const m of preview.members ?? []) body.append(sEl("p", `${m.principal}: ${m.error ?? "se invitará"}`, m.error ? "badge warning" : "compact"));
        body.append(sEl("pre", JSON.stringify(preview.summary, null, 2)));
      }
    }
    back.disabled = step === 0;
    renderProblems();
    body.querySelector("input,textarea")?.focus();
  }
  render();
  const declared = sEl("section", null, "panel"); root.append(declared);
  await renderDeclared(declared);
}

/** F6-H2 (OPE-003): texto de efectos antes de retirar; distingue retirar el espacio de borrar identidades. */
function retireSummary(p) {
  const e = p.effects ?? {};
  return [...(e.removed ?? []), ...(e.kept ?? []), p.identity, p.cancel].filter(Boolean);
}

async function renderDeclared(panel) {
  const r = await sRequest("/api/space-setup/declared");
  panel.replaceChildren(sEl("h2", "Espacios declarados"));
  if (r.status !== 200) { panel.append(sEl("p", r.message, "badge warning")); return; }
  if (!r.value.items.length) { panel.append(sEl("p", "Todavía no hay espacios declarados.", "compact muted")); return; }
  for (const s of r.value.items) {
    const card = sEl("article", null, "code-card");
    card.append(sEl("h3", `${s.name} (library:${s.id})`), sEl("p", s.retiredUtc
      ? `Retirado ${new Date(s.retiredUtc).toLocaleString()} por ${s.retiredBy}: ${s.retirementReason}. ${s.grantsRemoved ?? 0} concesiones quitadas, ${s.invitationsCancelled ?? 0} invitaciones canceladas.`
      : `${s.scope} · declarado ${new Date(s.createdUtc).toLocaleString()}`, "compact muted"));
    if (!s.retiredUtc) {
      const retire = sEl("button", "Retirar…", "secondary"); retire.type = "button";
      retire.addEventListener("click", async () => {
        retire.disabled = true;
        const p = await sRequest(`/api/space-setup/${encodeURIComponent(s.id)}/retire/preview`, {});
        if (p.status !== 200) { card.append(sEl("p", p.message, "badge warning")); retire.disabled = false; return; }
        const box = sEl("div", null, "badge warning"), list = sEl("ul", null, "compact");
        for (const line of retireSummary(p.value)) list.append(sEl("li", line));
        const reason = document.createElement("textarea"); reason.maxLength = 280; reason.rows = 2;
        const reasonLabel = sEl("label", "Motivo de la retirada "); reasonLabel.append(reason);
        const ok = sEl("button", "Sí, retirar el espacio", "primary"), cancel = sEl("button", "Cancelar", "secondary"); ok.type = cancel.type = "button";
        cancel.addEventListener("click", () => { box.remove(); retire.disabled = false; retire.focus(); });
        ok.addEventListener("click", async () => {
          ok.disabled = true;
          const c = await sRequest(`/api/space-setup/${encodeURIComponent(s.id)}/retire`, { previewId: p.value.previewId, reason: reason.value });
          if (c.status !== 200) { box.append(sEl("p", c.message, "compact")); ok.disabled = false; return; }
          await renderDeclared(panel);
          panel.prepend(sEl("p", c.value.notice, "compact"));
        });
        box.append(list, reasonLabel, ok, cancel); card.append(box); reason.focus();
      });
      card.append(retire);
    }
    panel.append(card);
  }
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("setup-root")) void startSetup(document.getElementById("setup-root"));
if (typeof module !== "undefined") module.exports = { stepProblems, parseMembers, canConfirm, setupSteps, retireSummary };
