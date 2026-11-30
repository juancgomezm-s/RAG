"use strict";

const campaignEndpoint = "/api/review-campaigns";
const campaignStates = { Pending: "Pendiente", Failed: "Fallo declarado sin ejecución", Saved: "Ejecución guardada" };
let campaignRequest;

function campaignHref(id, key, publicationId) {
  const query = new URLSearchParams({ version: id });
  if (key) query.set("caso", key);
  if (publicationId) query.set("publicacion", publicationId);
  return "#campanas?" + query;
}

function campaignReviewHref(id, key, publicationId) {
  const query = new URLSearchParams({ campana: id, caso: key });
  if (publicationId) query.set("publicacion", publicationId);
  return "#revision?" + query;
}

function awaitsHumanJudgment(row) {
  return row.evaluation && row.origins?.pendingHuman > 0;
}

function campaignCaseMatches(row, filter) {
  if (filter === "human") return !!awaitsHumanJudgment(row);
  if (filter === "unevaluated") return !!row.execution && !row.evaluation;
  if (filter === "partial") return !!row.execution && row.status === "Partial";
  if (filter === "abstained") return !!row.execution && row.status === "InsufficientEvidence"
    && ["ModelAbstained", "NoRetrievedEvidence"].includes(row.reason);
  return true;
}

function renderCampaignCases(items, signal, campaignId, focusKey, publicationId) {
  const cases = element("details");
  cases.append(element("summary", `Casos de esta versión (${items.length})`));
  const label = element("label", "Mostrar casos");
  const filter = element("select");
  const choices = [["all", "Todos"], ["human", "Con dictamen humano pendiente"],
    ["unevaluated", "Con ejecución sin evaluación"], ["partial", "Respuestas parciales"],
    ["abstained", "Abstenciones observadas"]];
  for (const [key, title] of choices) {
    const count = items.filter(row => campaignCaseMatches(row, key)).length;
    filter.append(option(key, `${title} (${count})`));
  }
  label.append(filter);
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  const rows = element("div", null, "campaign-cases");
  function show(initial = false) {
    const visible = items.filter(row => campaignCaseMatches(row, filter.value));
    feedback.textContent = `Mostrando ${visible.length} de ${items.length} casos de esta versión. Los totales de la campaña conservan todos sus casos.`;
    rows.replaceChildren();
    for (const row of visible) {
      const card = renderCampaignCase(row, signal, campaignId, publicationId);
      if (initial && row.case.key === focusKey) {
        cases.open = true;
        card.tabIndex = -1;
        requestAnimationFrame(() => { if (card.isConnected && !signal.aborted) card.focus(); });
      }
      rows.append(card);
    }
    if (!visible.length) rows.append(element("p", "No hay casos que coincidan con este filtro en esta versión."));
  }
  filter.addEventListener("change", () => {
    if (signal.aborted) return;
    state.evidenceRequest?.abort();
    byId("campaign-evidence-body").textContent = "Abre una cita de una evaluación para verificar el original.";
    show();
  });
  cases.append(label, feedback, rows);
  show(true);
  return cases;
}

function campaignLink(label, href) {
  const link = element("a", label, "button");
  link.href = href;
  return link;
}

function clearCampaignPage() {
  if (!campaignRequest) return;
  campaignRequest.abort();
  campaignRequest = null;
  state.evidenceRequest?.abort();
  byId("campaign-body").replaceChildren();
  byId("campaign-status").textContent = "";
  byId("campaign-evidence-body").textContent = "Abre una cita de una evaluación para verificar el original.";
}

function campaignButton(label, action) {
  const button = element("button", label, "secondary");
  button.type = "button";
  button.addEventListener("click", action);
  return button;
}

