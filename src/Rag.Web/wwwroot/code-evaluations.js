"use strict";

(() => {
  const dimensionKinds = ["Rule", "Condition", "Effect", "Exception", "Scope", "Validity", "Evidence"];
  const visibilityValues = ["SyntheticDevelopment", "CustodianDeclaredHidden"];
  let generation = 0;
  let active = null;

  function make(tag, text, className) {
    const value = document.createElement(tag);
    if (text !== undefined && text !== null) value.textContent = String(text);
    if (className) value.className = className;
    return value;
  }

  function safeId(value) {
    return typeof value === "string" && /^[0-9a-f]{64}$/.test(value);
  }

  function display(value, nullText = "null (sin valor registrado)") {
    return value === null || value === undefined ? nullText : String(value);
  }

  function asIntegerOrNull(input, label, minimum, maximum) {
    const value = input.value.trim();
    if (!value) return null;
    if (!/^(0|[1-9]\d*)$/.test(value)) throw new Error(label + ": usa un entero no negativo o deja el campo vacío para declarar null.");
    const parsed = Number(value);
    if (!Number.isSafeInteger(parsed) || parsed < minimum || parsed > maximum)
      throw new Error(label + ": valor fuera del límite permitido.");
    return parsed;
  }

  function asDecimalOrNull(input, label) {
    const value = input.value.trim();
    if (!value) return null;
    if (!/^(?:0(?:\.\d+)?|1(?:\.0+)?|\.\d+)$/.test(value)) throw new Error(label + ": usa un valor entre 0 y 1, o deja el campo vacío para declarar null.");
    const parsed = Number(value);
    if (!Number.isFinite(parsed) || parsed < 0 || parsed > 1) throw new Error(label + ": valor fuera del intervalo 0–1.");
    return parsed;
  }

  function createButton(id, label, className = "secondary") {
    const button = make("button", label, className);
    button.type = "button";
    button.id = id;
    return button;
  }

  function createField(id, labelText, type = "text", options = {}) {
    const label = make("label", labelText);
    const input = document.createElement("input");
    input.id = id;
    input.type = type;
    if (options.required) input.required = true;
    if (options.maxLength) input.maxLength = options.maxLength;
    if (options.min !== undefined) input.min = String(options.min);
    if (options.max !== undefined) input.max = String(options.max);
    if (options.step !== undefined) input.step = String(options.step);
    if (options.pattern) input.pattern = options.pattern;
    label.append(input);
    return { label, input };
  }

  function createSelect(id, labelText, options) {
    const label = make("label", labelText);
    const select = document.createElement("select");
    select.id = id;
    for (const item of options) {
      const option = document.createElement("option");
      option.value = item.value;
      option.textContent = item.label;
      select.append(option);
    }
    label.append(select);
    return { label, select };
  }

  function table(headers, rows, ariaLabel) {
    const region = make("div", null, "scroll-table");
    region.tabIndex = 0;
    region.setAttribute("role", "region");
    region.setAttribute("aria-label", ariaLabel || headers.join(", "));
    const tableElement = document.createElement("table");
    const head = document.createElement("thead");
    const header = document.createElement("tr");
    for (const name of headers) {
      const cell = document.createElement("th");
      cell.scope = "col";
      cell.textContent = name;
      header.append(cell);
    }
    head.append(header);
    const body = document.createElement("tbody");
    for (const row of rows) {
      const tr = document.createElement("tr");
      for (const item of row) {
        const cell = document.createElement("td");
        cell.textContent = display(item);
        tr.append(cell);
      }
      body.append(tr);
    }
    tableElement.append(head, body);
    region.append(tableElement);
    return region;
  }

  function requestError(response, body) {
    const code = typeof body?.error === "string" ? body.error : "";
    const message = typeof body?.message === "string" ? body.message : "";
    if (/retroactive|retrospective|already.?prepared|already.?generated/i.test(code + " " + message))
      return "El preregistro no está disponible retrospectivamente para esta revisión. No se cambiará a otra revisión para eludir ese bloqueo.";
    return message || code || ("La operación respondió HTTP " + response.status + ".");
  }

  function evaluationEndpoint(context) {
    return context.basePath + "/revisions/" + encodeURIComponent(context.snapshotId) + "/evaluations";
  }

  async function readJson(url, signal) {
    const response = await fetch(url, { method: "GET", headers: { Accept: "application/json" }, signal });
    let body = null;
    try { body = await response.json(); } catch { /* a fixed error below is safer than exposing raw response */ }
    if (!response.ok) throw new Error(requestError(response, body));
    return body;
  }

  async function postJson(url, value, signal) {
    let response;
    try {
      response = await fetch(url, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify(value),
        signal
      });
    } catch (error) {
      if (signal.aborted) throw error;
      const uncertain = new Error("La solicitud no confirmó la respuesta.");
      uncertain.requestOutcomeUncertain = true;
      throw uncertain;
    }
    let body = null;
    try { body = await response.json(); } catch { /* handled as an HTTP error below */ }
    if (!response.ok) {
      const error = new Error(requestError(response, body));
      if (response.status >= 500) error.requestOutcomeUncertain = true;
      throw error;
    }
    if (!body || typeof body !== "object") {
      const uncertain = new Error("El servidor aceptó la solicitud pero no devolvió un recibo verificable.");
      uncertain.requestOutcomeUncertain = true;
      throw uncertain;
    }
    return body;
  }

  function responseIsCurrent(current, ownGeneration) {
    return active === current && ownGeneration === generation && !current.controller.signal.aborted
      && !current.context.signal?.aborted;
  }

  function setStatus(current, message, isError = false) {
    if (!current.status) return;
    current.status.textContent = message || "";
    current.status.className = isError ? "badge warning" : "muted compact";
  }

  function setBusy(current, busy) {
    current.busy = busy;
    for (const button of current.root.querySelectorAll("button[data-eval-write]")) {
      button.disabled = busy || current.uncertain || !current.catalog?.current;
    }
    if (current.registerForm) {
      const canRegister = current.catalog?.canRegister === true && current.catalog?.readOnly !== true
        && current.catalog?.current === true;
      current.registerForm.querySelectorAll("input,select,button").forEach(control => {
        control.disabled = control.dataset.fixedDisabled === "true" || busy || current.uncertain || !canRegister;
      });
    }
    if (current.refreshButton) current.refreshButton.disabled = busy;
    if (!busy) renderActions(current);
  }

  function urlWithParams(base, values) {
    const query = new URLSearchParams();
    for (const [key, value] of Object.entries(values)) if (value !== undefined && value !== null) query.set(key, String(value));
    return base + (query.size ? "?" + query : "");
  }

  function setSelectItems(select, items, placeholder, valueOf, labelOf, pinnedValue = null, pinnedLabel = null) {
    const prior = select.value;
    select.replaceChildren();
    const blank = document.createElement("option");
    blank.value = "";
    blank.textContent = placeholder;
    select.append(blank);
    for (const item of items) {
      const option = document.createElement("option");
      option.value = String(valueOf(item));
      option.textContent = String(labelOf(item));
      select.append(option);
    }
    if (pinnedValue && !items.some(item => String(valueOf(item)) === pinnedValue)) {
      const option = document.createElement("option");
      option.value = pinnedValue;
      option.textContent = pinnedLabel || ("Selección explícita fuera de esta página · " + pinnedValue);
      select.append(option);
    }
    if ([...select.options].some(option => option.value === prior)) select.value = prior;
  }

  function renderCatalog(current) {
    const catalog = current.catalog;
    const protocols = Array.isArray(catalog?.protocols?.items) ? catalog.protocols.items : [];
    const packages = Array.isArray(catalog?.packages?.items) ? catalog.packages.items : [];
    setSelectItems(current.protocolSelect, protocols, "Selecciona un protocolo registrado", item => item.protocolId,
      item => `${item.protocolId} · registrado en revisión ${display(item.registeredRevision)}`,
      current.selectedProtocolId);
    setSelectItems(current.packageSelect, packages, "Selecciona un paquete elegible", item => item.packageId,
      item => `${item.packageId} · ${item.candidateCount ?? "?"} candidatos · ${item.unknownCount ?? "?"} desconocidos`,
      current.selectedPackageId);
    const canRegister = catalog?.canRegister === true && catalog?.readOnly !== true && catalog?.current === true;
    current.registerButton.disabled = current.busy || current.uncertain || !canRegister;
    current.registerForm.querySelectorAll("input,select,button").forEach(control => {
      if (control.id !== "code-evaluations-refresh")
        control.disabled = control.dataset.fixedDisabled === "true" || current.busy || current.uncertain || !canRegister;
    });
    current.warning.textContent = canRegister
      ? "Registra la referencia y los criterios antes de preparar propuestas. El preregistro no importa el contenido de referencia ni valida custodia o independencia."
      : "El catálogo no habilita el preregistro para esta revisión. Si ya se prepararon o generaron propuestas, el registro retrospectivo se rechaza; no se cambiará de revisión para eludirlo. "
        + (catalog?.blockReason ? "Motivo: " + catalog.blockReason : "La vigencia o capacidad de escritura no está confirmada.");
    current.warning.className = canRegister ? "muted compact" : "badge warning";
    current.currentSummary.textContent = `Método: ${display(catalog?.methodology)} · snapshot ${display(catalog?.snapshotId)} · perfil ${display(catalog?.profileId)} · generación ${display(catalog?.generation)} · ${catalog?.current === true ? "actual" : "vigencia no confirmada"} · análisis ${catalog?.analysisCurrent === true ? "actual" : catalog?.analysisCurrent === false ? "obsoleto" : "no confirmado"}${catalog?.readOnly === true ? " · solo lectura" : ""}.`;
    current.protocolPageStatus.textContent = `Protocolos: ${catalog?.protocols?.total ?? "desconocido"} total; offset ${catalog?.protocols?.offset ?? current.protocolOffset}; ${catalog?.protocols?.partial === true ? "hay más páginas" : "última página"}. Paquetes: ${catalog?.packages?.total ?? "desconocido"} elegibles; offset ${catalog?.packages?.offset ?? current.packageOffset}; ${catalog?.packages?.partial === true ? "hay más páginas" : "última página"}.`;
    const protocolPageSize = Number.isSafeInteger(catalog?.protocols?.pageSize) && catalog.protocols.pageSize > 0 ? catalog.protocols.pageSize : 20;
    const packagePageSize = Number.isSafeInteger(catalog?.packages?.pageSize) && catalog.packages.pageSize > 0 ? catalog.packages.pageSize : 20;
    current.protocolPrev.disabled = current.busy || (current.protocolOffset <= 0 && current.packageOffset <= 0);
    current.protocolNext.disabled = current.busy
      || !(current.protocolOffset + protocolPageSize < (catalog?.protocols?.total ?? 0)
        || current.packageOffset + packagePageSize < (catalog?.packages?.total ?? 0));
    current.catalogWarnings.replaceChildren();
    for (const warning of Array.isArray(catalog?.warnings) ? catalog.warnings : []) {
      const item = make("li", typeof warning === "string" ? warning : JSON.stringify(warning));
      current.catalogWarnings.append(item);
    }
    if (catalog?.historyScope === "LatestActivationOnly")
      current.catalogWarnings.append(make("li", "El historial consultable se limita a la activación más reciente de esta fuente; no representa todas las revisiones anteriores."));
    if (current.selectedProtocolId)
      current.protocolSelect.value = current.selectedProtocolId;
    if (current.selectedPackageId)
      current.packageSelect.value = current.selectedPackageId;
    renderActions(current);
  }

  function renderActions(current) {
    const protocolId = current.protocolSelect.value;
    const variantKey = current.variantSelect.value;
    const packageId = current.packageSelect.value;
    const detailCurrent = current.detail?.current === true && current.detail?.analysisCurrent === true
      && current.detail?.protocol?.id === protocolId
      && current.detail?.protocol?.snapshotId === current.context.snapshotId
      && current.detail?.protocol?.generation === current.context.generation;
    const variantKnown = Array.isArray(current.detail?.variants?.items)
      && current.detail.variants.items.some(variant => variant.variantKey === variantKey);
    const writable = current.catalog?.current === true && current.catalog?.readOnly !== true
      && !current.busy && !current.uncertain;
    current.freezeButton.disabled = !writable || !detailCurrent || !variantKnown || !packageId;
    current.outcomeButton.disabled = !writable || !detailCurrent || !variantKnown
      || !current.outcomeSelect.value || !current.reasonInput.value.trim();
  }

  function renderProtocolDetails(current) {
    current.resultsHost.replaceChildren();
    const detail = current.detail;
    if (!detail || !detail.protocol) return;
    const protocol = detail.protocol;
    const head = make("section", null, "panel code-evaluations-detail");
    head.append(make("h3", "Protocolo registrado"),
      make("p", `ID ${display(protocol.id)} · snapshot ${display(protocol.snapshotId)} · perfil ${display(protocol.profileId)} · generación ${display(protocol.generation)}.`, "compact"),
      make("p", `Registro en revisión ${display(protocol.registeredRevision)} · creado ${display(protocol.createdUtc)} · SHA de entrada ${display(protocol.inputSha256)}.`, "compact"),
      make("p", `Clave de muestra: ${display(protocol.spec?.sampleKey)} · SHA de referencia: ${display(protocol.spec?.referenceSha256)} · método: ${display(protocol.spec?.matchingVersion)}.`, "compact"),
      make("p", `Declaración de visibilidad: ${display(protocol.spec?.visibilityDeclaration)}. Es una declaración; el sistema no acredita custodia ni independencia.`, "muted compact"));
    const dimensions = Array.isArray(protocol.spec?.dimensions) ? protocol.spec.dimensions : [];
    head.append(make("h4", "Siete dimensiones y criterios registrados"), table(
      ["Dimensión", "Referencias", "Precisión mínima", "Recall mínimo", "Mínimo adjudicado"],
      dimensions.map(item => [item.kind, item.referenceCount, item.minimumPrecision, item.minimumRecall, item.minimumAdjudicated]),
      "Dimensiones del protocolo"));
    const variantPage = detail.variants ?? {};
    const variants = Array.isArray(variantPage.items) ? variantPage.items : [];
    setSelectItems(current.variantSelect, variants, "Selecciona una variante", item => item.variantKey,
      item => `${item.variantKey} · ${item.run?.outcome ?? "sin salida registrada"}`);
    if (current.selectedVariantKey && variants.some(item => item.variantKey === current.selectedVariantKey))
      current.variantSelect.value = current.selectedVariantKey;
    else {
      current.selectedVariantKey = null;
      current.variantSelect.value = "";
    }
    const variantRows = variants.map(item => [item.variantKey, item.outcome, item.current ? "Actual" : "histórica o no vigente",
      item.run?.id, item.run?.packageId, item.run?.outputSha256, item.run?.reasonCode]);
    head.append(make("h4", "Salidas registradas por variante"), table(
      ["Variante", "Estado", "Vigencia", "Run", "Paquete", "SHA de salida", "Motivo"], variantRows,
      "Salidas por variante"));
    const referencesPage = detail.references ?? {};
    const references = Array.isArray(referencesPage.items) ? referencesPage.items : [];
    head.append(make("p", `Variantes: ${variants.length} de ${variantPage.total ?? "desconocido"} · offset ${variantPage.offset ?? current.variantOffset}. Referencias: ${references.length} de ${referencesPage.total ?? "desconocido"} · offset ${referencesPage.offset ?? current.referenceOffset}.`, "muted compact"));
    if (references.length) {
      head.append(make("h4", "Referencias registradas · solo metadatos"), table(
        ["ID", "Versión", "Revisión", "SHA de entrada", "SHA de referencia", "Declaración", "Motivo", "Dimensiones"],
        references.map(item => [item.id, item.version, item.registeredRevision, item.inputSha256, item.referenceSha256,
          item.reviewerDeclaration, item.reasonCode, Array.isArray(item.dimensions) ? item.dimensions.length : null]),
        "Metadatos de referencia"));
    }
    if (detail.scopeStatement) head.append(make("p", detail.scopeStatement, "muted compact"));
    current.resultsHost.append(head);
    renderMeasurementComparison(current, variants);
    current.reviewOpenIndex = 0;
    for (const variant of variants) renderVariantResults(current, variant, current.reviewOpenIndex++);
    current.variantPrev.disabled = current.busy || current.variantOffset <= 0;
    current.variantNext.disabled = current.busy || variantPage.partial !== true;
    current.resultPrev.disabled = current.busy || current.resultOffset <= 0;
    current.referenceResultPrev.disabled = current.busy || current.referenceResultOffset <= 0;
    current.referencePrev.disabled = current.busy || current.referenceOffset <= 0;
    current.resultNext.disabled = current.busy || !variants.some(variant => variant.results?.partial === true);
    current.referenceResultNext.disabled = current.busy || !variants.some(variant => variant.referenceResults?.partial === true);
    current.referenceNext.disabled = current.busy || referencesPage.partial !== true;
    renderActions(current);
  }

  function renderVariantResults(current, variant, variantIndex = 0) {
    const card = make("section", null, "panel code-evaluations-results-card");
    card.append(make("h4", `Resultados de ${variant.variantKey}`));
    const results = Array.isArray(variant.results?.items) ? variant.results.items : [];
    if (!results.length) card.append(make("p", "No hay mediciones de esta variante en esta página.", "muted compact"));
    for (const view of results) {
      const result = view?.result;
      const measurement = result?.measurement;
      card.append(make("p", `Medición ${display(result?.id)} · ${view?.current === true ? "actual" : view?.current === false ? "histórica/no vigente" : "vigencia desconocida"} · ${display(result?.createdUtc)}.`, "compact"));
      if (!measurement) {
        card.append(make("p", "La medición no está disponible en este registro.", "muted compact"));
        continue;
      }
      card.append(make("p", `Completa: ${measurement.complete === true ? "sí" : measurement.complete === false ? "no" : "no informado"} · afirmaciones pendientes: ${display(measurement.pendingClaims)} · decisión técnica: ${display(measurement.decision)}.`, "muted compact"));
      const metricRows = (Array.isArray(measurement.metrics) ? measurement.metrics : []).map(metric => [
        metric.dimension, metric.claims, metric.unknown, metric.pending, metric.correctSupported, metric.incorrect,
        metric.insufficientEvidence, metric.notAdjudicable, metric.duplicates, metric.unmatchedCorrect, metric.unmatchedReference,
        fraction(metric.precision), fraction(metric.recall), metric.criterionState
      ]);
      card.append(table(["Dimensión", "Afirmaciones", "Desconocidas", "Pendientes", "Correctas con soporte", "Incorrectas",
        "Evidencia insuficiente", "No adjudicables", "Duplicados", "Correctas sin emparejar", "Referencias sin emparejar",
        "Precisión (n/d; valor)", "Recall (n/d; valor)", "Criterio"], metricRows, "Métricas por dimensión"));
      const limits = Array.isArray(measurement.limits) ? measurement.limits : [];
      if (limits.length) card.append(make("p", "Límites declarados: " + limits.join(", ") + ".", "muted compact"));
    }
    const referenceResults = Array.isArray(variant.referenceResults?.items) ? variant.referenceResults.items : [];
    if (referenceResults.length) {
      card.append(make("h5", "Comparaciones de referencia ya registradas"), table(
        ["Resultado", "Vigencia", "Referencia", "SHA original", "SHA ajustada", "Decisión", "Límites"],
        referenceResults.map(view => {
          const measurement = view?.result?.measurement;
          return [view?.result?.id, view?.current === true ? "Actual" : view?.current === false ? "Histórico/no vigente" : "No confirmada",
            measurement?.referenceId, measurement?.originalReferenceSha256, measurement?.adjustedReferenceSha256,
            measurement?.decision, Array.isArray(measurement?.limits) ? measurement.limits.join(", ") : null];
        }), "Comparaciones de referencia"));
      for (const view of referenceResults) {
        const measurement = view?.result?.measurement;
        if (!measurement) continue;
        for (const [label, source] of [["Original", measurement.original], ["Ajustada", measurement.adjusted]]) {
          if (!source) continue;
          const rows = (Array.isArray(source.metrics) ? source.metrics : []).map(metric => [metric.dimension,
            metric.claims, metric.unknown, metric.pending, metric.correctSupported, metric.incorrect,
            metric.insufficientEvidence, metric.notAdjudicable, metric.unmatchedReference,
            fraction(metric.precision), fraction(metric.recall), metric.criterionState]);
          card.append(make("h5", `${label} · ${view.result.id}`), table(
            ["Dimensión", "Afirmaciones", "Desconocidas", "Pendientes", "Correctas con soporte", "Incorrectas",
              "Evidencia insuficiente", "No adjudicables", "Referencias sin emparejar", "Precisión (n/d; valor)", "Recall (n/d; valor)", "Criterio"],
            rows, `${label} de referencia por dimensión`));
          if (Array.isArray(source.limits) && source.limits.length)
            card.append(make("p", `${label} · límites: ${source.limits.join(", ")}.`, "muted compact"));
        }
      }
    }
    if (variant.run?.outcome === "Frozen" && typeof variant.run.id === "string"
      && /^[0-9a-f]{64}$/.test(variant.run.outputSha256 || "") && current.detail?.protocol?.id === current.selectedProtocolId) {
      const openReview = make("button", "Abrir dictámenes de esta salida congelada", "secondary");
      openReview.type = "button";
      openReview.id = `code-evaluation-review-open-${variantIndex + 1}`;
      openReview.dataset.evaluationReviewOpen = "true";
      openReview.addEventListener("click", () => enterEvaluationReview(current, variant));
      card.append(openReview);
    }
    current.resultsHost.append(card);
  }

  function measuredRatio(value) {
    if (!value || !Number.isSafeInteger(value.numerator) || value.numerator < 0
      || !Number.isSafeInteger(value.denominator) || value.denominator <= 0
      || value.numerator > value.denominator || typeof value.value !== "number" || !Number.isFinite(value.value)
      || Math.abs(value.numerator / value.denominator - value.value) > 0.000001) return null;
    return value.numerator / value.denominator;
  }

  function renderMeasurementComparison(current, variants) {
    const detail = current.detail;
    const choices = [];
    for (const variant of variants) {
      if (variant.run?.outcome !== "Frozen") continue;
      for (const view of variant.results?.items || []) {
        if (view?.result?.measurement && typeof view.result.id === "string" && view.result.runId === variant.run.id)
          choices.push({ variant, view, result: view.result });
      }
    }
    const panel = make("section", null, "panel code-evaluations-comparison");
    panel.id = "code-evaluations-comparison";
    panel.append(make("h3", "Comparar dos mediciones registradas"),
      make("p", "Selecciona A y B explícitamente. Sólo se ofrecen resultados vinculados a salidas congeladas de la página cargada; no se elige el mejor intento. Cambiar página o actualizar elimina la selección para evitar mezclar cortes.", "muted compact"));
    const options = [{ value: "", label: "Selecciona una medición" }, ...choices.map((entry, index) => ({ value: String(index),
      label: `${entry.variant.variantKey} · ${entry.result.id} · ${entry.view.current === true ? "actual" : "histórica/no confirmada"}` }))];
    const a = createSelect("code-evaluations-compare-a", "Medición A", options);
    const b = createSelect("code-evaluations-compare-b", "Medición B", options);
    const host = make("div"); host.id = "code-evaluations-compare-matrix";
    host.setAttribute("aria-live", "polite");
    panel.append(a.label, b.label, host);
    if (choices.length < 2) host.append(make("p", "Esta página no contiene dos mediciones comparables. Usa las páginas de variantes/resultados para consultar otras; no se generan salidas ni métricas.", "muted compact"));
    const render = () => {
      if (current.detail !== detail || !responseIsCurrent(current, current.ownGeneration)) return;
      host.replaceChildren();
      const left = a.select.value === "" ? null : choices[Number(a.select.value)];
      const right = b.select.value === "" ? null : choices[Number(b.select.value)];
      if (!left || !right) { host.append(make("p", "Selecciona ambas mediciones.", "muted compact")); return; }
      if (left.result.id === right.result.id) { host.append(make("p", "Selecciona dos mediciones distintas; no se compara un resultado consigo mismo.", "badge warning")); return; }
      const complete = entry => entry.result.measurement.complete === true && entry.result.measurement.pendingClaims === 0
        && entry.variant.current === true && entry.view.current === true;
      const comparable = detail.current === true && detail.analysisCurrent === true && complete(left) && complete(right)
        && typeof left.result.version === "string" && left.result.version === right.result.version
        && left.result.version === detail.protocol.spec?.matchingVersion;
      host.append(make("p", `Protocolo ${detail.protocol.id} · referencia ${display(detail.protocol.spec?.referenceSha256)} · método ${display(detail.protocol.spec?.matchingVersion)}.`, "compact"));
      for (const [name, entry] of [["A", left], ["B", right]]) {
        host.append(make("p", `${name}: ${entry.variant.variantKey} · resultado ${entry.result.id} · run ${entry.variant.run.id} · paquete ${display(entry.variant.run.packageId)} · SHA ${display(entry.variant.run.outputSha256)} · pendientes ${display(entry.result.measurement.pendingClaims)}.`, "compact"));
        if (entry.result.measurement.limits?.length)
          host.append(make("p", `${name} límites: ${entry.result.measurement.limits.join(", ")}.`, "badge warning"));
      }
      host.append(make("p", comparable
        ? "Diferencias B − A en puntos porcentuales; los denominadores se muestran por separado. No son una prueba de significación, superioridad causal ni aceptación de F2."
        : "Comparación descriptiva: hay datos parciales, pendientes, históricos o versiones no compatibles. No se calculan diferencias ni se declara un ganador.", "badge warning"));
      const rows = dimensionKinds.map(kind => {
        const get = entry => {
          const matches = (entry.result.measurement.metrics || []).filter(metric => metric.dimension === kind);
          return matches.length === 1 ? matches[0] : null;
        };
        const lm = get(left), rm = get(right);
        const delta = field => {
          const lv = measuredRatio(lm?.[field]), rv = measuredRatio(rm?.[field]);
          if (!comparable || !lm || !rm || lm.pending !== 0 || rm.pending !== 0 || lv === null || rv === null)
            return "No calculable";
          const value = 100 * (rv - lv);
          return `${value > 0 ? "+" : ""}${value.toFixed(2)} pp`;
        };
        const counts = metric => metric ? `${display(metric.claims)} / ${display(metric.unknown)} / ${display(metric.pending)}` : "Sin dimensión";
        return [kind, counts(lm), counts(rm), fraction(lm?.precision), fraction(rm?.precision), delta("precision"),
          fraction(lm?.recall), fraction(rm?.recall), delta("recall"), lm?.criterionState, rm?.criterionState];
      });
      host.append(table(["Dimensión", "A claims/desconocidas/pendientes", "B claims/desconocidas/pendientes",
        "A precisión", "B precisión", "Diferencia precisión", "A recall", "B recall", "Diferencia recall", "Criterio A", "Criterio B"], rows,
        "Comparación técnica por dimensión de A y B"));
    };
    a.select.addEventListener("change", render); b.select.addEventListener("change", render);
    current.resultsHost.append(panel);
  }

  function enterEvaluationReview(current, variant) {
    const run = variant?.run;
    const protocol = current.detail?.protocol;
    if (!run || run.outcome !== "Frozen" || !/^[0-9a-f]{64}$/.test(run.outputSha256 || "")
      || !protocol || protocol.id !== current.selectedProtocolId || !current.reviewHost
      || !window.codeEvaluationReview) {
      setStatus(current, "No hay una salida Frozen identificable para abrir; no se sustituirá por otra.", true);
      return;
    }
    for (const child of current.root.children) {
      if (child !== current.reviewHost) child.hidden = true;
    }
    current.reviewHost.hidden = false;
    const rendered = window.codeEvaluationReview.render(current.reviewHost, {
      basePath: current.context.basePath,
      source: current.context.source,
      snapshotId: current.context.snapshotId,
      profileId: current.context.profileId,
      generation: current.context.generation,
      configuration: current.context.configuration,
      protocolId: protocol.id,
      runId: run.id,
      outputSha256: run.outputSha256,
      runOutcome: run.outcome,
      historical: current.context.historical === true,
      signal: current.context.signal,
      onBack: () => leaveEvaluationReview(current)
    });
    if (!rendered) {
      for (const child of current.root.children) child.hidden = child === current.reviewHost;
      setStatus(current, "No se pudo verificar protocolo, salida congelada y contexto para abrir dictámenes.", true);
    }
  }

  function leaveEvaluationReview(current) {
    window.codeEvaluationReview?.clear();
    current.reviewHost.replaceChildren();
    current.reviewHost.hidden = true;
    for (const child of current.root.children) {
      if (child !== current.reviewHost) child.hidden = false;
    }
    void (async () => {
      const refreshed = await refreshCatalog(current, true);
      if (refreshed && current.selectedProtocolId)
        await loadProtocolDetails(current, current.selectedProtocolId);
    })();
  }

  function fraction(value) {
    if (!value) return "null (fracción no registrada)";
    return `${display(value.numerator)}/${display(value.denominator)}; valor ${display(value.value)}`;
  }

  function addVariantRow(current, initial = false) {
    const index = current.variantRows.children.length + 1;
    const row = make("fieldset", null, "code-evaluations-variant-row");
    row.dataset.variantRow = String(index);
    const legend = make("legend", "Variante " + index);
    const fields = make("div", null, "code-evaluations-fields");
    const key = createField(`code-evaluations-variant-${index}-key`, "Clave de variante", "text", { required: true, maxLength: 80 });
    const system = createField(`code-evaluations-variant-${index}-system-version`, "Versión del sistema declarada", "text", { required: true, maxLength: 120 });
    const instructions = createField(`code-evaluations-variant-${index}-instructions-sha256`, "SHA-256 de instrucciones", "text", { required: true, maxLength: 64, pattern: "[0-9a-f]{64}" });
    const model = createField(`code-evaluations-variant-${index}-model-version`, "Versión de modelo declarada (opcional)", "text", { maxLength: 120 });
    fields.append(key.label, system.label, instructions.label, model.label);
    row.append(legend, fields);
    if (!initial || index > 1) {
      const remove = createButton(`code-evaluations-variant-${index}-remove`, "Quitar variante");
      remove.addEventListener("click", () => { row.remove(); renumberVariantRows(current); });
      row.append(remove);
    }
    current.variantRows.append(row);
  }

  function renumberVariantRows(current) {
    for (const [index, row] of [...current.variantRows.children].entries()) {
      row.dataset.variantRow = String(index + 1);
      row.querySelector("legend").textContent = "Variante " + (index + 1);
      const controls = row.querySelectorAll("input");
      const suffixes = ["key", "system-version", "instructions-sha256", "model-version"];
      controls.forEach((control, position) => { control.id = `code-evaluations-variant-${index + 1}-${suffixes[position]}`; });
      const labels = row.querySelectorAll("label");
      labels.forEach((label, position) => { label.htmlFor = controls[position].id; });
      const remove = row.querySelector("button");
      if (remove) remove.id = `code-evaluations-variant-${index + 1}-remove`;
    }
  }

  function buildProtocolSpec(current) {
    const sampleKey = current.sampleKey.value.trim();
    const referenceSha256 = current.referenceSha.value.trim();
    const matchingVersion = "hypothesis-evaluation/1";
    const visibilityDeclaration = current.visibility.value;
    if (!sampleKey) throw new Error("Indica la clave opaca de muestra comprometida.");
    if (!/^[0-9a-f]{64}$/.test(referenceSha256)) throw new Error("La huella de referencia debe ser SHA-256 hexadecimal minúscula de 64 caracteres.");
    if (!visibilityValues.includes(visibilityDeclaration)) throw new Error("Selecciona una declaración de visibilidad explícita.");
    const dimensions = dimensionKinds.map(kind => {
      const refCount = current.root.querySelector(`#code-evaluations-dimension-${kind}-reference-count`);
      const precision = current.root.querySelector(`#code-evaluations-dimension-${kind}-precision`);
      const recall = current.root.querySelector(`#code-evaluations-dimension-${kind}-recall`);
      const adjudicated = current.root.querySelector(`#code-evaluations-dimension-${kind}-adjudicated`);
      return {
        kind,
        referenceCount: asIntegerOrNull(refCount, kind + " · referencias", 0, 100000),
        minimumPrecision: asDecimalOrNull(precision, kind + " · precisión mínima"),
        minimumRecall: asDecimalOrNull(recall, kind + " · recall mínimo"),
        minimumAdjudicated: asIntegerOrNull(adjudicated, kind + " · mínimo adjudicado", 1, 100000)
      };
    });
    const evidence = dimensions.find(item => item.kind === "Evidence");
    if (evidence.referenceCount !== null || evidence.minimumRecall !== null)
      throw new Error("Evidence no admite denominador de referencias ni criterio mínimo de recall; deja esos campos vacíos (null).");
    const variantRows = [...current.variantRows.children];
    if (variantRows.length < 1 || variantRows.length > 32) throw new Error("Declara entre 1 y 32 variantes.");
    const variants = variantRows.map((row, index) => {
      const fields = row.querySelectorAll("input");
      const key = fields[0].value.trim();
      const systemVersion = fields[1].value.trim();
      const instructionsSha256 = fields[2].value.trim();
      const modelVersion = fields[3].value.trim() || null;
      if (!key || !systemVersion || !/^[0-9a-f]{64}$/.test(instructionsSha256))
        throw new Error(`Completa la clave, versión de sistema y SHA-256 de instrucciones de la variante ${index + 1}.`);
      return { key, systemVersion, instructionsSha256, modelVersion };
    });
    if (new Set(variants.map(item => item.key)).size !== variants.length) throw new Error("Las claves de variante deben ser únicas.");
    return { sampleKey, referenceSha256, matchingVersion, visibilityDeclaration, dimensions, variants };
  }

  function protocolForm(current) {
    const form = document.createElement("form");
    form.id = "code-evaluations-protocol-form";
    form.className = "panel code-evaluations-form";
    form.append(make("h3", "Preregistro de referencia"),
      make("p", "El preregistro debe preceder a la preparación o generación de propuestas. Solo se guardan huellas, conteos y declaraciones; no se carga ni muestra contenido reservado.", "muted compact"));
    const fields = make("div", null, "code-evaluations-fields");
    const sample = createField("code-evaluations-sample-key", "Clave opaca de muestra comprometida", "text", { required: true, maxLength: 120 });
    current.sampleKey = sample.input;
    const sha = createField("code-evaluations-reference-sha256", "SHA-256 de la referencia comprometida", "text", { required: true, maxLength: 64, pattern: "[0-9a-f]{64}" });
    current.referenceSha = sha.input;
    const visibility = createSelect("code-evaluations-visibility", "Declaración de visibilidad", [
      { value: "", label: "Selecciona una declaración" },
      { value: visibilityValues[0], label: "Desarrollo sintético declarado" },
      { value: visibilityValues[1], label: "Oculto por custodio declarado" }
    ]);
    current.visibility = visibility.select;
    const method = make("p", "Metodología fija: hypothesis-evaluation/1. No implica aprobación ni independencia.", "muted compact");
    fields.append(sample.label, sha.label, visibility.label, method);
    form.append(fields);
    const dimensionCard = make("section", null, "code-evaluations-dimensions");
    dimensionCard.append(make("h4", "Criterios por dimensión"), make("p", "Los campos vacíos se registran como null; 0 es un valor explícito. No se completan umbrales por defecto.", "muted compact"));
    const rows = dimensionKinds.map(kind => {
      const referenceCount = createField(`code-evaluations-dimension-${kind}-reference-count`, kind + " · referencias", "number", { min: 0, max: 100000, step: 1 });
      const precision = createField(`code-evaluations-dimension-${kind}-precision`, kind + " · precisión mínima", "number", { min: 0, max: 1, step: "any" });
      const recall = createField(`code-evaluations-dimension-${kind}-recall`, kind + " · recall mínimo", "number", { min: 0, max: 1, step: "any" });
      const adjudicated = createField(`code-evaluations-dimension-${kind}-adjudicated`, kind + " · mínimo adjudicado", "number", { min: 1, max: 100000, step: 1 });
      const row = make("div", null, "code-evaluations-dimension-row");
      row.dataset.dimension = kind;
      row.append(make("strong", kind), referenceCount.label, precision.label, recall.label, adjudicated.label);
      if (kind === "Evidence") {
        referenceCount.input.disabled = true;
        referenceCount.input.dataset.fixedDisabled = "true";
        referenceCount.input.value = "";
        referenceCount.label.title = "No aplica para Evidence; se registra como null.";
        recall.input.disabled = true;
        recall.input.dataset.fixedDisabled = "true";
        recall.input.value = "";
        recall.label.title = "No aplica para Evidence; se registra como null.";
      }
      dimensionCard.append(row);
      return row;
    });
    void rows;
    form.append(dimensionCard);
    const variantSection = make("section", null, "code-evaluations-variants");
    variantSection.append(make("h4", "Variantes comprometidas"), make("p", "Cada variante requiere clave, versión de sistema y SHA-256 de instrucciones. Modelo y umbrales permanecen explícitos o null; no se infieren.", "muted compact"));
    current.variantRows = make("div", null, "code-evaluations-variant-list");
    variantSection.append(current.variantRows);
    const add = createButton("code-evaluations-add-variant", "Añadir variante");
    add.addEventListener("click", () => {
      if (current.variantRows.children.length >= 32) return;
      addVariantRow(current);
      refreshWriteGates(current);
    });
    variantSection.append(add);
    form.append(variantSection);
    const actions = make("div", null, "code-actions");
    current.registerButton = make("button", "Registrar preregistro", "primary");
    current.registerButton.id = "code-evaluations-preregister";
    current.registerButton.type = "submit";
    current.registerButton.dataset.evalWrite = "true";
    actions.append(current.registerButton);
    form.append(actions);
    addVariantRow(current, true);
    form.addEventListener("submit", event => {
      event.preventDefault();
      void registerProtocol(current);
    });
    return form;
  }

  function refreshWriteGates(current) {
    renderCatalog(current);
    renderActions(current);
  }

  function buildUi(current, onBack) {
    const root = make("section", null, "panel code-evaluations-panel");
    root.id = "code-evaluations-panel";
    const header = make("header", null, "code-evaluations-header");
    header.append(make("div", null, "code-evaluations-title"));
    header.firstChild.append(make("p", "Código · evaluación técnica", "eyebrow"), make("h2", "Preregistro y comparación F2"));
    const back = make("a", "Volver a exploración", "button secondary");
    back.id = "code-evaluations-back";
    back.href = "#codigo";
    back.addEventListener("click", event => { event.preventDefault(); onBack?.(); });
    header.append(back);
    root.append(header,
      make("p", "Este panel registra referencias antes de propuestas y compara únicamente salidas ya existentes. Las decisiones sobre archivos compartidos son explícitas; no ejecuta modelos ni acepta F2.", "muted compact"));
    current.status = make("p", "Preparando consulta de solo lectura.", "muted compact");
    current.status.id = "code-evaluations-status";
    current.status.setAttribute("role", "status");
    current.status.setAttribute("aria-live", "polite");
    root.append(current.status);
    current.currentSummary = make("p", "", "compact");
    current.currentSummary.id = "code-evaluations-scope";
    root.append(current.currentSummary);
    current.refreshButton = createButton("code-evaluations-refresh", "Actualizar estado");
    current.refreshButton.addEventListener("click", () => void (async () => {
      if (current.busy) return;
      current.detail = null;
      current.resultsHost.replaceChildren();
      const refreshed = await refreshCatalog(current, true);
      if (refreshed && current.selectedProtocolId) await loadProtocolDetails(current, current.selectedProtocolId);
    })());
    root.append(current.refreshButton);

    const registration = make("section", null, "code-evaluations-registration");
    registration.append(make("h3", "Registro previo"));
    current.warning = make("p", "", "badge warning");
    current.warning.id = "code-evaluations-warning";
    registration.append(current.warning);
    current.registerForm = protocolForm(current);
    registration.append(current.registerForm);
    const warnings = make("ul", null, "muted compact");
    warnings.id = "code-evaluations-catalog-warnings";
    current.catalogWarnings = warnings;
    registration.append(warnings);
    root.append(registration);
    const campaignHost = make("div"); campaignHost.id = "code-campaign-registration-host";
    root.append(campaignHost);
    window.codeCampaignRegistration?.render(campaignHost, current.context);
    const sharedHost = make("div"); sharedHost.id = "code-shared-files-host";
    root.append(sharedHost);
    window.codeSharedFileDecisions?.render(sharedHost, current.context);
    const assessmentHost = make("div"); assessmentHost.id = "code-campaign-assessment-host";
    root.append(assessmentHost);
    window.codeCampaignAssessment?.render(assessmentHost, current.context);
    const incidentHost = make("div"); incidentHost.id = "code-campaign-incidents-host";
    root.append(incidentHost);
    window.codeCampaignIncidents?.render(incidentHost, current.context);

    const compare = make("section", null, "code-evaluations-compare");
    compare.append(make("h3", "Variantes y mediciones registradas"));
    const controls = make("div", null, "code-evaluations-fields");
    current.protocolSelect = createSelect("code-evaluations-protocol", "Protocolo (selección explícita)", [{ value: "", label: "Selecciona un protocolo" }]).select;
    current.variantSelect = createSelect("code-evaluations-variant", "Variante (selección explícita)", [{ value: "", label: "Selecciona una variante" }]).select;
    current.packageSelect = createSelect("code-evaluations-package", "Paquete (selección explícita)", [{ value: "", label: "Selecciona un paquete elegible" }]).select;
    controls.append(current.protocolSelect.parentElement, current.variantSelect.parentElement, current.packageSelect.parentElement);
    current.protocolSelect.addEventListener("change", () => {
      current.selectedProtocolId = current.protocolSelect.value || null;
      current.selectedVariantKey = null;
      current.selectedPackageId = null;
      current.variantSelect.value = "";
      current.packageSelect.value = "";
      current.variantOffset = 0;
      current.resultOffset = 0;
      current.referenceResultOffset = 0;
      current.referenceOffset = 0;
      current.detail = null;
      renderActions(current);
      if (current.selectedProtocolId) void loadProtocolDetails(current, current.selectedProtocolId);
      else current.resultsHost.replaceChildren();
    });
    current.variantSelect.addEventListener("change", () => {
      current.selectedVariantKey = current.variantSelect.value || null;
      renderActions(current);
    });
    current.packageSelect.addEventListener("change", () => {
      current.selectedPackageId = current.packageSelect.value || null;
      renderActions(current);
    });
    compare.append(controls);
    current.protocolPageStatus = make("p", "", "muted compact");
    current.protocolPageStatus.id = "code-evaluations-page-status";
    compare.append(current.protocolPageStatus);
    const pageControls = make("div", null, "code-actions");
    current.protocolPrev = createButton("code-evaluations-protocol-previous", "Protocolos anteriores");
    current.protocolNext = createButton("code-evaluations-protocol-next", "Más protocolos y paquetes");
    current.protocolPrev.addEventListener("click", () => {
      current.protocolOffset = Math.max(0, current.protocolOffset - (current.catalog?.protocols?.pageSize || 20));
      current.packageOffset = Math.max(0, current.packageOffset - (current.catalog?.packages?.pageSize || 20));
      void refreshCatalog(current, true);
    });
    current.protocolNext.addEventListener("click", () => {
      current.protocolOffset += current.catalog?.protocols?.pageSize || 20;
      current.packageOffset += current.catalog?.packages?.pageSize || 20;
      void refreshCatalog(current, true);
    });
    pageControls.append(current.protocolPrev, current.protocolNext);
    compare.append(pageControls);
    current.resultsHost = make("div", null, "code-evaluations-results");
    current.resultsHost.id = "code-evaluations-results";
    current.variantOffset = 0;
    current.resultOffset = 0;
    current.referenceResultOffset = 0;
    current.referenceOffset = 0;
    current.pageSizes = { variant: 5, result: 10, referenceResult: 10, reference: 10 };
    const detailPages = make("div", null, "code-actions code-evaluations-pages");
    const addPagePair = (key, label) => {
      const previous = createButton(`code-evaluations-${key}-previous`, `${label}: anteriores`);
      const next = createButton(`code-evaluations-${key}-next`, `${label}: siguientes`);
      current[`${key}Prev`] = previous;
      current[`${key}Next`] = next;
      previous.disabled = true;
      next.disabled = true;
      previous.addEventListener("click", () => {
        current[`${key}Offset`] = Math.max(0, current[`${key}Offset`] - current.pageSizes[key]);
        void loadProtocolDetails(current, current.selectedProtocolId);
      });
      next.addEventListener("click", () => {
        current[`${key}Offset`] += current.pageSizes[key];
        void loadProtocolDetails(current, current.selectedProtocolId);
      });
      detailPages.append(previous, next);
    };
    addPagePair("variant", "Variantes");
    addPagePair("result", "Mediciones");
    addPagePair("referenceResult", "Comparaciones");
    addPagePair("reference", "Referencias");
    compare.append(current.resultsHost, detailPages);

    const actions = make("section", null, "panel code-evaluations-actions");
    actions.append(make("h3", "Registrar una salida existente"),
      make("p", "Elige protocolo, variante y paquete de forma explícita. Congelar no ejecuta la variante ni verifica por sí solo la calidad de la referencia.", "muted compact"));
    current.freezeButton = make("button", "Congelar paquete seleccionado", "primary");
    current.freezeButton.id = "code-evaluations-freeze";
    current.freezeButton.type = "button";
    current.freezeButton.dataset.evalWrite = "true";
    current.freezeButton.addEventListener("click", () => void freezePackage(current));
    actions.append(current.freezeButton);
    const outcomeFields = make("div", null, "code-evaluations-fields");
    current.outcomeSelect = createSelect("code-evaluations-outcome", "Registrar resultado sin paquete", [
      { value: "", label: "Selecciona una opción" },
      { value: "Failed", label: "Falló" }, { value: "Cancelled", label: "Cancelada" }, { value: "NoOutput", label: "Sin salida" }
    ]).select;
    current.reasonInput = createField("code-evaluations-reason-code", "Motivo codificado explícito", "text", { maxLength: 80, required: true }).input;
    outcomeFields.append(current.outcomeSelect.parentElement, current.reasonInput.parentElement);
    current.outcomeSelect.addEventListener("change", () => renderActions(current));
    current.reasonInput.addEventListener("input", () => renderActions(current));
    current.outcomeButton = make("button", "Registrar resultado seleccionado", "secondary");
    current.outcomeButton.id = "code-evaluations-outcome-submit";
    current.outcomeButton.type = "button";
    current.outcomeButton.dataset.evalWrite = "true";
    current.outcomeButton.addEventListener("click", () => void recordOutcome(current));
    actions.append(outcomeFields, current.outcomeButton,
      make("p", "Failed, Cancelled y NoOutput son registros técnicos. No generan mediciones ni juicios.", "muted compact"));
    root.append(compare, actions);
    current.reviewHost = make("div", null, "code-evaluation-review-host");
    current.reviewHost.id = "code-evaluation-review-host";
    current.reviewHost.hidden = true;
    root.append(current.reviewHost);
    return root;
  }

  async function refreshCatalog(current, userInitiated = false, allowBusy = false) {
    if (current.busy && !allowBusy) return false;
    const ownGeneration = generation;
    const old = current.readController;
    old?.abort();
    const controller = new AbortController();
    current.readController = controller;
    const parentAbort = () => controller.abort();
    current.context.signal?.addEventListener("abort", parentAbort, { once: true });
    const endpoint = evaluationEndpoint(current.context);
    const url = urlWithParams(endpoint, { generation: current.context.generation,
      protocolOffset: current.protocolOffset, packageOffset: current.packageOffset, take: 20,
      historical: current.context.historical === true ? "true" : null });
    if (userInitiated) setStatus(current, "Actualizando desde el servidor.");
    current.refreshButton.disabled = true;
    try {
      const value = await readJson(url, controller.signal);
      if (!responseIsCurrent(current, ownGeneration) || controller.signal.aborted) return false;
      if (value?.snapshotId !== current.context.snapshotId || value?.profileId !== current.context.profileId
        || value?.generation !== current.context.generation) {
        throw new Error("El catálogo de evaluación no coincide con el snapshot, perfil y generación fijados.");
      }
      current.catalog = value;
      current.uncertain = false;
      renderCatalog(current);
      setStatus(current, "Estado actualizado. Las escrituras permanecen explícitas.");
      return true;
    } catch (error) {
      if (!responseIsCurrent(current, ownGeneration) || controller.signal.aborted) return false;
      current.catalog = null;
      current.detail = null;
      current.resultsHost.replaceChildren();
      renderCatalog(current);
      setStatus(current, error?.message || "No se pudo actualizar el catálogo.", true);
      return false;
    } finally {
      current.context.signal?.removeEventListener("abort", parentAbort);
      if (responseIsCurrent(current, ownGeneration)) current.refreshButton.disabled = current.busy;
    }
  }

  async function loadProtocolDetails(current, protocolId, allowBusy = false) {
    if (!safeId(protocolId) || (current.busy && !allowBusy)) return false;
    const ownGeneration = generation;
    current.detailController?.abort();
    const controller = new AbortController();
    current.detailController = controller;
    const parentAbort = () => controller.abort();
    current.context.signal?.addEventListener("abort", parentAbort, { once: true });
    current.resultsHost.replaceChildren(make("p", "Leyendo variantes y mediciones existentes.", "muted compact"));
    try {
      const base = evaluationEndpoint(current.context) + "/protocols/" + encodeURIComponent(protocolId);
      const detail = await readJson(urlWithParams(base, {
        generation: current.context.generation,
        historical: current.context.historical === true ? "true" : null,
        variantOffset: current.variantOffset,
        variantTake: current.pageSizes.variant,
        resultOffset: current.resultOffset,
        resultTake: current.pageSizes.result,
        referenceResultOffset: current.referenceResultOffset,
        referenceResultTake: current.pageSizes.referenceResult,
        referenceOffset: current.referenceOffset,
        referenceTake: current.pageSizes.reference
      }), controller.signal);
      if (!responseIsCurrent(current, ownGeneration) || controller.signal.aborted || current.selectedProtocolId !== protocolId) return false;
      if (detail?.protocol?.id !== protocolId || detail.protocol.snapshotId !== current.context.snapshotId
        || detail.protocol.profileId !== current.context.profileId || detail.protocol.generation !== current.context.generation)
        throw new Error("El detalle no coincide con el protocolo y la activación seleccionados.");
      current.detail = detail;
      renderProtocolDetails(current);
      setStatus(current, "Comparación leída. No se cambiaron runs, mediciones ni referencias.");
      return true;
    } catch (error) {
      if (!responseIsCurrent(current, ownGeneration) || controller.signal.aborted) return false;
      current.resultsHost.replaceChildren(make("p", error?.message || "No se pudo leer el protocolo.", "badge warning"));
      setStatus(current, error?.message || "No se pudo leer el protocolo.", true);
      return false;
    } finally {
      current.context.signal?.removeEventListener("abort", parentAbort);
    }
  }

  async function runMutation(current, action, url, body) {
    if (current.busy || current.uncertain || current.catalog?.current !== true || current.catalog?.readOnly === true) return;
    const ownGeneration = generation;
    current.mutationController?.abort();
    const controller = new AbortController();
    current.mutationController = controller;
    const parentAbort = () => controller.abort();
    current.context.signal?.addEventListener("abort", parentAbort, { once: true });
    setBusy(current, true);
    setStatus(current, action + " en curso. No se repetirá automáticamente.");
    try {
      const receipt = await postJson(url, body, controller.signal);
      if (!responseIsCurrent(current, ownGeneration) || controller.signal.aborted) return;
      setStatus(current, action + " confirmado. Actualizando el estado de solo lectura.");
      if (receipt?.protocol?.id) {
        current.selectedProtocolId = receipt.protocol.id;
        current.protocolSelect.value = receipt.protocol.id;
      }
      if (receipt?.id && receipt?.spec && receipt?.snapshotId === current.context.snapshotId
        && receipt?.profileId === current.context.profileId && receipt?.generation === current.context.generation) {
        current.selectedProtocolId = receipt.id;
        current.protocolSelect.value = receipt.id;
      }
      if (receipt?.id && receipt?.protocolId) {
        current.selectedProtocolId = receipt.protocolId;
        current.protocolSelect.value = receipt.protocolId;
      }
      current.uncertain = false;
      current.variantOffset = 0;
      current.resultOffset = 0;
      current.referenceResultOffset = 0;
      current.referenceOffset = 0;
      const catalogRead = await refreshCatalog(current, false, true);
      const detailRead = catalogRead
        ? (current.selectedProtocolId ? await loadProtocolDetails(current, current.selectedProtocolId, true) : true)
        : false;
      if (catalogRead && detailRead)
        setStatus(current, action + " confirmado. No se ejecutó ninguna variante ni se crearon dictámenes.");
      else
        setStatus(current, action + " confirmado; la vista no pudo actualizarse. Usa «Actualizar estado» para volver a leerla; no se repetirá la escritura.", true);
    } catch (error) {
      if (!responseIsCurrent(current, ownGeneration) || controller.signal.aborted) return;
      if (error?.requestOutcomeUncertain) {
        current.uncertain = true;
        setStatus(current, "No se conoce el resultado de la escritura. No se reintentará. Usa «Actualizar estado» para comprobar lo persistido antes de decidir otra acción.", true);
      } else {
        setStatus(current, error?.message || (action + " rechazado."), true);
      }
    } finally {
      current.context.signal?.removeEventListener("abort", parentAbort);
      if (responseIsCurrent(current, ownGeneration)) setBusy(current, false);
    }
  }

  function postUrl(current, suffix) {
    return evaluationEndpoint(current.context) + suffix + "?configuration=" + encodeURIComponent(current.context.configuration);
  }

  async function registerProtocol(current) {
    if (!current.catalog?.canRegister || current.catalog?.current !== true || current.catalog?.readOnly === true) {
      setStatus(current, "El servidor no habilita un preregistro previo para esta revisión. No se enviará la solicitud.", true);
      return;
    }
    try {
      const spec = buildProtocolSpec(current);
      await runMutation(current, "Preregistro", postUrl(current, "/protocols"), {
        expectedSnapshotId: current.context.snapshotId, expectedGeneration: current.context.generation, spec
      });
    } catch (error) { setStatus(current, error.message, true); }
  }

  async function freezePackage(current) {
    const protocolId = current.protocolSelect.value;
    const variantKey = current.variantSelect.value;
    const packageId = current.packageSelect.value;
    if (!safeId(protocolId) || !safeId(packageId) || !variantKey) {
      setStatus(current, "Selecciona explícitamente un protocolo, una variante y un paquete elegible.", true);
      return;
    }
    await runMutation(current, "Congelación", postUrl(current, "/protocols/" + encodeURIComponent(protocolId) + "/freeze"), {
      expectedSnapshotId: current.context.snapshotId, expectedGeneration: current.context.generation, variantKey, packageId
    });
  }

  async function recordOutcome(current) {
    const protocolId = current.protocolSelect.value;
    const variantKey = current.variantSelect.value;
    const outcome = current.outcomeSelect.value;
    const reasonCode = current.reasonInput.value.trim();
    if (!safeId(protocolId) || !variantKey || !["Failed", "Cancelled", "NoOutput"].includes(outcome) || !reasonCode) {
      setStatus(current, "Selecciona protocolo, variante y resultado, e indica un motivo codificado.", true);
      return;
    }
    await runMutation(current, "Registro de resultado", postUrl(current, "/protocols/" + encodeURIComponent(protocolId) + "/outcome"), {
      expectedSnapshotId: current.context.snapshotId, expectedGeneration: current.context.generation, variantKey, outcome, reasonCode
    });
  }

  function clear() {
    generation++;
    window.codeCampaignRegistration?.clear();
    window.codeCampaignAssessment?.clear();
    window.codeCampaignIncidents?.clear();
    window.codeSharedFileDecisions?.clear();
    window.codeEvaluationReview?.clear();
    if (!active) return;
    active.controller.abort();
    active.readController?.abort();
    active.detailController?.abort();
    active.mutationController?.abort();
    active.context.signal?.removeEventListener("abort", active.parentAbort);
    active.host.replaceChildren();
    active.host.hidden = true;
    active = null;
  }

  function render(host, context) {
    clear();
    if (!host || !context || context.signal?.aborted || !context.source || !context.snapshotId || !context.profileId
      || !Number.isSafeInteger(context.generation) || context.generation < 1
      || !Number.isSafeInteger(context.configuration) || context.configuration < 1 || !context.basePath) return null;
    const ownGeneration = generation;
    const controller = new AbortController();
    const current = {
      host, context, controller, ownGeneration, busy: false, uncertain: false, catalog: null, detail: null,
      selectedProtocolId: null, selectedPackageId: null, selectedVariantKey: null,
      protocolOffset: 0, packageOffset: 0, variantOffset: 0, resultOffset: 0,
      referenceResultOffset: 0, referenceOffset: 0,
      pageSizes: { variant: 5, result: 10, referenceResult: 10, reference: 10 }
    };
    active = current;
    const abortParent = () => controller.abort();
    current.parentAbort = abortParent;
    context.signal?.addEventListener("abort", abortParent, { once: true });
    current.root = buildUi(current, context.onBack);
    host.hidden = false;
    host.replaceChildren(current.root);
    current.refreshButton.disabled = false;
    void refreshCatalog(current, false);
    return current.root;
  }

  window.codeEvaluations = Object.freeze({ render, clear });
})();
