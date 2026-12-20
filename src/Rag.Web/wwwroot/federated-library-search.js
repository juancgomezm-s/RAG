(function () {
  "use strict";

  const groupStates = Object.freeze({
    results: "Resultados", empty: "Sin resultados", unavailable: "No disponible",
    incompatible_provider: "Proveedor incompatible", timed_out: "Tiempo agotado",
    not_started: "No iniciada", failed: "Fallida"
  });
  const catalogStates = Object.freeze({
    available: "Disponible", unpublished: "Sin publicación vigente",
    no_accessible_documents: "Sin documentos accesibles", blocked: "No disponible"
  });
  const codeMessages = Object.freeze({
    no_publication: "La biblioteca no tiene una publicación vigente.",
    no_accessible_documents: "La biblioteca no tiene documentos accesibles.",
    library_blocked: "La biblioteca no está disponible.",
    provider_missing: "La búsqueda híbrida requiere un proveedor configurado.",
    embedding_space_incompatible: "El proveedor no es compatible con esta publicación.",
    source_changed: "La publicación cambió durante la consulta.",
    source_unavailable: "No se pudo consultar esta biblioteca.",
    request_timeout: "La consulta alcanzó el tiempo límite permitido."
  });
  const knownCodes = new Set([
    "no_publication", "no_accessible_documents", "library_blocked", "provider_missing",
    "embedding_space_incompatible", "source_changed", "source_unavailable", "request_timeout"
  ]);
  const allowedContentTypes = new Set([
    "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
    "application/pdf", "text/plain; charset=utf-8", "text/markdown; charset=utf-8", "text/csv; charset=utf-8"
  ]);
  const isDigest = value => typeof value === "string" && /^[a-f0-9]{64}$/.test(value);
  const isCount = value => Number.isSafeInteger(value) && value >= 0;
  const encode = value => encodeURIComponent(value);
  const evidencePath = (libraryId, publicationId, evidenceId) =>
    `/api/library-evidence/${encode(libraryId)}/${encode(publicationId)}/${encode(evidenceId)}`;
  const make = (tag, text, className) => {
    const node = document.createElement(tag);
    if (text !== undefined && text !== null) node.textContent = String(text);
    if (className) node.className = className;
    return node;
  };

  async function requestJson(path, options = {}) {
    const response = await fetch(path, {
      ...options,
      headers: { Accept: "application/json", ...options.headers }
    });
    if (!response.ok) {
      const problem = await response.json().catch(() => null);
      const error = new Error(problem?.message ?? problem?.error ?? `La solicitud federada no se completó (${response.status}).`);
      error.status = response.status;
      error.code = problem?.error ?? problem?.code ?? null;
      throw error;
    }
    return response.json();
  }

  function create(options) {
    const panel = options.panel;
    const librarySelect = options.librarySelect;
    const modeSelect = options.modeSelect;
    const queryInput = options.queryInput;
    const submitButton = options.submitButton;
    const cancelButton = options.cancelButton;
    const queryStatus = options.queryStatus;
    const results = options.results;
    const evidenceBody = options.evidenceBody;
    const evidenceTitle = options.evidenceTitle;
    const status = options.status;
    const send = options.requestJson ?? requestJson;
    const onCatalogChanged = options.onCatalogChanged ?? (() => {});

    let catalog = null;
    let allowed = new Set();
    let catalogController = null;
    let queryController = null;
    let evidenceController = null;
    let generation = 0;
    let enabled = false;
    let busy = false;
    let catalogReady = false;

    function selectedIds() {
      return [...(librarySelect.selectedOptions ?? [])].map(option => option.value);
    }

    function selectedIdsAreAllowed(ids) {
      return Array.isArray(ids) && ids.length >= 1 && ids.length <= (catalog?.capabilities.maxLibraries ?? 0)
        && new Set(ids).size === ids.length && ids.every(id => allowed.has(id));
    }

    function clearEvidence(message = "Selecciona una cita para revalidarla en su biblioteca.") {
      evidenceController?.abort();
      evidenceController = null;
      evidenceBody.textContent = message;
    }

    function clearResults(message = "") {
      results.replaceChildren();
      queryStatus.textContent = message;
      clearEvidence();
    }

    function updateControls() {
      const ids = selectedIds();
      const selectionReady = catalogReady && enabled && selectedIdsAreAllowed(ids);
      librarySelect.disabled = !catalogReady || !enabled || busy || allowed.size === 0;
      modeSelect.disabled = !catalogReady || !enabled || busy;
      submitButton.disabled = !selectionReady || busy || queryInput.value.trim().length < 1
        || queryInput.value.trim().length > 512;
      cancelButton.hidden = !busy;
      cancelButton.disabled = !busy;
    }

    function syncModes() {
      if (!catalog) {
        const lexical = make("option", "Por palabras");
        lexical.value = "lexical";
        modeSelect.replaceChildren(lexical);
        modeSelect.value = "lexical";
        modeSelect.disabled = true;
        return;
      }
      const previous = modeSelect.value;
      const modes = ["lexical", ...(catalog.capabilities.hybridAvailable ? ["hybrid"] : [])];
      modeSelect.replaceChildren(...modes.map(value => {
        const option = make("option", value === "lexical" ? "Por palabras" : "Híbrida");
        option.value = value;
        return option;
      }));
      modeSelect.value = modes.includes(previous) ? previous : "lexical";
      updateControls();
    }

    function invalidate(message = "La consulta cambió. Vuelve a ejecutarla para obtener grupos vigentes.") {
      generation += 1;
      queryController?.abort();
      queryController = null;
      busy = false;
      updateControls();
      clearResults(message);
    }

    function cancel(message = "Consulta cancelada.") {
      generation += 1;
      queryController?.abort();
      queryController = null;
      busy = false;
      updateControls();
      clearResults(message);
    }

    function validateCatalog(value) {
      const caps = value?.capabilities;
      if (value?.mode !== "federated" || caps?.federatedLibrarySearch !== true
        || typeof caps.hybridAvailable !== "boolean"
        || !Number.isSafeInteger(caps.maxLibraries) || caps.maxLibraries < 1 || caps.maxLibraries > 4
        || !Number.isSafeInteger(caps.maxResultsPerLibrary) || caps.maxResultsPerLibrary < 1 || caps.maxResultsPerLibrary > 10
        || !Number.isSafeInteger(caps.maxContextUtf8Bytes) || caps.maxContextUtf8Bytes < 1 || caps.maxContextUtf8Bytes > 32768
        || !Number.isSafeInteger(caps.defaultContextUtf8Bytes) || caps.defaultContextUtf8Bytes < 1
        || caps.defaultContextUtf8Bytes > caps.maxContextUtf8Bytes
        || !Array.isArray(value.libraries) || value.libraries.length > caps.maxLibraries) return false;
      const seen = new Set();
      for (const item of value.libraries) {
        if (!item || typeof item.libraryId !== "string" || item.libraryId.length < 1 || item.libraryId.length > 128
          || /[\u0000-\u001f\/\\]/.test(item.libraryId) || seen.has(item.libraryId)
          || !Object.hasOwn(catalogStates, item.status)
          || (item.publicationId !== null && item.publicationId !== undefined && !isDigest(item.publicationId))
          || !isCount(item.publishedDocuments) || !isCount(item.accessibleDocuments)
          || (item.code !== null && item.code !== undefined && !knownCodes.has(item.code))) return false;
        seen.add(item.libraryId);
      }
      return true;
    }

    function catalogLabel(item) {
      const counts = `${new Intl.NumberFormat("es-MX").format(item.accessibleDocuments)} de ${new Intl.NumberFormat("es-MX").format(item.publishedDocuments)} documentos accesibles`;
      return item.status === "available" ? `${item.libraryId} · ${catalogStates[item.status]} · ${counts}`
        : `${item.libraryId} · ${catalogStates[item.status]}`;
    }

    async function loadCatalog() {
      const priorSelection = selectedIds();
      catalogController?.abort();
      invalidate("Cargando el catálogo permitido por este host.");
      catalog = null;
      catalogReady = false;
      allowed = new Set();
      panel.hidden = false;
      librarySelect.replaceChildren();
      syncModes();
      if (!enabled) {
        status.textContent = "Este host no habilitó la consulta federada.";
        updateControls();
        return false;
      }

      const current = new AbortController();
      catalogController = current;
      status.textContent = "Cargando bibliotecas permitidas por el host.";
      const requestGeneration = generation;
      try {
        const value = await send("/api/query-libraries", { signal: current.signal });
        if (catalogController !== current || current.signal.aborted || generation !== requestGeneration) return false;
        if (!validateCatalog(value)) throw new Error("El host devolvió un catálogo federado no válido.");
        catalog = value;
        allowed = new Set(value.libraries.map(item => item.libraryId));
        const prior = new Set(priorSelection);
        librarySelect.replaceChildren(...value.libraries.map(item => {
          const option = make("option", catalogLabel(item));
          option.value = item.libraryId;
          option.selected = prior.has(item.libraryId);
          return option;
        }));
        catalogReady = true;
        syncModes();
        status.textContent = value.libraries.length
          ? `Selecciona de 1 a ${value.capabilities.maxLibraries} bibliotecas de la lista autorizada. Cada grupo conserva su propio orden y estado.`
          : "Este host no tiene bibliotecas autorizadas para consulta federada.";
        updateControls();
        onCatalogChanged(value);
        return true;
      } catch (error) {
        if (error.name === "AbortError" || catalogController !== current || current.signal.aborted) return false;
        catalog = null;
        allowed = new Set();
        catalogReady = false;
        librarySelect.replaceChildren();
        status.textContent = error.message;
        syncModes();
        updateControls();
        return false;
      } finally {
        if (catalogController === current) catalogController = null;
      }
    }

    function validLocation(hit) {
      if (hit.xlsx != null) return /\.xlsx$/i.test(hit.unitPath || "") && typeof hit.xlsx.sheet === "string" && typeof hit.xlsx.range === "string" && Number.isSafeInteger(hit.xlsx.rowOrdinal) && hit.xlsx.rowOrdinal >= 2 && hit.csv == null && hit.docx == null && hit.pdfPage == null && hit.byteOffset == null && hit.byteLength == null;
      const csvPath = window.documentCsvEvidence?.isCsvPath(hit) === true;
      if (csvPath !== (hit.csv !== null && hit.csv !== undefined)) return false;
      if (hit.csv !== null && hit.csv !== undefined) {
        if (hit.docx != null || hit.pdfPage != null || hit.byteOffset != null || hit.byteLength != null) return false;
        return window.documentCsvEvidence?.valid(hit.csv, hit) === true;
      }
      if (hit.docx !== null && hit.docx !== undefined) {
        if (hit.pdfPage != null || hit.byteOffset != null || hit.byteLength != null) return false;
        const formatted = window.documentDocxEvidence?.format(hit.docx);
        return typeof formatted === "string" && !formatted.startsWith("Localizador DOCX");
      }
      if (hit.pdfPage !== null && hit.pdfPage !== undefined)
        return Number.isSafeInteger(hit.pdfPage) && hit.pdfPage > 0 && hit.byteOffset == null && hit.byteLength == null;
      return isCount(hit.byteOffset) && Number.isSafeInteger(hit.byteLength) && hit.byteLength > 0;
    }

    function validGroup(group, requestedId, topK) {
      if (!group || group.libraryId !== requestedId || !Object.hasOwn(groupStates, group.status)
        || typeof group.limited !== "boolean" || !Array.isArray(group.hits)
        || (group.code !== null && group.code !== undefined && !knownCodes.has(group.code))
        || (group.message !== null && group.message !== undefined
          && (typeof group.message !== "string" || group.message.length > 512))) return false;
      if (group.publicationId !== null && group.publicationId !== undefined && !isDigest(group.publicationId)) return false;
      const anchorRanks = new Set();
      for (const hit of group.hits) {
        if (!hit || !isDigest(hit.evidenceId) || !isDigest(hit.resourceId) || !isDigest(hit.versionId)
          || typeof hit.unitPath !== "string" || hit.unitPath.length < 1 || hit.unitPath.length > 512
          || typeof hit.text !== "string" || hit.text.length === 0 || typeof hit.anchor !== "boolean"
          || !Array.isArray(hit.requestedByRanks) || hit.requestedByRanks.some(rank => !Number.isSafeInteger(rank) || rank < 1 || rank > topK)
          || !validLocation(hit) || !isDigest(group.publicationId)
          || hit.citationHref !== evidencePath(group.libraryId, group.publicationId, hit.evidenceId)) return false;
        if (hit.anchor) {
          if (!Number.isSafeInteger(hit.rank) || hit.rank < 1 || hit.rank > topK || anchorRanks.has(hit.rank)) return false;
          anchorRanks.add(hit.rank);
        } else if (hit.rank !== null || hit.requestedByRanks.length === 0) return false;
      }
      if (group.status === "empty" && group.hits.length !== 0) return false;
      return true;
    }

    function validateQuery(value, requestedIds, requestedMode, topK, maxContext) {
      const structural = value && value.mode === requestedMode && ["complete", "partial"].includes(value.status)
        && typeof value.limited === "boolean" && value.maxContextUtf8Bytes === maxContext
        && Array.isArray(value.groups) && value.groups.length === requestedIds.length
        && value.groups.every((group, index) => validGroup(group, requestedIds[index], topK));
      if (!structural) return false;
      const allHits = value.groups.flatMap(group => group.hits);
      if (allHits.length > requestedIds.length * topK) return false;
      const encoder = new TextEncoder();
      const totalContextBytes = allHits.reduce((sum, hit) => sum + encoder.encode(hit.text).length, 0);
      return totalContextBytes <= maxContext;
    }

    function locationLabel(hit) {
      if (hit.xlsx != null) return "Excel · hoja " + hit.xlsx.sheet + " · " + hit.xlsx.range;
      if ((hit.csv !== null && hit.csv !== undefined) || window.documentCsvEvidence?.isCsvPath(hit) === true)
        return window.documentCsvEvidence?.format(hit.csv, hit) ?? "Localizador CSV no disponible";
      if (hit.docx !== null && hit.docx !== undefined)
        return window.documentDocxEvidence?.format(hit.docx) ?? "Localizador DOCX no disponible";
      if (hit.pdfPage !== null && hit.pdfPage !== undefined) return `PDF · página ${hit.pdfPage}`;
      return `Texto · bytes ${hit.byteOffset}–${hit.byteOffset + hit.byteLength}`;
    }

    function openEvidence(group, hit) {
      evidenceController?.abort();
      const current = new AbortController();
      evidenceController = current;
      const expectedHref = evidencePath(group.libraryId, group.publicationId, hit.evidenceId);
      const body = evidencePath(group.libraryId, group.publicationId, hit.evidenceId);
      evidenceTitle?.focus?.();
      evidenceBody.textContent = "Revalidando la cita en su biblioteca y publicación.";
      void (async () => {
        try {
          const view = await send(body, { signal: current.signal });
          if (evidenceController !== current || current.signal.aborted) return;
          const same = view && view.libraryId === group.libraryId && view.publicationId === group.publicationId
            && view.evidenceId === hit.evidenceId && view.resourceId === hit.resourceId && view.versionId === hit.versionId
            && view.unitPath === hit.unitPath && view.text === hit.text && isDigest(view.sourceSha256)
            && view.originalHref === expectedHref + "/original" && allowedContentTypes.has(view.contentType)
            && typeof view.fileDownloadName === "string" && view.fileDownloadName.length > 0
            && view.fileDownloadName.length <= 255 && !/[\u0000-\u001f\/\\]/.test(view.fileDownloadName)
            && (hit.csv == null || (view.contentType === "text/csv; charset=utf-8" && view.fileDownloadName.toLowerCase().endsWith(".csv")))
            && JSON.stringify(view.docx ?? null) === JSON.stringify(hit.docx ?? null)
            && JSON.stringify(view.csv ?? null) === JSON.stringify(hit.csv ?? null)
            && (view.pdfPage ?? null) === (hit.pdfPage ?? null)
            && (view.byteOffset ?? null) === (hit.byteOffset ?? null)
            && (view.byteLength ?? null) === (hit.byteLength ?? null);
          if (!same) throw new Error("La cita revalidada no coincide con el resultado de esta publicación.");

          const heading = make("h3", view.unitPath);
          const detail = make("dl");
          const fields = [
            ["Biblioteca", view.libraryId], ["Publicación", view.publicationId],
            ["Recurso", view.resourceId], ["Versión", view.versionId],
            ["SHA-256 del original", view.sourceSha256], ["Ubicación", locationLabel(view)]
          ];
          for (const [label, value] of fields) detail.append(make("dt", label), make("dd", value));
          const content = make("div", view.text, "excerpt");
          const original = make("a", "Descargar original verificado: " + view.fileDownloadName, "button");
          original.href = view.originalHref;
          original.target = "_blank";
          original.rel = "noopener noreferrer";
          const dl = make("p");
          dl.append(original);
          evidenceBody.replaceChildren(make("p", "Cita revalidada para la publicación vigente.", "badge good"), heading, detail,
            ...(hit.csv != null ? [make("p", "Texto derivado de una fila CSV; no es literal del original. RAG no ejecuta fórmulas; una hoja de cálculo externa podría interpretarlas.", "muted compact")] : []), content, dl);
        } catch (error) {
          if (error.name === "AbortError" || evidenceController !== current || current.signal.aborted) return;
          evidenceBody.replaceChildren(make("p", error.message, "alert"));
        } finally {
          if (evidenceController === current) evidenceController = null;
        }
      })();
    }

    function renderGroup(group) {
      const section = make("section", null, "panel federated-result-group");
      const heading = make("div", null, "federated-result-heading");
      heading.append(make("h3", group.libraryId), make("span", groupStates[group.status],
        group.status === "results" || group.status === "empty" ? "badge" : "badge warning"));
      section.append(heading);
      if (group.publicationId) section.append(make("p", "Publicación " + group.publicationId, "muted compact"));
      if (group.message) section.append(make("p", group.message, "compact"));
      if (group.code && !group.message && codeMessages[group.code]) section.append(make("p", codeMessages[group.code], "muted compact"));
      if (group.limited) section.append(make("p", "Este grupo se limitó por el presupuesto de resultados o contexto.", "warning compact"));
      if (!group.hits.length) {
        if (group.status === "empty") section.append(make("p", "No hubo coincidencias en esta biblioteca.", "muted"));
        return section;
      }
      for (const hit of group.hits) {
        const card = make("article", null, "panel federated-result-hit");
        const top = make("div", null, "result-top");
        const heading = make("div");
        const rankLabel = hit.anchor ? `Resultado local ${hit.rank}`
          : `Contexto para resultado${hit.requestedByRanks.length === 1 ? "" : "s"} ${hit.requestedByRanks.join(", ")}`;
        heading.append(make("strong", rankLabel), make("p", hit.unitPath, "muted compact"),
          make("p", locationLabel(hit), "muted compact"));
        if (hit.csv != null) heading.append(make("p", "Texto derivado de fila CSV; no representa bytes del original.", "muted compact"));
        top.append(heading, make("span", hit.anchor ? "Coincidencia" : "Contexto", "badge"));
        const text = make("p", hit.text, "federated-hit-text");
        const action = make("button", "Ver cita en " + group.libraryId, "secondary");
        action.type = "button";
        action.addEventListener("click", () => openEvidence(group, hit));
        card.append(top, text, action);
        section.append(card);
      }
      return section;
    }

    async function search(query, mode) {
      if (busy || !catalogReady || !enabled) return false;
      const normalized = typeof query === "string" ? query.trim() : "";
      const libraryIds = selectedIds();
      if (normalized.length < 1 || normalized.length > 512 || !selectedIdsAreAllowed(libraryIds)) {
        queryStatus.textContent = "Escribe una consulta y selecciona bibliotecas autorizadas (de 1 a "
          + (catalog?.capabilities.maxLibraries ?? 4) + ").";
        updateControls();
        return false;
      }
      const availableModes = ["lexical", ...(catalog.capabilities.hybridAvailable ? ["hybrid"] : [])];
      if (!availableModes.includes(mode)) {
        queryStatus.textContent = "El modo seleccionado no está disponible en este host.";
        return false;
      }
      const topK = Math.min(5, catalog.capabilities.maxResultsPerLibrary);
      const maxContextUtf8Bytes = Math.min(catalog.capabilities.defaultContextUtf8Bytes,
        catalog.capabilities.maxContextUtf8Bytes);
      const current = new AbortController();
      queryController = current;
      const thisGeneration = ++generation;
      busy = true;
      clearEvidence();
      results.replaceChildren();
      queryStatus.textContent = "Consultando cada biblioteca por separado.";
      updateControls();
      const request = { libraryIds, query: normalized, mode, perLibraryTopK: topK, maxContextUtf8Bytes };
      try {
        const value = await send("/api/library/query", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify(request), signal: current.signal
        });
        if (queryController !== current || current.signal.aborted || thisGeneration !== generation) return false;
        if (!validateQuery(value, libraryIds, mode, topK, maxContextUtf8Bytes))
          throw new Error("La respuesta federada no coincide con las bibliotecas y límites solicitados.");
        if (value.status === "partial") queryStatus.textContent = "Consulta parcial. Los resultados se conservan agrupados; no se comparan entre bibliotecas.";
        else queryStatus.textContent = "Consulta completa. Los resultados se ordenan solo dentro de cada biblioteca/publicación.";
        if (value.limited) queryStatus.textContent += " Se aplicó el límite global de contexto o resultados.";
        results.replaceChildren(...value.groups.map(renderGroup));
        return true;
      } catch (error) {
        if (error.name === "AbortError" || queryController !== current || current.signal.aborted || thisGeneration !== generation) return false;
        results.replaceChildren();
        queryStatus.textContent = error.message;
        return false;
      } finally {
        if (queryController === current) {
          queryController = null;
          busy = false;
          updateControls();
        }
      }
    }

    librarySelect.addEventListener("change", () => {
      invalidate("Cambiaste las bibliotecas seleccionadas. Vuelve a consultar para obtener resultados vigentes.");
      updateControls();
    });
    modeSelect.addEventListener("change", () => {
      invalidate("Cambiaste el modo de recuperación. Vuelve a consultar para obtener resultados vigentes.");
      updateControls();
    });
    queryInput.addEventListener("input", updateControls);
    cancelButton.addEventListener("click", () => cancel());

    return {
      setEnabled(value) {
        enabled = value === true;
        if (!enabled) {
          catalogController?.abort();
          cancel("Este host no habilitó la consulta federada.");
          catalog = null;
          allowed = new Set();
          catalogReady = false;
          librarySelect.replaceChildren();
          syncModes();
        }
        panel.hidden = false;
        status.textContent = enabled ? "Cargando bibliotecas permitidas por el host." : "Este host no habilitó la consulta federada.";
        updateControls();
      },
      loadCatalog,
      search,
      syncModes,
      invalidate,
      cancel,
      dispose() {
        generation += 1;
        catalogController?.abort();
        queryController?.abort();
        evidenceController?.abort();
        catalogController = queryController = evidenceController = null;
        busy = false;
      },
      hasActiveRequest() { return catalogController !== null || queryController !== null || evidenceController !== null; },
      getSelectedLibraryIds() { return selectedIds(); }
    };
  }

  window.federatedLibrarySearch = { create };
})();