function renderCampaignCase(row, signal, campaignId, publicationId) {
  const item = row.case;
  const box = element("article", null, "campaign-case");
  box.append(element("h4", `${item.key} · ${item.label}`), badge(campaignStates[item.state]));
  if (item.failureScope) box.append(element("p", item.failureScope));
  if (!row.execution) return box;
  box.append(element("p", row.question), badge(statusLabel[row.status] ?? row.status),
    element("p", `Ejecución ${item.reviewId} · ${row.reason ?? "Motivo sin registro"}`, "compact"),
    element("p", row.evaluation ? `Evaluación ${row.evaluation.id}` : "Evaluación pendiente", "compact"));
  if (row.coverage) box.append(element("p",
    `Omisiones de contexto: ${row.coverage.contextOmissions}. Omisiones de entrada: ${row.coverage.promptOmissions}. Entrada: ${row.coverage.promptUtf8Bytes} de ${row.coverage.maxPromptUtf8Bytes} bytes.`, "compact"));
  if (row.coverage?.partialCorpus) box.append(element("p", "La ingesta del corpus está incompleta.", "compact"));
  if (row.evidence) box.append(element("p",
    `Respaldadas según el dictamen fijado: ${row.evidence.correctSupported}. Con dictamen: ${row.evidence.precision.denominator}. Sin dictamen: ${row.evidence.pending}.`, "compact"));
  if (row.evaluation && row.origins) box.append(element("p", judgmentOriginsSummary(row.origins), "compact"));
  box.append(campaignLink(publicationId ? "Abrir caso guardado" : awaitsHumanJudgment(row)
    ? "Revisar afirmaciones pendientes de dictamen humano" : "Abrir caso en Revisión",
    campaignReviewHref(campaignId, item.key, publicationId)));
  if (publicationId || !row.evaluation) return box;
  const detail = element("div");
  const button = campaignButton("Ver evaluación fijada", async () => {
    button.disabled = true;
    detail.textContent = "Abriendo evaluación…";
    try {
      const path = `/api/reviews/${item.reviewId}/evaluations/${row.evaluation.id}`;
      const value = await api(path, { signal });
      detail.replaceChildren(renderEvaluationResult(value, "Evaluación fijada", "campaign-evidence"));
    } catch (error) {
      if (error.name !== "AbortError") detail.textContent = error.message;
    } finally { button.disabled = false; }
  });
  box.append(button, detail);
  return box;
}

function renderCampaign(value, signal, focusKey) {
  const { campaign, counts, conditions } = value;
  const publicationId = value.historical ? campaign.inputs.scope.publicationId : null;
  const panel = element("section", null, "panel review-card");
  panel.append(element("h2", campaign.inputs.title), element("p", `Versión ${campaign.id}`, "compact"),
    element("p", `Casos previstos: ${counts.total}. Con evaluación: ${counts.evaluated}. Con ejecución sin evaluación: ${counts.savedWithoutEvaluation}. Pendientes sin ejecución: ${counts.pending}. Fallos declarados sin ejecución: ${counts.declaredFailures}.`),
    element("p", `Resultados guardados: ${counts.answered} completos, ${counts.partial} parciales, ${counts.observedAbstentions} abstenciones observadas y ${counts.otherOutcomes} otros desenlaces. Con omisiones de entrada o contexto: ${counts.withOmissions}.`));
  if (publicationId) panel.append(badge("Histórica · Solo lectura"),
    element("p", `Publicación evaluada ${publicationId}`, "compact"));
  if (campaign.inputs.parentId) panel.append(element("p", `Versión anterior ${campaign.inputs.parentId}`, "compact"));
  if (conditions.length) {
    const list = element("ul");
    for (const [index, group] of conditions.entries()) {
      const item = element("li");
      const { capture, mode } = group.example;
      const ratio = group.adjudicated ? `${group.supported} de ${group.adjudicated} afirmaciones respaldadas según los dictámenes de cualquier procedencia`
        : "Sin afirmaciones con dictamen";
      item.append(element("p", `Grupo ${index + 1} · ${group.caseKeys.join(", ")}`, "compact"),
        element("p", `${modes[mode] ?? mode} · ${capture.settings.generator.model} · ${ratio}. Sin dictamen en las evaluaciones: ${group.pendingClaims}.`, "compact"),
        element("p", judgmentOriginsSummary(group.origins), "compact"));
      if (publicationId) item.append(element("p", `Embeddings evaluados ${capture.settings.embeddings.model} · ${capture.settings.embeddings.revision}`, "compact"));
      if (group.differencesFromFirst.length) item.append(element("p", `Cambios frente al grupo 1: ${group.differencesFromFirst.join(", ")}.`, "compact"));
      list.append(item);
    }
    panel.append(element("h3", "Respaldo por condiciones registradas"), list);
  }
  const pendingHuman = value.cases.filter(awaitsHumanJudgment);
  const pendingEvaluation = value.cases.filter(row => row.execution && !row.evaluation);
  if (!publicationId && pendingHuman.length) panel.append(element("p", `Casos con afirmaciones pendientes de dictamen humano en esta versión: ${pendingHuman.length}.`, "compact"),
    campaignLink("Ir al primer caso con dictamen humano pendiente", campaignReviewHref(campaign.id, pendingHuman[0].case.key)));
  if (pendingEvaluation.length) panel.append(element("p", `Casos con ejecución fijada pero sin evaluación: ${pendingEvaluation.length}. Se muestran aparte en la cola de esta versión.`, "compact"));
  panel.append(renderCampaignCases(value.cases, signal, campaign.id, focusKey, publicationId));
  return panel;
}

