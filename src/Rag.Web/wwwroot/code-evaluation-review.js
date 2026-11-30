"use strict";

(() => {
  const outcomes = [
    ["CorrectSupported", "Correcta con soporte"],
    ["Incorrect", "Incorrecta"],
    ["InsufficientEvidence", "Evidencia insuficiente"],
    ["NotAdjudicable", "No adjudicable"],
    ["Abstained", "Abstención"],
    ["Duplicate", "Duplicada"]
  ];
  const claimTake = 20;
  const planTake = 10;
  let generation = 0;
  let active = null;

  function make(tag, text, className) {
    const node = document.createElement(tag);
    if (text !== undefined && text !== null) node.textContent = String(text);
    if (className) node.className = className;
    return node;
  }

  function display(value, missing = "No registrado") {
    if (value === null || value === undefined || value === "") return missing;
    if (typeof value === "object") {
      try { return JSON.stringify(value); } catch { return "Dato no disponible"; }
    }
    return String(value);
  }

  function button(id, text, primary = false) {
    const node = make("button", text, primary ? "primary" : "secondary");
    node.type = "button";
    node.id = id;
    return node;
  }

  function field(id, labelText, options = {}) {
    const label = make("label", labelText);
    const input = document.createElement("input");
    input.id = id;
    input.type = options.type || "text";
    if (options.maxLength) input.maxLength = options.maxLength;
    if (options.required) input.required = true;
    if (options.pattern) input.pattern = options.pattern;
    if (options.min !== undefined) input.min = String(options.min);
    if (options.max !== undefined) input.max = String(options.max);
    if (options.step !== undefined) input.step = String(options.step);
    label.append(input);
    return { label, input };
  }

  function select(id, labelText) {
    const label = make("label", labelText);
    const node = document.createElement("select");
    node.id = id;
    label.append(node);
    return { label, select: node };
  }

  function option(value, text) {
    const item = document.createElement("option");
    item.value = value;
    item.textContent = text;
    return item;
  }

  function page(base, values) {
    const params = new URLSearchParams();
    for (const [key, value] of Object.entries(values)) {
      if (value !== null && value !== undefined) params.set(key, String(value));
    }
    return base + (params.size ? "?" + params : "");
  }

  function baseUrl(context) {
    return context.basePath + "/revisions/" + encodeURIComponent(context.snapshotId)
      + "/evaluations/protocols/" + encodeURIComponent(context.protocolId)
      + "/runs/" + encodeURIComponent(context.runId);
  }

  function currentRequest(state, ownGeneration) {
    return active === state && generation === ownGeneration && !state.controller.signal.aborted
      && !state.context.signal?.aborted;
  }

  function status(state, message, error = false) {
    state.status.textContent = message || "";
    state.status.className = error ? "badge warning" : "muted compact";
  }

  async function getJson(url, signal) {
    const response = await fetch(url, { method: "GET", headers: { Accept: "application/json" }, signal });
    let body = null;
    try { body = await response.json(); } catch { /* do not expose an unstructured response */ }
    if (!response.ok) throw new Error(typeof body?.message === "string" ? body.message : typeof body?.error === "string" ? body.error : "La consulta respondió HTTP " + response.status + ".");
    return body;
  }

  function citationUrl(state, evidenceId) {
    return page(state.context.basePath + "/evidence/" + encodeURIComponent(state.context.snapshotId)
      + "/" + encodeURIComponent(evidenceId), { configuration: state.context.configuration });
  }

  function renderVerifiedCitation(resultHost, expectedEvidenceId, state, evidence) {
    resultHost.replaceChildren();
    const rangeValid = Number.isSafeInteger(evidence.byteOffset) && evidence.byteOffset >= 0
      && Number.isSafeInteger(evidence.byteLength) && evidence.byteLength > 0;
    const hashesValid = /^[0-9a-f]{64}$/i.test(evidence.sourceSha256 || "")
      && /^[0-9a-f]{64}$/i.test(evidence.rangeSha256 || "");
    if (evidence.id !== expectedEvidenceId || evidence.snapshotId !== state.context.snapshotId
      || typeof evidence.unitPath !== "string" || !evidence.unitPath) {
      throw new Error("La respuesta no coincide con la cita y revisión seleccionadas.");
    }
    resultHost.append(make("p", "Ruta: " + evidence.unitPath, "compact"));
    if (!rangeValid) {
      resultHost.append(make("p", "Esta evidencia derivada no expone un rango físico de bytes; el texto no se presenta como original verificado.", "badge warning"));
      if (typeof evidence.sourceSha256 === "string") resultHost.append(make("p", "SHA-256 declarado del original: " + evidence.sourceSha256, "muted compact"));
      if (evidence.text !== null && evidence.text !== undefined)
        resultHost.append(make("h5", "Texto derivado"), make("pre", evidence.text, "code-evaluation-review-citation-text"));
      return;
    }
    if (!hashesValid) throw new Error("La respuesta no contiene hashes verificables para el rango físico.");
    resultHost.append(make("p", "Original y rango revalidados por el servidor en esta consulta.", "badge"),
      make("p", `Rango de bytes [${evidence.byteOffset}, ${evidence.byteOffset + evidence.byteLength})`, "compact"),
      make("p", "SHA-256 del original: " + evidence.sourceSha256, "muted compact"),
      make("p", "SHA-256 del rango: " + evidence.rangeSha256, "muted compact"));
    if (evidence.obsolete === true || evidence.stale === true || evidence.storedObsolete === true
      || evidence.analysisCurrent === false) {
      resultHost.append(make("p", "La cita se pudo leer, pero el análisis figura obsoleto o no vigente; no se presenta como estado actual.", "badge warning"));
    }
    resultHost.append(make("h5", "Texto extraído del rango"),
      make("pre", evidence.text === null || evidence.text === undefined
        ? "El rango se verificó, pero no hay texto decodificado disponible."
        : evidence.text, "code-evaluation-review-citation-text"));
  }

  async function verifyCitation(state, evidenceId, requestKey, buttonNode, resultHost) {
    if (!currentRequest(state, state.ownGeneration) || buttonNode.disabled) return;
    const existing = state.citationRequests.get(requestKey);
    existing?.controller.abort();
    const controller = new AbortController();
    const parentAbort = () => controller.abort();
    state.controller.signal.addEventListener("abort", parentAbort, { once: true });
    state.context.signal?.addEventListener("abort", parentAbort, { once: true });
    const request = { controller, buttonNode, resultHost };
    state.citationRequests.set(requestKey, request);
    buttonNode.disabled = true;
    resultHost.hidden = false;
    resultHost.replaceChildren(make("p", "Leyendo y revalidando la cita original…", "muted compact"));
    try {
      const evidence = await getJson(citationUrl(state, evidenceId), controller.signal);
      if (!currentRequest(state, state.ownGeneration) || controller.signal.aborted
        || state.citationRequests.get(requestKey) !== request) return;
      renderVerifiedCitation(resultHost, evidenceId, state, evidence);
    } catch (error) {
      if (!currentRequest(state, state.ownGeneration) || controller.signal.aborted
        || state.citationRequests.get(requestKey) !== request) return;
      resultHost.replaceChildren(make("p", "No se pudo verificar esta cita: "
        + (error?.message || "respuesta no disponible"), "badge warning"));
    } finally {
      state.controller.signal.removeEventListener("abort", parentAbort);
      state.context.signal?.removeEventListener("abort", parentAbort);
      const ownsRequest = state.citationRequests.get(requestKey) === request;
      if (ownsRequest) state.citationRequests.delete(requestKey);
      if (ownsRequest && currentRequest(state, state.ownGeneration)) buttonNode.disabled = false;
    }
  }

  function abortCitationRequests(state) {
    for (const request of state.citationRequests.values()) {
      request.controller.abort();
      request.buttonNode.disabled = false;
      request.resultHost.hidden = false;
      request.resultHost.replaceChildren(make("p", "Lectura cancelada al actualizar la revisión.", "muted compact"));
    }
    state.citationRequests.clear();
  }

  async function postJson(url, body, signal) {
    let response;
    try {
      response = await fetch(url, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify(body),
        signal
      });
    } catch (error) {
      if (signal.aborted) throw error;
      const uncertain = new Error("La solicitud no confirmó su respuesta.");
      uncertain.outcomeUncertain = true;
      throw uncertain;
    }
    let value = null;
    try { value = await response.json(); } catch { /* checked below */ }
    if (!response.ok) {
      const error = new Error(typeof value?.message === "string" ? value.message : typeof value?.error === "string" ? value.error : "La escritura respondió HTTP " + response.status + ".");
      if (response.status >= 500) error.outcomeUncertain = true;
      throw error;
    }
    if (!value || typeof value !== "object") {
      const uncertain = new Error("El servidor aceptó la escritura pero no devolvió un recibo verificable.");
      uncertain.outcomeUncertain = true;
      throw uncertain;
    }
    return value;
  }

  function isWritable(state) {
    const data = state.data;
    return !state.busy && !state.uncertain && data?.current === true && data?.readOnly !== true
      && data?.analysisCurrent === true && data?.run?.outcome === "Frozen"
      && data.run.id === state.context.runId && data.run.outputSha256 === state.context.outputSha256
      && state.context.historical !== true;
  }

  function syncControls(state) {
    const writable = isWritable(state);
    state.exportDraftButton.disabled = state.busy || !state.data;
    state.importDraftInput.disabled = !writable;
    state.refreshButton.disabled = state.busy;
    state.prepareButton.disabled = !writable || selectedJudgmentCount(state) === 0 || !validReviewer(state);
    state.runButton.disabled = !writable || !state.selectedPlanId || state.planDetail?.plan?.id !== state.selectedPlanId;
    state.dimensionFilter.disabled = state.busy;
    state.claimStateFilter.disabled = state.busy;
    state.claimPrev.disabled = state.busy || state.claimOffset <= 0;
    state.claimNext.disabled = state.busy || state.data?.claims?.partial !== true;
    state.planPrev.disabled = state.busy || state.planOffset <= 0;
    state.planNext.disabled = state.busy || state.data?.plans?.partial !== true;
    state.loadPlanButton.disabled = state.busy || !state.selectedPlanId;
    for (const control of state.draftControls) control.disabled = state.busy || !writable;
    state.reviewerInput.disabled = state.busy || !writable;
    state.maxClaims.disabled = state.busy || !writable;
    state.maxJudgments.disabled = state.busy || !writable;
    if (!state.busy) state.draftCount.textContent = `Borradores en memoria: ${selectedJudgmentCount(state)}. Las afirmaciones sin dictamen siguen pendientes; los desconocidos se contabilizan como abstención, sin afirmar que fueron revisados.`;
  }

  function selectedJudgmentCount(state) {
    let count = 0;
    for (const draft of state.drafts.values()) if (draft.outcome) count++;
    return count;
  }

  function validReviewer(state) {
    return /^[A-Za-z0-9_-]{1,80}$/.test(state.reviewerInput.value.trim());
  }

  function onDraftChange(state) {
    if (state.draftCount) state.draftCount.textContent = `Borradores en memoria: ${selectedJudgmentCount(state)}. Las afirmaciones sin dictamen siguen pendientes; los desconocidos se contabilizan como abstención, sin afirmar que fueron revisados.`;
    syncControls(state);
  }

  function draftFor(state, claim) {
    let draft = state.drafts.get(claim.claimId);
    if (!draft) {
      draft = { outcome: "", evidenceIds: new Set(), referenceKey: "", duplicateOfClaimId: "", reasonCode: "" };
      state.drafts.set(claim.claimId, draft);
    }
    return draft;
  }

  function draftScope(state) {
    const keys = ["source", "snapshotId", "profileId", "generation", "configuration", "protocolId", "runId", "outputSha256"];
    return Object.fromEntries(keys.map(key => [key, state.context[key]]));
  }

  function exportDraft(state) {
    if (state.busy || !state.data) return;
    try {
      const drafts = [...state.drafts].filter(([, d]) => d.outcome || d.reasonCode || d.referenceKey || d.duplicateOfClaimId || d.evidenceIds.size)
        .map(([claimId, d]) => ({ claimId, outcome: d.outcome, reasonCode: d.reasonCode,
          referenceKey: d.referenceKey, duplicateOfClaimId: d.duplicateOfClaimId, evidenceIds: [...d.evidenceIds] }));
      const payload = { version: "abl-evaluation-review-draft/1", scope: draftScope(state),
        reviewerDeclaration: state.reviewerInput.value, drafts };
      const text = JSON.stringify(payload, null, 2);
      if (drafts.length > 500 || new TextEncoder().encode(text).length > 256 * 1024)
        throw new Error("El borrador supera 500 dictámenes o 256 KiB.");
      const url = URL.createObjectURL(new Blob([text], { type: "application/json" }));
      const link = make("a");
      link.href = url;
      link.download = "revision-" + state.context.runId + ".json";
      try { link.click(); } finally { URL.revokeObjectURL(url); }
      status(state, "Borrador descargado. No se guardó ni aprobó ningún dictamen en el servidor; conserva el archivo en un lugar privado.");
    } catch (error) { status(state, error.message || "No se pudo descargar el borrador.", true); }
  }

  async function importDraft(state, file) {
    if (!file || !isWritable(state)) return;
    if ([...state.drafts.values()].some(d => d.outcome || d.reasonCode || d.referenceKey || d.duplicateOfClaimId || d.evidenceIds.size)) {
      status(state, "Hay cambios en el borrador actual. Descárgalo y vuelve a abrir la revisión antes de importar; no se sobrescribió nada.", true);
      return;
    }
    const ownGeneration = generation;
    state.busy = true;
    syncControls(state);
    status(state, "Verificando archivo y afirmaciones contra el paquete congelado. No se enviarán escrituras.");
    try {
      if (!Number.isSafeInteger(file.size) || file.size < 1 || file.size > 256 * 1024)
        throw new Error("El archivo debe tener entre 1 byte y 256 KiB.");
      const text = await file.text();
      if (new TextEncoder().encode(text).length > 256 * 1024) throw new Error("Archivo demasiado grande.");
      const payload = JSON.parse(text);
      if (payload?.version !== "abl-evaluation-review-draft/1"
        || Object.entries(draftScope(state)).some(([key, value]) => payload.scope?.[key] !== value))
        throw new Error("El borrador pertenece a otra fuente, revisión, perfil, configuración, protocolo o paquete congelado.");
      if (typeof payload.reviewerDeclaration !== "string" || !/^[A-Za-z0-9_-]{0,80}$/.test(payload.reviewerDeclaration))
        throw new Error("Declaración de revisor inválida.");
      if (!Array.isArray(payload.drafts) || payload.drafts.length > 500) throw new Error("Lista de borradores inválida.");
      const next = new Map();
      for (const row of payload.drafts) {
        if (!row || typeof row.claimId !== "string" || !row.claimId || row.claimId.length > 256 || next.has(row.claimId)
          || typeof row.outcome !== "string" || (row.outcome && !outcomes.some(([value]) => value === row.outcome))
          || typeof row.reasonCode !== "string" || !/^[A-Za-z0-9_-]{0,80}$/.test(row.reasonCode)
          || typeof row.referenceKey !== "string" || (row.referenceKey && !/^[0-9a-f]{64}$/.test(row.referenceKey))
          || typeof row.duplicateOfClaimId !== "string" || row.duplicateOfClaimId.length > 256
          || !Array.isArray(row.evidenceIds) || row.evidenceIds.length > 500
          || row.evidenceIds.some(id => typeof id !== "string" || !id || id.length > 256)
          || new Set(row.evidenceIds).size !== row.evidenceIds.length)
          throw new Error("El archivo contiene un dictamen inválido o repetido.");
        next.set(row.claimId, { ...row, evidenceIds: new Set(row.evidenceIds) });
      }
      const needed = new Set([...next.keys(), ...[...next.values()].map(d => d.duplicateOfClaimId).filter(Boolean)]);
      const verified = new Map();
      let offset = 0;
      let total = null;
      while (needed.size) {
        if (!currentRequest(state, ownGeneration)) return;
        const response = await getJson(page(baseUrl(state.context) + "/claims", {
          generation: state.context.generation, claimOffset: offset, claimTake, planOffset: 0, planTake: 1, historical: "false"
        }), state.controller.signal);
        if (!currentRequest(state, ownGeneration)) return;
        if (response?.snapshotId !== state.context.snapshotId || response.profileId !== state.context.profileId
          || response.generation !== state.context.generation || response.protocolId !== state.context.protocolId
          || response.run?.id !== state.context.runId || response.run.outputSha256 !== state.context.outputSha256
          || !isWritable({ ...state, data: response, busy: false })) {
          state.data = null;
          throw new Error("El paquete cambió o dejó de estar vigente durante la importación.");
        }
        const claims = response.claims;
        if (!Array.isArray(claims?.items) || claims.items.length > claimTake || claims.offset !== offset
          || !Number.isSafeInteger(claims.total) || claims.total < 0 || claims.total > 20000
          || (total !== null && total !== claims.total)) throw new Error("Paginación de afirmaciones inválida.");
        total = claims.total;
        for (const claim of claims.items) {
          if (verified.has(claim.claimId)) throw new Error("La consulta repitió una afirmación.");
          verified.set(claim.claimId, claim);
          needed.delete(claim.claimId);
        }
        offset += claims.items.length;
        if (!needed.size) break;
        if (!claims.items.length || claims.partial !== true || offset >= total)
          throw new Error("El archivo cita afirmaciones que no pertenecen al paquete seleccionado.");
      }
      for (const [id, draft] of next) {
        const claim = verified.get(id);
        if ((draft.outcome && (claim.unknown === true ? draft.outcome !== "Abstained" : draft.outcome === "Abstained"))
          || [...draft.evidenceIds].some(e => !claim.evidenceIds?.includes(e))
          || (draft.referenceKey && (draft.outcome !== "CorrectSupported" || claim.dimension === "Evidence"))
          || (draft.duplicateOfClaimId && (draft.outcome !== "Duplicate" || draft.duplicateOfClaimId === id
            || verified.get(draft.duplicateOfClaimId)?.dimension !== claim.dimension)))
          throw new Error("Un dictamen no respeta el estado o la evidencia de su afirmación.");
      }
      if (!currentRequest(state, ownGeneration)) return;
      const importedCount = next.size;
      state.drafts = next;
      for (const [id, claim] of verified) state.claimCache.set(id, claim);
      state.reviewerInput.value = payload.reviewerDeclaration;
      renderClaims(state);
      status(state, `Se recuperaron ${importedCount} borradores verificados. Revisa y usa Preparar dictámenes explícitamente; no se envió ninguna escritura.`);
    } catch (error) {
      if (currentRequest(state, ownGeneration)) status(state, error.message || "No se pudo importar; el borrador anterior permanece intacto.", true);
    } finally {
      if (currentRequest(state, ownGeneration)) { state.busy = false; state.importDraftInput.value = ""; syncControls(state); }
    }
  }

  function renderClaims(state) {
    state.claimHost.replaceChildren();
    state.draftControls = [];
    const inventory = state.data?.claimInventory;
    state.claimInventory.textContent = inventory
      ? `Paquete completo: ${inventory.total} afirmaciones; ${inventory.known} conocidas y ${inventory.unknown} desconocidas. Conocida no significa correcta. El filtro no cambia las métricas ni marca revisión humana.`
      : "Inventario global no disponible. Esta página no demuestra cobertura completa.";
    const items = Array.isArray(state.data?.claims?.items) ? state.data.claims.items : [];
    state.claimPage.textContent = `Afirmaciones: ${state.data?.claims?.total ?? "?"} total · página desde ${state.data?.claims?.offset ?? state.claimOffset} · ${state.data?.claims?.partial ? "hay más páginas" : "última página"}.`;
    if (!items.length) state.claimHost.append(make("p", "No hay afirmaciones en esta página del run congelado.", "muted compact"));
    for (const claim of items) if (claim && typeof claim.claimId === "string") state.claimCache.set(claim.claimId, claim);
    items.forEach((claim, index) => {
      if (!claim || typeof claim.claimId !== "string") return;
      const draft = draftFor(state, claim);
      const article = make("article", null, "panel code-evaluation-review-claim");
      article.dataset.claimId = claim.claimId;
      article.id = "code-evaluation-review-claim-" + (index + 1);
      article.append(make("h4", `${display(claim.dimension)} · ${display(claim.fieldKey, "afirmación sin campo")}`),
        make("p", `Clave de propuesta: ${display(claim.candidateKey)} · claim: ${claim.claimId}`, "muted compact"),
        make("p", claim.unknown === true ? "Estado de origen: desconocido. Este claim sólo admite Abstained; no se preselecciona ni se crea dictamen automáticamente." : "Estado de origen: conocido en el paquete congelado; requiere una decisión explícita.", claim.unknown === true ? "badge warning" : "muted compact"));
      if (claim.concept !== null && claim.concept !== undefined) article.append(make("p", "Concepto declarado: " + display(claim.concept), "compact"));
      if (claim.summary !== null && claim.summary !== undefined) article.append(make("p", "Resumen de propuesta: " + display(claim.summary), "compact"));
      if (claim.proposal !== null && claim.proposal !== undefined) article.append(make("p", "Propuesta congelada: " + display(claim.proposal), "code-evaluation-review-proposal"));
      const evidenceIds = Array.isArray(claim.evidenceIds) ? [...new Set(claim.evidenceIds.filter(id => typeof id === "string"))] : [];
      const evidenceGroup = make("fieldset", null, "code-evaluation-review-evidence");
      evidenceGroup.append(make("legend", "Evidencia citada por la afirmación"));
      if (claim.evidencePartial === true) evidenceGroup.append(make("p",
        `Lista parcial: se muestran ${evidenceIds.length} de ${display(claim.evidenceTotal, "un total no informado")} IDs. No se infiere cobertura de la evidencia omitida.`, "badge warning"));
      if (!evidenceIds.length) evidenceGroup.append(make("p", "El paquete no registra identificadores de evidencia para esta afirmación.", "muted compact"));
      else {
        evidenceGroup.append(make("p", "Selecciona sólo los IDs de evidencia del paquete; no se carga contenido de referencia.", "muted compact"));
        for (const [evidenceIndex, evidenceId] of evidenceIds.entries()) {
          const label = make("label", null, "code-evaluation-review-evidence-item");
          const checkbox = document.createElement("input");
          checkbox.type = "checkbox";
          checkbox.dataset.judgmentEvidence = "true";
          checkbox.value = evidenceId;
          checkbox.checked = draft.evidenceIds.has(evidenceId);
          checkbox.id = `code-evaluation-review-claim-${index + 1}-evidence-${evidenceIndex + 1}`;
          checkbox.addEventListener("change", () => {
            if (checkbox.checked) draft.evidenceIds.add(evidenceId); else draft.evidenceIds.delete(evidenceId);
            onDraftChange(state);
          });
          state.draftControls.push(checkbox);
          label.append(checkbox, make("span", evidenceId));
          const evidenceControls = make("div", null, "code-evaluation-review-evidence-row");
          evidenceControls.append(label);
          const verify = button(`code-evaluation-review-claim-${index + 1}-evidence-${evidenceIndex + 1}-verify`, "Verificar cita");
          verify.dataset.reviewCitationOpen = "true";
          verify.dataset.claimId = claim.claimId;
          verify.dataset.evidenceId = evidenceId;
          const verified = make("div", null, "code-evaluation-review-citation-result");
          verified.id = `code-evaluation-review-claim-${index + 1}-evidence-${evidenceIndex + 1}-citation-result`;
          verified.dataset.reviewCitationResult = "true";
          verified.hidden = true;
          const requestKey = claim.claimId + "\u0000" + evidenceId;
          verify.addEventListener("click", () => void verifyCitation(state, evidenceId, requestKey, verify, verified));
          evidenceControls.append(verify);
          evidenceGroup.append(evidenceControls, verified);
        }
      }
      article.append(evidenceGroup);
      const controls = make("div", null, "code-evaluation-review-judgment");
      const outcomeLabel = make("label", "Dictamen explícito");
      const outcomeSelect = document.createElement("select");
      outcomeSelect.dataset.judgmentOutcome = "true";
      outcomeSelect.id = `code-evaluation-review-claim-${index + 1}-outcome`;
      outcomeSelect.append(option("", "Sin dictamen"));
      for (const [value, label] of outcomes) {
        if (claim.unknown === true && value !== "Abstained") continue;
        if (claim.unknown !== true && value === "Abstained") continue;
        outcomeSelect.append(option(value, label));
      }
      outcomeSelect.value = draft.outcome;
      outcomeSelect.addEventListener("change", () => { draft.outcome = outcomeSelect.value; updateClaimFields(); onDraftChange(state); });
      outcomeLabel.append(outcomeSelect);

      const reason = field(`code-evaluation-review-claim-${index + 1}-reason`, "Motivo codificado", { maxLength: 80, pattern: "[A-Za-z0-9_-]{1,80}" });
      reason.input.dataset.judgmentReasonCode = "true";
      reason.input.value = draft.reasonCode;
      reason.input.addEventListener("input", () => { draft.reasonCode = reason.input.value; onDraftChange(state); });

      const ref = field(`code-evaluation-review-claim-${index + 1}-reference-key`, "Clave opaca de referencia (SHA-256, opcional)", { maxLength: 64, pattern: "[0-9a-f]{64}" });
      ref.input.dataset.judgmentReferenceKey = "true";
      ref.input.value = draft.referenceKey;
      ref.input.addEventListener("input", () => { draft.referenceKey = ref.input.value.trim(); onDraftChange(state); });

      const duplicate = select(`code-evaluation-review-claim-${index + 1}-duplicate`, "Afirmación canónica (sólo Duplicate)");
      duplicate.select.dataset.judgmentDuplicateOf = "true";
      duplicate.select.append(option("", "Sin afirmación canónica"));
      const candidates = [...state.claimCache.values()].filter(other => other.claimId !== claim.claimId
        && other.dimension === claim.dimension && other.unknown !== true);
      for (const other of candidates) duplicate.select.append(option(other.claimId, `${other.claimId} · ${display(other.candidateKey)}`));
      duplicate.select.value = draft.duplicateOfClaimId;
      duplicate.select.addEventListener("change", () => { draft.duplicateOfClaimId = duplicate.select.value; onDraftChange(state); });

      function updateClaimFields() {
        const isCorrect = draft.outcome === "CorrectSupported" && claim.dimension !== "Evidence";
        ref.input.disabled = !isCorrect;
        if (!isCorrect) ref.input.value = "";
        const isDuplicate = draft.outcome === "Duplicate";
        duplicate.select.disabled = !isDuplicate;
        if (!isDuplicate) duplicate.select.value = "";
      }
      state.draftControls.push(outcomeSelect, reason.input, ref.input, duplicate.select);
      controls.append(outcomeLabel, reason.label, ref.label, duplicate.label);
      article.append(controls);
      state.claimHost.append(article);
      updateClaimFields();
    });
    syncControls(state);
  }

  function renderPlans(state) {
    const items = Array.isArray(state.data?.plans?.items) ? state.data.plans.items : [];
    const prior = state.selectedPlanId || state.planSelect.value;
    state.planSelect.replaceChildren(option("", "Selecciona un plan preparado"));
    for (const summary of items) {
      if (!summary || typeof summary.id !== "string") continue;
      state.planSelect.append(option(summary.id, `${summary.id} · ${display(summary.taskState)} · ${summary.judgmentCount ?? 0} dictámenes`));
    }
    if (prior && !items.some(item => item?.id === prior))
      state.planSelect.append(option(prior, "Plan seleccionado fuera de esta página · " + prior));
    state.planSelect.value = prior || "";
    state.selectedPlanId = state.planSelect.value || null;
    state.planPage.textContent = `Planes: ${state.data?.plans?.total ?? "?"} total · página desde ${state.data?.plans?.offset ?? state.planOffset} · ${state.data?.plans?.partial ? "hay más páginas" : "última página"}.`;
    syncControls(state);
  }

  function renderPlan(state) {
    state.planHost.replaceChildren();
    const detail = state.planDetail;
    if (!detail) return;
    const plan = detail.plan;
    if (!plan) return;
    const header = make("section", null, "panel code-evaluation-review-plan");
    header.append(make("h3", "Plan de dictámenes seleccionado"),
      make("p", `Plan ${display(plan.id)} · run ${display(plan.runId)} · SHA de entrada ${display(plan.inputSha256)}.`, "compact"),
      make("p", `Tarea ${display(plan.taskId)} · estado ${display(plan.taskState)} · dictámenes declarados ${display(plan.judgmentCount)}.`, "compact"),
      make("p", `Declaración funcional/ficticia: ${display(plan.reviewerDeclaration)}. No autentica identidad ni independencia.`, "muted compact"));
    if (detail.scopeStatement) header.append(make("p", detail.scopeStatement, "muted compact"));
    const judgments = Array.isArray(plan.spec?.judgments) ? plan.spec.judgments : [];
    header.append(make("h4", `Dictámenes persistidos (${judgments.length})`));
    if (judgments.length) {
      const rows = judgments.map(item => [item.claimId, item.outcome, item.referenceKey, item.duplicateOfClaimId,
        Array.isArray(item.evidenceIds) ? item.evidenceIds.join(", ") : null, item.reasonCode]);
      header.append(simpleTable(["Claim ID", "Resultado", "Clave opaca", "Canónico", "Evidence IDs", "Motivo"], rows, "Dictámenes persistidos del plan"));
    } else header.append(make("p", "Plan sin dictámenes declarados.", "muted compact"));
    const results = detail.results || {};
    const resultItems = Array.isArray(results.items) ? results.items : [];
    header.append(make("p", `Resultados registrados: ${results.total ?? resultItems.length}; página desde ${results.offset ?? 0}. ${results.partial === true ? "Hay resultados adicionales fuera de esta página." : "No hay otra página registrada."}`, "muted compact"));
    for (const view of resultItems) {
      const result = view?.result || view;
      const measurement = result?.measurement;
      const card = make("section", null, "code-evaluation-review-measurement");
      card.append(make("h4", `Medición técnica ${display(result?.id)} · ${view?.current === true ? "actual" : view?.current === false ? "histórica/no vigente" : "vigencia no confirmada"}`));
      if (!measurement) {
        card.append(make("p", "No hay medición en este resultado.", "muted compact"));
      } else {
        card.append(make("p", `Completa: ${measurement.complete === true ? "sí" : "no"} · dictámenes pendientes ${display(measurement.pendingClaims)} · decisión técnica ${display(measurement.decision)}. Esto no acepta F2.`, "badge warning"));
        const rows = (Array.isArray(measurement.metrics) ? measurement.metrics : []).map(metric => [
          metric.dimension, metric.claims, metric.unknown, metric.pending, metric.correctSupported,
          metric.incorrect, metric.insufficientEvidence, metric.notAdjudicable, metric.duplicates,
          metric.unmatchedCorrect, metric.unmatchedReference,
          fraction(metric.precision), fraction(metric.recall), metric.criterionState
        ]);
        card.append(metricTable(rows));
        if (Array.isArray(measurement.limits) && measurement.limits.length)
          card.append(make("p", "Límites: " + measurement.limits.join(", ") + ".", "muted compact"));
      }
      header.append(card);
    }
    state.resultPage.textContent = `Resultados: ${results.total ?? resultItems.length} total · offset ${results.offset ?? state.resultOffset} · ${results.partial === true ? "hay más páginas" : "última página"}.`;
    state.resultPrev.disabled = state.busy || state.resultOffset <= 0;
    state.resultNext.disabled = state.busy || results.partial !== true;
    state.planHost.append(header);
  }

  function simpleTable(headers, rows, label) {
    const region = make("div", null, "scroll-table code-evaluation-review-metrics");
    region.tabIndex = 0;
    region.setAttribute("role", "region");
    region.setAttribute("aria-label", label);
    const table = document.createElement("table");
    const thead = document.createElement("thead");
    const head = document.createElement("tr");
    for (const text of headers) { const cell = make("th", text); cell.scope = "col"; head.append(cell); }
    thead.append(head);
    const tbody = document.createElement("tbody");
    for (const row of rows) { const tr = document.createElement("tr"); for (const value of row) tr.append(make("td", display(value))); tbody.append(tr); }
    table.append(thead, tbody); region.append(table); return region;
  }

  function fraction(value) {
    if (value === null || value === undefined) return "null (sin fracción)";
    return `${display(value.numerator)}/${display(value.denominator)} · valor ${display(value.value)}`;
  }

  function metricTable(rows) {
    const region = make("div", null, "scroll-table code-evaluation-review-metrics");
    region.tabIndex = 0;
    region.setAttribute("role", "region");
    region.setAttribute("aria-label", "Métricas técnicas por dimensión");
    const table = document.createElement("table");
    const thead = document.createElement("thead");
    const head = document.createElement("tr");
    for (const text of ["Dimensión", "Claims", "Desconocidas", "Pendientes", "Correctas con soporte", "Incorrectas", "Insuficiente evidencia", "No adjudicables", "Duplicadas", "Correctas sin emparejar", "Referencias sin emparejar", "Precisión (fracción)", "Recall (fracción)", "Criterio"]) {
      const cell = make("th", text); cell.scope = "col"; head.append(cell);
    }
    thead.append(head);
    const tbody = document.createElement("tbody");
    for (const row of rows) {
      const tr = document.createElement("tr");
      for (const value of row) tr.append(make("td", display(value)));
      tbody.append(tr);
    }
    table.append(thead, tbody); region.append(table); return region;
  }

  function renderPage(state) {
    const data = state.data;
    const canWrite = isWritable({ ...state, busy: false, uncertain: false });
    state.scope.textContent = `Fuente ${display(state.context.source)} · snapshot ${display(data?.snapshotId)} · perfil ${display(data?.profileId)} · generación ${display(data?.generation)} · protocolo ${display(data?.protocolId)} · salida ${display(data?.run?.id)} · SHA de paquete ${display(data?.run?.outputSha256)} · estado ${display(data?.run?.outcome)}${state.context.historical ? " · histórica/solo lectura" : ""}.`;
    state.warning.textContent = canWrite
      ? "La salida congelada se revisa mediante declaraciones locales. No se importa contenido de referencia ni se declara aceptación de F2."
      : "La respuesta no habilita escritura para esta salida/snapshot. Se mantienen deshabilitados preparación y cálculo hasta una lectura válida y vigente.";
    state.warning.className = canWrite ? "muted compact" : "badge warning";
    state.warningList.replaceChildren();
    for (const item of Array.isArray(data?.warnings) ? data.warnings : []) state.warningList.append(make("li", display(item)));
    renderClaims(state);
    renderPlans(state);
    renderPlan(state);
    syncControls(state);
  }

  function readUrl(state) {
    return page(baseUrl(state.context) + "/claims", {
      generation: state.context.generation,
      claimOffset: state.claimOffset,
      dimension: state.dimensionFilter.value || null,
      claimState: state.claimStateFilter.value || null,
      claimTake,
      planOffset: state.planOffset,
      planTake,
      historical: state.context.historical === true ? "true" : "false"
    });
  }

  async function refresh(state, manual = false, allowBusy = false) {
    if (state.busy && !allowBusy) return false;
    const ownGeneration = generation;
    abortCitationRequests(state);
    state.readController?.abort();
    const controller = new AbortController();
    state.readController = controller;
    const parentAbort = () => controller.abort();
    state.context.signal?.addEventListener("abort", parentAbort, { once: true });
    if (manual) status(state, "Actualizando claims y planes desde el servidor.");
    state.refreshButton.disabled = true;
    try {
      const data = await getJson(readUrl(state), controller.signal);
      if (!currentRequest(state, ownGeneration) || controller.signal.aborted) return false;
      if (data?.snapshotId !== state.context.snapshotId || data?.profileId !== state.context.profileId
        || data?.generation !== state.context.generation || data?.protocolId !== state.context.protocolId
        || data?.run?.id !== state.context.runId || data?.run?.outcome !== "Frozen"
        || data?.run?.outputSha256 !== state.context.outputSha256) {
        throw new Error("La respuesta no coincide con el protocolo, run congelado, paquete o activación seleccionados.");
      }
      if ((state.dimensionFilter.value || state.claimStateFilter.value)
        && (data.claimFilter?.dimension !== (state.dimensionFilter.value || null)
          || data.claimFilter?.state !== (state.claimStateFilter.value || null)))
        throw new Error("El servidor no confirmó el filtro solicitado; no se mostrará una cola distinta.");
      state.uncertain = false;
      state.data = data;
      renderPage(state);
      status(state, "Claims y planes leídos; no se modificaron dictámenes ni mediciones.");
      return state.selectedPlanId ? await loadPlan(state, state.selectedPlanId, allowBusy) : true;
    } catch (error) {
      if (!currentRequest(state, ownGeneration) || controller.signal.aborted) return false;
      state.data = null;
      state.planDetail = null;
      state.planHost.replaceChildren();
      state.claimHost.replaceChildren();
      state.draftControls = [];
      renderPage(state);
      status(state, error?.message || "No se pudo actualizar la lectura de revisión.", true);
      return false;
    } finally {
      state.context.signal?.removeEventListener("abort", parentAbort);
      if (currentRequest(state, ownGeneration)) state.refreshButton.disabled = state.busy;
    }
  }

  async function loadPlan(state, planId, allowBusy = false) {
    if (!planId || state.busy && !allowBusy) return false;
    const ownGeneration = generation;
    state.readController?.abort();
    const controller = new AbortController();
    state.readController = controller;
    const parentAbort = () => controller.abort();
    state.context.signal?.addEventListener("abort", parentAbort, { once: true });
    state.planHost.replaceChildren(make("p", "Leyendo el plan y sus mediciones registradas.", "muted compact"));
    try {
      const url = page(baseUrl(state.context) + "/plans/" + encodeURIComponent(planId), {
        generation: state.context.generation,
        historical: state.context.historical === true ? "true" : "false",
        resultOffset: state.resultOffset,
        resultTake: 10
      });
      const detail = await getJson(url, controller.signal);
      if (!currentRequest(state, ownGeneration) || controller.signal.aborted || state.selectedPlanId !== planId) return false;
      if (detail?.snapshotId !== state.context.snapshotId || detail?.profileId !== state.context.profileId
        || detail?.generation !== state.context.generation || detail?.protocolId !== state.context.protocolId
        || detail?.run?.id !== state.context.runId || detail?.run?.outcome !== "Frozen"
        || detail?.run?.outputSha256 !== state.context.outputSha256 || detail?.plan?.id !== planId
        || detail?.plan?.runId !== state.context.runId) {
        throw new Error("El plan no pertenece al run y al contexto fijados.");
      }
      state.planDetail = detail;
      renderPlan(state);
      syncControls(state);
      return true;
    } catch (error) {
      if (!currentRequest(state, ownGeneration) || controller.signal.aborted) return false;
      state.data = null;
      state.planDetail = null;
      state.claimHost.replaceChildren();
      state.planHost.replaceChildren();
      state.draftControls = [];
      renderPage(state);
      state.planHost.replaceChildren(make("p", error?.message || "No se pudo rehidratar el plan seleccionado.", "badge warning"));
      status(state, error?.message || "No se pudo rehidratar el plan seleccionado.", true);
      return false;
    } finally {
      state.context.signal?.removeEventListener("abort", parentAbort);
    }
  }

  function buildJudgments(state) {
    const rows = [];
    for (const [claimId, draft] of state.drafts) {
      if (!draft.outcome) continue;
      const claim = state.claimCache.get(claimId);
      if (!claim) throw new Error("Hay un borrador cuya afirmación no está verificada en este run.");
      if (claim.unknown === true && draft.outcome !== "Abstained") throw new Error("Un claim desconocido sólo puede recibir Abstained.");
      if (claim.unknown !== true && draft.outcome === "Abstained") throw new Error("Abstained se reserva para claims desconocidos.");
      if (!/^[A-Za-z0-9_-]{1,80}$/.test(draft.reasonCode.trim())) throw new Error("Cada dictamen seleccionado requiere un motivo codificado de 1 a 80 caracteres.");
      const evidenceIds = [...draft.evidenceIds].filter(id => Array.isArray(claim.evidenceIds) && claim.evidenceIds.includes(id));
      if (draft.outcome === "CorrectSupported" && evidenceIds.length === 0) throw new Error("CorrectSupported requiere seleccionar evidencia citada por ese claim.");
      let referenceKey = null;
      if (draft.referenceKey.trim()) {
        if (draft.outcome !== "CorrectSupported" || claim.dimension === "Evidence" || !/^[0-9a-f]{64}$/.test(draft.referenceKey.trim()))
          throw new Error("La clave de referencia sólo acepta SHA-256 opaco para CorrectSupported fuera de Evidence.");
        referenceKey = draft.referenceKey.trim();
      }
      let duplicateOfClaimId = null;
      if (draft.outcome === "Duplicate") {
        const other = state.claimCache.get(draft.duplicateOfClaimId);
        const otherDraft = state.drafts.get(draft.duplicateOfClaimId);
        if (!other || other.dimension !== claim.dimension || other.unknown === true || !otherDraft
          || !["CorrectSupported", "Incorrect", "InsufficientEvidence", "NotAdjudicable"].includes(otherDraft.outcome))
          throw new Error("Duplicate requiere una afirmación canónica explícitamente adjudicada en la misma dimensión.");
        duplicateOfClaimId = other.claimId;
      } else if (draft.duplicateOfClaimId) {
        throw new Error("Sólo Duplicate puede declarar afirmación canónica.");
      }
      rows.push({ claimId, outcome: draft.outcome, referenceKey, duplicateOfClaimId, evidenceIds, reasonCode: draft.reasonCode.trim() });
    }
    if (!rows.length) throw new Error("Selecciona explícitamente al menos un dictamen; los claims omitidos seguirán pendientes.");
    if (rows.length > 500) throw new Error("El máximo de preparación es 500 dictámenes por plan.");
    const bodyBytes = new TextEncoder().encode(JSON.stringify(rows)).length;
    if (bodyBytes > 256 * 1024) throw new Error("El borrador excede el límite de 256 KiB.");
    return rows;
  }

  function postUrl(state, suffix) {
    return baseUrl(state.context) + suffix + "?configuration=" + encodeURIComponent(state.context.configuration);
  }

  async function mutate(state, action, url, body) {
    if (!isWritable(state)) return;
    const ownGeneration = generation;
    state.writeController?.abort();
    const controller = new AbortController();
    state.writeController = controller;
    const parentAbort = () => controller.abort();
    state.context.signal?.addEventListener("abort", parentAbort, { once: true });
    state.busy = true;
    syncControls(state);
    status(state, action + " en curso. No se repetirá automáticamente.");
    try {
      const receipt = await postJson(url, body, controller.signal);
      if (!currentRequest(state, ownGeneration) || controller.signal.aborted) return;
      state.uncertain = false;
      state.lastReceipt = receipt;
      if (receipt?.plan?.id) {
        state.selectedPlanId = receipt.plan.id;
        state.planSelect.value = receipt.plan.id;
        state.planDetail = null;
      }
      renderPlan(state);
      const refreshed = await refresh(state, false, true);
      if (!refreshed) {
        status(state, `${action} confirmado, pero la relectura falló. No se repetirá la escritura; usa Actualizar para consultar lo persistido.`, true);
      } else if (action === "Cálculo") {
        const result = receipt.result;
        const pending = result?.measurement?.pendingClaims;
        status(state, `Cálculo confirmado. Resultado ${display(result?.id, "pendiente/no informado")}; dictámenes pendientes ${display(pending)}. Es una medición técnica, no una aceptación de F2.`);
      } else {
        status(state, "Plan preparado y releído. No se calculó la medición ni se cambió el borrador en memoria.");
      }
    } catch (error) {
      if (!currentRequest(state, ownGeneration) || controller.signal.aborted) return;
      if (error?.outcomeUncertain) {
        state.uncertain = true;
        status(state, "Resultado de la escritura incierto. No se reintentará automáticamente; usa Actualizar para comprobar lo persistido antes de decidir otra acción.", true);
      } else {
        status(state, error?.message || (action + " rechazado."), true);
      }
    } finally {
      state.context.signal?.removeEventListener("abort", parentAbort);
      if (currentRequest(state, ownGeneration)) {
        state.busy = false;
        syncControls(state);
      }
    }
  }

  async function prepareJudgments(state) {
    if (!isWritable(state)) return;
    const reviewerDeclaration = state.reviewerInput.value.trim();
    if (!/^[A-Za-z0-9_-]{1,80}$/.test(reviewerDeclaration)) {
      status(state, "Usa una declaración funcional/ficticia de 1 a 80 letras, números, _ o -; no indiques identidad personal.", true);
      return;
    }
    let judgments;
    try { judgments = buildJudgments(state); }
    catch (error) { status(state, error.message, true); return; }
    const body = {
      expectedSnapshotId: state.context.snapshotId,
      expectedGeneration: state.context.generation,
      expectedOutputSha256: state.context.outputSha256,
      spec: { reviewerDeclaration, judgments }
    };
    const bytes = new TextEncoder().encode(JSON.stringify(body)).length;
    if (bytes > 256 * 1024) {
      status(state, "La solicitud completa excede el límite de 256 KiB.", true);
      return;
    }
    await mutate(state, "Preparación", postUrl(state, "/plans"), body);
  }

  async function runPlan(state) {
    if (!isWritable(state) || !state.selectedPlanId) return;
    const maxClaims = Number(state.maxClaims.value);
    const maxJudgments = Number(state.maxJudgments.value);
    if (!Number.isSafeInteger(maxClaims) || maxClaims < 1 || maxClaims > 20000
      || !Number.isSafeInteger(maxJudgments) || maxJudgments < 1 || maxJudgments > 40000) {
      status(state, "El presupuesto debe estar entre 1–20 000 claims y 1–40 000 dictámenes.", true);
      return;
    }
    const body = {
      expectedSnapshotId: state.context.snapshotId,
      expectedGeneration: state.context.generation,
      expectedOutputSha256: state.context.outputSha256,
      budget: { maxClaims, maxJudgments }
    };
    await mutate(state, "Cálculo", postUrl(state, "/plans/" + encodeURIComponent(state.selectedPlanId) + "/run"), body);
  }

  function draw(state) {
    const root = make("section", null, "panel code-evaluation-review-panel");
    root.id = "code-evaluation-review-panel";
    const header = make("header", null, "code-evaluation-review-header");
    const title = make("div");
    title.append(make("p", "Código · revisión humana declarada", "eyebrow"), make("h2", "Dictámenes y medición técnica"));
    const back = button("code-evaluation-review-back", "Volver a evaluación");
    back.addEventListener("click", state.context.onBack || (() => {}));
    header.append(title, back);
    root.append(header,
      make("p", "Sólo revisa claims del paquete congelado seleccionado. No se carga referencia reservada, no se ejecutan variantes y una medición técnica no acepta F2.", "muted compact"));
    state.status = make("p", "Leyendo claims y planes.", "muted compact");
    state.status.id = "code-evaluation-review-status";
    state.status.setAttribute("role", "status");
    state.status.setAttribute("aria-live", "polite");
    root.append(state.status);
    state.scope = make("p", "", "compact code-evaluation-review-scope");
    state.scope.id = "code-evaluation-review-scope";
    root.append(state.scope);
    state.warning = make("p", "", "badge warning");
    state.warning.id = "code-evaluation-review-warning";
    root.append(state.warning);
    state.warningList = make("ul", null, "muted compact");
    state.warningList.id = "code-evaluation-review-warnings";
    root.append(state.warningList);
    state.refreshButton = button("code-evaluation-review-refresh", "Actualizar claims y planes");
    state.refreshButton.addEventListener("click", () => void refresh(state, true));
    root.append(state.refreshButton);

    const draftPanel = make("section", null, "panel code-evaluation-review-draft");
    draftPanel.append(make("h3", "Borrador explícito de dictámenes"), make("p", "Nada se guarda al cambiar un selector. Los claims omitidos quedan pendientes; los desconocidos cuentan como abstención en la métrica, pero no aparecen como dictamen humano.", "muted compact"));
    const reviewer = field("code-evaluation-review-reviewer-declaration", "Declaración funcional o ficticia del revisor", { maxLength: 80, pattern: "[A-Za-z0-9_-]{1,80}" });
    reviewer.input.dataset.reviewReviewer = "true";
    state.reviewerInput = reviewer.input;
    state.reviewerInput.addEventListener("input", () => syncControls(state));
    draftPanel.append(reviewer.label, make("p", "Ejemplo de formato: QA-FICTICIO. Esta declaración no autentica identidad ni independencia; no incluyas datos personales.", "muted compact"));
    state.draftCount = make("p", "Borradores en memoria: 0.", "compact");
    state.draftCount.id = "code-evaluation-review-draft-count";
    draftPanel.append(state.draftCount);
    state.exportDraftButton = button("code-evaluation-review-draft-export", "Descargar borrador JSON");
    state.exportDraftButton.addEventListener("click", () => exportDraft(state));
    const importFile = field("code-evaluation-review-draft-import", "Reanudar borrador JSON de esta revisión", { type: "file" });
    importFile.input.accept = ".json,application/json";
    state.importDraftInput = importFile.input;
    importFile.input.addEventListener("change", () => void importDraft(state, importFile.input.files?.[0]));
    draftPanel.append(state.exportDraftButton, importFile.label,
      make("p", "El archivo contiene decisiones y claves opacas, no texto de fuentes ni referencia reservada. Se verifica contra el servidor y sólo repone el borrador local; no aprueba resultados.", "muted compact"));
    const queueFilters = make("div", null, "code-evaluation-review-plan-controls");
    const dimensionFilter = select("code-evaluation-review-dimension", "Filtrar por dimensión");
    state.dimensionFilter = dimensionFilter.select;
    dimensionFilter.select.append(option("", "Todas las dimensiones"));
    for (const [key, label] of [["Rule", "Regla"], ["Condition", "Condición"], ["Effect", "Efecto"],
      ["Exception", "Excepción"], ["Scope", "Alcance"], ["Validity", "Validez"], ["Evidence", "Evidencia"]])
      dimensionFilter.select.append(option(key, label));
    const claimStateFilter = select("code-evaluation-review-claim-state", "Estado de la afirmación");
    state.claimStateFilter = claimStateFilter.select;
    claimStateFilter.select.append(option("", "Conocidas y desconocidas"), option("Known", "Conocidas"), option("Unknown", "Desconocidas"));
    const changeFilter = () => {
      if (state.busy) return;
      state.claimOffset = 0;
      // Keep existing drafts and the plan; the filter changes only the read projection.
      void refresh(state, true);
    };
    dimensionFilter.select.addEventListener("change", changeFilter);
    claimStateFilter.select.addEventListener("change", changeFilter);
    queueFilters.append(dimensionFilter.label, claimStateFilter.label);
    state.claimInventory = make("p", "", "muted compact");
    state.claimInventory.id = "code-evaluation-review-inventory";
    draftPanel.append(queueFilters, state.claimInventory);
    state.claimPage = make("p", "", "muted compact");
    state.claimPage.id = "code-evaluation-review-claim-page";
    const claimPageControls = make("div", null, "code-actions");
    state.claimPrev = button("code-evaluation-review-claim-previous", "Claims anteriores");
    state.claimNext = button("code-evaluation-review-claim-next", "Claims siguientes");
    state.claimPrev.addEventListener("click", () => { state.claimOffset = Math.max(0, state.claimOffset - claimTake); void refresh(state, true); });
    state.claimNext.addEventListener("click", () => { state.claimOffset += claimTake; void refresh(state, true); });
    claimPageControls.append(state.claimPrev, state.claimNext);
    state.claimHost = make("div", null, "code-evaluation-review-claims");
    state.claimHost.id = "code-evaluation-review-claims";
    draftPanel.append(state.claimPage, claimPageControls, state.claimHost);
    const prepare = button("code-evaluation-review-prepare", "Preparar dictámenes", true);
    prepare.addEventListener("click", () => void prepareJudgments(state));
    state.prepareButton = prepare;
    draftPanel.append(prepare);
    root.append(draftPanel);

    const plans = make("section", null, "panel code-evaluation-review-plans");
    plans.append(make("h3", "Planes preparados"), make("p", "Selecciona un plan persistido para reabrir sus dictámenes y resultados. Calcular es una acción separada.", "muted compact"));
    const planControls = make("div", null, "code-evaluation-review-plan-controls");
    const planSelect = select("code-evaluation-review-plan-select", "Plan preparado");
    planSelect.select.dataset.reviewPlanSelect = "true";
    state.planSelect = planSelect.select;
    state.planSelect.addEventListener("change", () => { state.selectedPlanId = state.planSelect.value || null; state.resultOffset = 0; state.planDetail = null; state.planHost.replaceChildren(); syncControls(state); });
    state.loadPlanButton = button("code-evaluation-review-plan-load", "Abrir plan seleccionado");
    state.loadPlanButton.addEventListener("click", () => { if (state.selectedPlanId) void loadPlan(state, state.selectedPlanId); });
    planControls.append(planSelect.label, state.loadPlanButton);
    state.planPage = make("p", "", "muted compact");
    state.planPage.id = "code-evaluation-review-plan-page";
    const planPageControls = make("div", null, "code-actions");
    state.planPrev = button("code-evaluation-review-plan-previous", "Planes anteriores");
    state.planNext = button("code-evaluation-review-plan-next", "Planes siguientes");
    state.planPrev.addEventListener("click", () => { state.planOffset = Math.max(0, state.planOffset - planTake); void refresh(state, true); });
    state.planNext.addEventListener("click", () => { state.planOffset += planTake; void refresh(state, true); });
    planPageControls.append(state.planPrev, state.planNext);
    state.planHost = make("div", null, "code-evaluation-review-plan-detail");
    state.planHost.id = "code-evaluation-review-plan-detail";
    plans.append(planControls, state.planPage, planPageControls, state.planHost);
    state.resultPage = make("p", "", "muted compact");
    state.resultPage.id = "code-evaluation-review-result-page";
    const resultPageControls = make("div", null, "code-actions");
    state.resultPrev = button("code-evaluation-review-result-previous", "Resultados anteriores");
    state.resultNext = button("code-evaluation-review-result-next", "Resultados siguientes");
    state.resultPrev.addEventListener("click", () => { state.resultOffset = Math.max(0, state.resultOffset - 10); void loadPlan(state, state.selectedPlanId); });
    state.resultNext.addEventListener("click", () => { state.resultOffset += 10; void loadPlan(state, state.selectedPlanId); });
    resultPageControls.append(state.resultPrev, state.resultNext);
    plans.append(state.resultPage, resultPageControls);
    const calculation = make("section", null, "code-evaluation-review-calculate");
    calculation.append(make("h4", "Calcular medición del plan seleccionado"), make("p", "El cálculo es determinista local y no ejecuta modelo. Presupuesto explícito dentro de los límites del servicio.", "muted compact"));
    const maxClaims = field("code-evaluation-review-budget-claims", "Máximo de claims", { type: "number", min: 1, max: 20000, step: 1 });
    maxClaims.input.value = "20000";
    state.maxClaims = maxClaims.input;
    const maxJudgments = field("code-evaluation-review-budget-judgments", "Máximo de dictámenes", { type: "number", min: 1, max: 40000, step: 1 });
    maxJudgments.input.value = "40000";
    state.maxJudgments = maxJudgments.input;
    state.runButton = button("code-evaluation-review-run", "Calcular medición", true);
    state.runButton.addEventListener("click", () => void runPlan(state));
    calculation.append(maxClaims.label, maxJudgments.label, state.runButton);
    plans.append(calculation);
    root.append(plans);
    return root;
  }

  function clear() {
    generation++;
    if (!active) return;
    active.controller.abort();
    abortCitationRequests(active);
    active.readController?.abort();
    active.writeController?.abort();
    active.context.signal?.removeEventListener("abort", active.parentAbort);
    active.host.replaceChildren();
    active.host.hidden = true;
    active = null;
  }

  function render(host, context) {
    clear();
    if (!host || !context || !context.source || !context.snapshotId || !context.profileId
      || !context.protocolId || !context.runId || !/^[0-9a-f]{64}$/.test(context.outputSha256 || "")
      || !Number.isSafeInteger(context.generation) || context.generation < 1
      || !Number.isSafeInteger(context.configuration) || context.configuration < 1 || !context.basePath
      || context.runOutcome !== "Frozen") return null;
    const ownGeneration = generation;
    const controller = new AbortController();
    const state = {
      host, context, controller, busy: false, uncertain: false, data: null, planDetail: null,
      lastReceipt: null, selectedPlanId: null, claimOffset: 0, planOffset: 0, resultOffset: 0,
      drafts: new Map(), claimCache: new Map(), draftControls: [], citationRequests: new Map()
    };
    state.ownGeneration = ownGeneration;
    active = state;
    const abortParent = () => controller.abort();
    state.parentAbort = abortParent;
    context.signal?.addEventListener("abort", abortParent, { once: true });
    state.root = draw(state);
    host.hidden = false;
    host.replaceChildren(state.root);
    void refresh(state);
    return state.root;
  }

  window.codeEvaluationReview = Object.freeze({ render, clear });
})();