function campaignInput(label, value, limit, locked = false) {
  const group = element("label", label);
  const input = element("input");
  input.required = true;
  input.maxLength = limit;
  input.value = value ?? "";
  input.readOnly = locked;
  group.append(input);
  return { group, input };
}

function campaignDraftRow(pool, row, signal) {
  const item = row?.case;
  const box = element("fieldset", null, "campaign-case");
  box.append(element("legend", item ? item.key + " · " + item.label : "Caso nuevo"));
  const key = campaignInput("Clave del caso", item?.key, 32, !!item);
  key.input.pattern = "[A-Za-z0-9_\\-]+";
  const label = campaignInput("Nombre del caso", item?.label, 120, !!item);
  const status = evaluationPicker("Estado del caso", "Elige un estado");
  status.select.replaceChildren(...Object.entries(campaignStates).map(([value, title]) => option(value, title)));
  status.select.value = item?.state ?? "Pending";
  const failure = campaignInput("Alcance del fallo", item?.failureScope, 400);
  const execution = evaluationPicker("Ejecución guardada", "Elige una ejecución");
  for (const saved of pool) execution.select.append(option(saved.metadata.id, saved.question + " · " + saved.metadata.id.slice(0, 8)));
  if (item?.reviewId && !pool.some(saved => saved.metadata.id === item.reviewId)) {
    execution.select.append(option(item.reviewId, row.question + " · " + item.reviewId.slice(0, 8)));
  }
  execution.select.value = item?.reviewId ?? "";
  const evaluation = evaluationPicker("Evaluación del caso", "Sin evaluación");
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  let loading;
  async function fillEvaluations() {
    const id = execution.select.value;
    const sequence = Symbol();
    loading = sequence;
    evaluation.select.disabled = true;
    feedback.textContent = "";
    setEvaluations(evaluation.select, [], "Sin evaluación");
    if (!id) { loading = null; return; }
    try {
      const records = await api(`/api/reviews/${id}/evaluations`, { signal });
      if (loading !== sequence) return;
      setEvaluations(evaluation.select, records, "Sin evaluación");
      if (item?.reviewId === id && item.evaluationId) {
        if (!records.some(record => record.id === item.evaluationId)) {
          evaluation.select.append(option(item.evaluationId, "Evaluación fijada · " + item.evaluationId.slice(0, 12)));
        }
        evaluation.select.value = item.evaluationId;
      }
    } catch (error) {
      if (loading === sequence && error.name !== "AbortError") feedback.textContent = error.message;
    } finally {
      if (loading === sequence) { loading = null; evaluation.select.disabled = false; }
    }
  }
  function updateState() {
    const saved = status.select.value === "Saved";
    const failed = status.select.value === "Failed";
    execution.group.hidden = evaluation.group.hidden = !saved;
    execution.select.required = saved;
    failure.group.hidden = !failed;
    failure.input.required = failed;
  }
  execution.select.addEventListener("change", fillEvaluations);
  status.select.addEventListener("change", updateState);
  box.append(key.group, label.group, status.group, failure.group, execution.group, evaluation.group, feedback);
  updateState();
  if (execution.select.value) void fillEvaluations();
  return { box, read() {
    const state = status.select.value;
    if (state === "Saved" && (loading || feedback.textContent)) throw new Error("Espera a que se carguen las evaluaciones del caso.");
    return { key: key.input.value, label: label.input.value, state,
      reviewId: state === "Saved" ? execution.select.value : null,
      evaluationId: state === "Saved" ? evaluation.select.value || null : null,
      failureScope: state === "Failed" ? failure.input.value : null };
  } };
}

function renderCampaignDraft(pool, signal, onSave, parent) {
  const form = element("form", null, "panel judgment-form");
  const title = campaignInput("Título de la campaña", parent?.campaign.inputs.title, 100);
  const rows = element("div", null, "campaign-cases");
  const entries = [];
  const add = campaignButton("Añadir caso", () => append());
  function append(row) {
    const entry = campaignDraftRow(pool, row, signal);
    entries.push(entry);
    rows.append(entry.box);
    add.disabled = entries.length >= 32;
    if (!row) entry.box.append(campaignButton("Quitar caso nuevo", () => {
      if (entries.length === 1) return;
      entries.splice(entries.indexOf(entry), 1);
      entry.box.remove();
      add.disabled = false;
    }));
  }
  if (parent) parent.cases.forEach(append);
  else append();
  const save = element("button", "Guardar versión", "secondary");
  save.type = "submit";
  const feedback = element("p", "", "compact");
  feedback.setAttribute("role", "status");
  form.append(element("h2", parent ? "Nueva versión de la campaña" : "Nueva campaña"), title.group, rows, add, save, feedback);
  form.addEventListener("submit", async event => {
    event.preventDefault();
    if (save.disabled) return;
    save.disabled = true;
    feedback.textContent = "Guardando versión…";
    try {
      const payload = { title: title.input.value, parentId: parent?.campaign.id ?? null, cases: entries.map(entry => entry.read()) };
      const value = await api(campaignEndpoint, { signal, method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(payload) });
      await onSave(value);
    } catch (error) {
      if (error.name !== "AbortError") feedback.textContent = error.message;
    } finally { save.disabled = false; }
  });
  return form;
}

function renderJudgmentCutDraft(campaign, signal, onSave) {
  const form = element("form", null, "panel judgment-form");
  const { id, inputs } = campaign;
  const title = campaignInput("Título del nuevo corte", inputs.title, 100);
  const status = element("p", "Buscando revisiones posteriores…", "compact");
  status.setAttribute("role", "status");
  const list = element("div", null, "campaign-cases");
  const result = element("div");
  const previewButton = element("button", "Ver vista previa", "secondary");
  previewButton.type = "submit";
  const saveButton = campaignButton("Guardar corte de dictámenes", save);
  const picks = [];
  let ready;
  let busy = false;
  function controls() {
    previewButton.disabled = busy || !picks.some(({ select }) => select.value);
    saveButton.disabled = busy || !ready;
    title.input.disabled = busy;
    for (const { select } of picks) select.disabled = busy;
  }
  function reset() {
    ready = null;
    status.textContent = "";
    result.replaceChildren();
    controls();
  }
  async function post(path, input) {
    return api(path, { signal, method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(input) });
  }
  const base = `${campaignEndpoint}/${id}/judgment-cut`;
  async function run(action) {
    if (busy) return;
    busy = true;
    controls();
    try { await action(); }
    catch (error) { if (error.name !== "AbortError") status.textContent = error.message; }
    finally { busy = false; controls(); }
  }
  async function save() {
    if (!ready) return;
    await run(async () => {
      status.textContent = "Guardando el corte…";
      const saved = await post(base, ready);
      if (!signal.aborted && form.isConnected) await onSave(saved);
    });
  }
  form.addEventListener("submit", event => {
    event.preventDefault();
    if (previewButton.disabled) return;
    const selections = picks.filter(({ select }) => select.value).map(({ caseKey, claimIndex, select }) =>
      ({ caseKey, claimIndex, judgmentId: select.value }));
    const titleInput = title.input.value;
    reset();
    void run(async () => {
      status.textContent = "Calculando la vista previa…";
      const preview = await post(base + "/preview", { selections, title: titleInput });
      if (signal.aborted || !form.isConnected) return;
      result.append(element("h3", "Cambios antes de guardar"), element("p", preview.title),
        element("p", `Pendientes de revisión humana en la campaña: ${preview.pendingHumanBefore} → ${preview.pendingHumanAfter}.`));
      for (const change of preview.cases) {
        const section = element("section", null, "campaign-case");
        section.append(element("h4", change.caseKey + " · " + change.label),
          element("p", `Pendientes de revisión humana en el caso: ${change.before.pendingHuman} → ${change.after.pendingHuman}.`, "compact"));
        const rows = element("ul");
        for (const entry of change.changes) rows.append(element("li",
          `Afirmación ${entry.claimIndex + 1}: ${entry.before ? judgmentLabel(entry.before) : "Sin dictamen fijado"} → ${judgmentLabel(entry.after)}`));
        section.append(rows);
        result.append(section);
      }
      ready = { selections, title: preview.title, previewSha256: preview.previewSha256 };
      status.textContent = "Vista previa lista.";
    });
  });
  form.append(element("h2", "Preparar corte de dictámenes"),
    element("p", "Elige qué revisiones posteriores incorporar. Las demás selecciones se conservan.", "compact"),
    title.group, list, previewButton, status, result, saveButton);
  title.input.addEventListener("input", reset);
  controls();
  void (async () => {
    try {
      const cases = await api(`${campaignEndpoint}/${id}/judgment-updates`, { signal });
      if (signal.aborted || !form.isConnected) return;
      for (const row of cases) {
        const section = element("fieldset", null, "campaign-case");
        section.append(element("legend", row.caseKey + " · " + row.label));
        for (const claim of row.claims) {
          section.append(element("p", claim.text, "compact"));
          const { group, select } = evaluationPicker(`Revisión posterior para ${row.caseKey}, afirmación ${claim.claimIndex + 1}`,
            claim.current ? "Conservar " + judgmentLabel(claim.current) : "Conservar sin dictamen");
          for (const entry of claim.later) select.append(option(entry.id, judgmentLabel(entry)));
          select.addEventListener("change", reset);
          picks.push({ caseKey: row.caseKey, claimIndex: claim.claimIndex, select });
          section.append(group);
        }
        list.append(section);
      }
      status.textContent = cases.length ? "Elige las revisiones que quieres incorporar." : "Esta versión todavía carece de revisiones posteriores para incorporar.";
      controls();
    } catch (error) {
      if (error.name !== "AbortError") status.textContent = error.message;
    }
  })();
  return form;
}

async function loadCampaigns(params = navigationRoute().params) {
  clearCampaignPage();
  const current = new AbortController();
  campaignRequest = current;
  const { signal } = current;
  const area = byId("campaign-body");
  const status = byId("campaign-status");
  const controls = element("div", null, "panel judgment-form");
  const detail = element("div", null, "review-results");
  const draft = element("div");
  const history = evaluationPicker("Versión guardada", "Elige una campaña");
  const historical = params.get("historial") === "true" || params.has("publicacion");
  let records;
  let versionRequest;
  function showFailure(error) {
    if (error.name !== "AbortError") status.textContent = error.message;
  }
  function clearVersion() {
    versionRequest?.abort();
    versionRequest = new AbortController();
    state.evidenceRequest?.abort();
    byId("campaign-evidence-body").textContent = "Abre una cita de una evaluación para verificar el original.";
    detail.replaceChildren();
    draft.replaceChildren();
    return AbortSignal.any([signal, versionRequest.signal]);
  }
  async function refreshList() {
    records = await api(campaignEndpoint + (historical ? "?historical=true" : ""), { signal });
    history.select.replaceChildren(option("", "Elige una campaña"), ...records.map(record =>
      option(record.id, `${record.title} · ${date(record.createdUtc)} · ${record.id.slice(0, 12)}`)));
  }
  status.textContent = "Leyendo campañas…";
  try {
    const [reviews] = await Promise.all([historical ? [] : api("/api/reviews", { signal }), refreshList()]);
    const pool = reviews.filter(review => review.question
      && review.metadata.capture.scope.publicationId === state.workspace?.library?.publishedId);
    async function saved(value) {
      if (signal.aborted) return;
      await refreshList();
      if (signal.aborted) return;
      history.select.value = value.campaign.id;
      window.history.replaceState(window.history.state, "", campaignHref(value.campaign.id));
      const active = clearVersion();
      show(value, active);
      status.textContent = "Versión guardada.";
    }
    function show(value, active, key) {
      const card = renderCampaign(value, active, key);
      if (value.historical) { detail.append(card); return; }
      card.append(campaignButton("Crear versión desde esta", () =>
        draft.replaceChildren(renderCampaignDraft(pool, active, saved, value))));
      card.append(campaignButton("Preparar corte de dictámenes", () =>
        draft.replaceChildren(renderJudgmentCutDraft(value.campaign, active, saved))));
      const root = value.campaign.inputs.rootId ?? value.campaign.id;
      const others = records.filter(record => record.rootId === root && record.id !== value.campaign.id);
      if (others.length) {
        const compare = evaluationPicker("Otra versión de esta campaña", "Elige otra versión");
        setEvaluations(compare.select, others, "Elige otra versión");
        const result = element("div", null, "review-results");
        const button = campaignButton("Comparar versiones", async () => {
          if (!compare.select.value) return;
          button.disabled = compare.select.disabled = true;
          result.replaceChildren();
          try {
            const comparison = await api(`${campaignEndpoint}/${value.campaign.id}/compare/${compare.select.value}`, { signal: active });
            const summary = element("ul");
            for (const row of comparison.cases) summary.append(element("li", `${row.key}: ${row.differences.join(", ") || "Sin cambios"}`));
            result.append(element("h3", "Cambios por caso"), summary, renderCampaign(comparison.right, active));
          } catch (error) {
            if (!active.aborted) {
              detail.replaceChildren();
              draft.replaceChildren();
              await refreshList().catch(() => history.select.replaceChildren());
              showFailure(error);
            }
          } finally { button.disabled = compare.select.disabled = false; }
        });
        card.append(compare.group, button, result);
      }
      detail.append(card);
    }
    async function openVersion(id, key, publicationId) {
      const active = clearVersion();
      if (!id) { status.textContent = ""; return; }
      status.textContent = "Abriendo versión…";
      try {
        if (historical && !publicationId) throw new Error("El enlace requiere la publicación histórica.");
        const query = publicationId ? "?publicationId=" + encodeURIComponent(publicationId) : "";
        const value = await api(`${campaignEndpoint}/${encodeURIComponent(id)}${query}`, { signal: active });
        if (active.aborted) return;
        if (key && !value.cases.some(row => row.case.key === key)) throw new Error("El caso no existe en esa versión.");
        if (!records.some(record => record.id === value.campaign.id)) {
          history.select.append(option(value.campaign.id, value.campaign.inputs.title + " · " + value.campaign.id.slice(0, 12)));
        }
        history.select.value = value.campaign.id;
        show(value, active, key);
        status.textContent = "";
      } catch (error) {
        if (!active.aborted) {
          await refreshList().catch(() => history.select.replaceChildren());
          showFailure(error);
        }
      }
    }
    history.select.addEventListener("change", () => {
      const id = history.select.value;
      const publicationId = records.find(record => record.id === id)?.publicationId;
      window.history.replaceState(window.history.state, "", id ? campaignHref(id, null, publicationId)
        : historical ? "#campanas?historial=true" : "#campanas");
      void openVersion(id, null, publicationId);
    });
    controls.append(history.group, historical ? campaignLink("Campañas vigentes", "#campanas")
      : campaignLink("Campañas anteriores", "#campanas?historial=true"));
    if (!historical) controls.append(campaignButton("Nueva campaña", () => {
      const active = clearVersion();
      history.select.value = "";
      window.history.replaceState(window.history.state, "", "#campanas");
      draft.append(renderCampaignDraft(pool, active, saved));
    }));
    area.append(controls, draft, detail);
    status.textContent = historical ? (records.length ? "Elige una campaña histórica para consultarla." : "No hay campañas históricas verificables con el acceso actual.")
      : records.length ? "Elige una versión para abrirla." : "Todavía no hay campañas para el alcance actual.";
    if (params.has("version")) await openVersion(params.get("version"), params.get("caso"), params.get("publicacion"));
  } catch (error) { showFailure(error); }
}
