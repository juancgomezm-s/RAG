(function () {
  "use strict";

  const MAX_PREVIEWS = 8;
  const MAX_BLOCKS = 128;
  const MAX_TEXT_BYTES = 64 * 1024;
  const DIGEST = /^[a-f0-9]{64}$/i;
  const encoder = new TextEncoder();

  function node(tag, text, className) {
    const result = document.createElement(tag);
    if (text !== undefined && text !== null) result.textContent = String(text);
    if (className) result.className = className;
    return result;
  }

  function makeButton(id, label, action) {
    const button = node("button", label);
    button.type = "button";
    button.id = id;
    button.addEventListener("click", action);
    return button;
  }

  function utf8Prefix(value, remainingBytes) {
    let output = "";
    let used = 0;
    for (const character of value) {
      const bytes = encoder.encode(character).length;
      if (used + bytes > remainingBytes) break;
      output += character;
      used += bytes;
    }
    return { text: output, bytes: used, truncated: output.length !== value.length };
  }

  function isPdfCandidate(candidate) {
    return candidate && typeof candidate.path === "string" && candidate.path.length > 0 && candidate.path.length <= 1024
      && !/^(?:[a-z]:|[\\/]{1,2})/i.test(candidate.path) && !candidate.path.includes("\u0000") && /\.pdf$/i.test(candidate.path)
      && !candidate.path.split(/[\\/]/).some(part => part === "." || part === "..")
      && typeof candidate.resourceId === "string" && candidate.resourceId.length > 0 && candidate.resourceId.length <= 256
      && DIGEST.test(candidate.sourceSha256 ?? "") && ["structured", "legacy"].includes(candidate.mode)
      && typeof candidate.extractor === "string" && candidate.extractor.length > 0 && candidate.extractor.length <= 256;
  }

  function validateResponse(value, request, candidate, structuredPdf) {
    if (!value || value.refreshId !== request.refreshId || value.path !== request.path || value.page !== request.page
      || value.mode !== candidate.mode || value.resourceId !== candidate.resourceId
      || value.sourceSha256 !== candidate.sourceSha256 || value.extractor !== candidate.extractor || !DIGEST.test(value.reportSha256 ?? "")
      || typeof value.token !== "string" || value.token.length < 1 || value.token.length > 512 || /[\u0000-\u001f\u007f]/.test(value.token)
      || typeof value.extractor !== "string" || value.extractor.length < 1 || value.extractor.length > 256
      || !Number.isSafeInteger(value.pageCount) || value.pageCount < 1 || value.pageCount > 64
      || !Number.isSafeInteger(value.page) || value.page < 1 || value.page > value.pageCount
      || typeof value.displayTruncated !== "boolean" || !Number.isSafeInteger(value.totalBlocks) || value.totalBlocks < 0
      || typeof value.reused !== "boolean" || typeof value.expiresUtc !== "string" || !Number.isFinite(Date.parse(value.expiresUtc))) {
      throw new Error("La respuesta de extracción no coincide con esta vista previa. Genera una comparación nueva.");
    }
    if (structuredPdf) {
      const literalFallback = value.structuredBlocks === null && typeof value.text === "string" && value.totalBlocks === 0;
      const hasStructuredBlocks = Array.isArray(value.structuredBlocks) && value.text === null && value.structuredBlocks.length <= MAX_BLOCKS;
      if (!literalFallback && !hasStructuredBlocks) {
        throw new Error("La respuesta estructurada no cumple el formato esperado.");
      }
      if (hasStructuredBlocks) {
        for (const [index, block] of value.structuredBlocks.entries()) {
          if (!block || !Number.isSafeInteger(block.order) || block.order !== index
            || !["paragraph", "heading", "list_item", "other"].includes(block.kind) || typeof block.text !== "string"
            || (block.headingLevel !== null && block.headingLevel !== undefined && (!Number.isSafeInteger(block.headingLevel) || block.headingLevel < 1))) {
            throw new Error("Un bloque de la respuesta no cumple el formato esperado.");
          }
        }
        if (value.totalBlocks < value.structuredBlocks.length) throw new Error("El total de bloques no coincide con la página recibida.");
      }
    } else if (typeof value.text !== "string" || value.structuredBlocks !== null) {
      throw new Error("La respuesta de texto no cumple el formato esperado.");
    }
    const displayBytes = structuredPdf && Array.isArray(value.structuredBlocks)
      ? value.structuredBlocks.reduce((total, block) => total + encoder.encode(block.text).length, 0)
      : encoder.encode(value.text).length;
    if (displayBytes > MAX_TEXT_BYTES) {
      throw new Error("La respuesta excede el límite de visualización por página.");
    }
    return value;
  }

  function renderReport(result, structuredPdf, resultHost) {
    resultHost.replaceChildren();
    const structuredFallback = structuredPdf && result.structuredBlocks === null && typeof result.text === "string";
    const modeLabel = structuredFallback
      ? "Modo estructurado seleccionado, pero el extractor no aportó estructura para esta página. Se muestra texto literal; no se infieren encabezados ni listas."
      : structuredPdf
        ? "Modo estructurado: se muestran solo los tipos de bloque informados por el extractor; esto no implica una revisión humana."
      : "Modo habitual (legacy): texto extraído de la página, sin estructura inferida.";
    resultHost.append(node("p", modeLabel, "compact"));
    const metadata = node("p", `Extractor: ${result.extractor} · SHA-256 del informe: ${result.reportSha256}`, "muted compact document-pdf-preview-metadata");
    resultHost.append(metadata);

    let bytesRemaining = MAX_TEXT_BYTES;
    let localTruncated = false;
    if (structuredPdf && !structuredFallback) {
      const blocks = result.structuredBlocks.slice(0, MAX_BLOCKS);
      if (result.totalBlocks > blocks.length) localTruncated = true;
      const list = node("ol", undefined, "document-pdf-preview-blocks");
      for (const block of blocks) {
        if (bytesRemaining <= 0) { localTruncated = true; break; }
        const prefix = utf8Prefix(block.text, bytesRemaining);
        bytesRemaining -= prefix.bytes;
        if (prefix.truncated) localTruncated = true;
        const item = node("li", undefined, "document-pdf-preview-block");
        let kind = "Bloque sin clasificación";
        if (block.kind === "paragraph") kind = "Párrafo";
        else if (block.kind === "heading") kind = Number.isSafeInteger(block.headingLevel) && block.headingLevel >= 1
          ? `Encabezado · nivel ${block.headingLevel}` : "Encabezado";
        else if (block.kind === "list_item") kind = "Elemento de lista";
        item.append(node("span", kind, "document-pdf-preview-kind"), node("pre", prefix.text, "document-pdf-preview-text"));
        list.append(item);
      }
      resultHost.append(list);
      if (result.displayTruncated || localTruncated) {
        resultHost.append(node("p", `Se muestra una parte de la página por el límite de visualización (hasta ${MAX_BLOCKS} bloques y 64 KiB de texto). El informe completo permanece limitado en el servidor para la publicación.`, "alert compact"));
      } else {
        resultHost.append(node("p", `${result.totalBlocks} bloques informados por el extractor.`, "muted compact"));
      }
    } else {
      const prefix = utf8Prefix(result.text, bytesRemaining);
      localTruncated = prefix.truncated;
      resultHost.append(node("pre", prefix.text, "document-pdf-preview-text document-pdf-preview-legacy"));
      if (result.displayTruncated || localTruncated) {
        resultHost.append(node("p", `Se muestra una parte del texto por el límite de 64 KiB por página. El informe completo permanece limitado en el servidor para la publicación.`, "alert compact"));
      }
    }
  }

  function create(options) {
    const { container, refreshId, structuredPdf, candidates, candidateListAvailable, signal, request, onStateChange } = options;
    const rawCandidates = Array.isArray(candidates) ? candidates : [];
    const ids = new Set();
    const paths = new Set();
    const candidateListValid = candidateListAvailable === true && Array.isArray(candidates)
      && rawCandidates.every(candidate => {
        if (!isPdfCandidate(candidate) || ids.has(candidate.resourceId) || paths.has(candidate.path)) return false;
        ids.add(candidate.resourceId);
        paths.add(candidate.path);
        return true;
      });
    const allCandidates = candidateListValid ? rawCandidates : [];
    const eligible = allCandidates.filter(candidate => candidate.mode === (structuredPdf ? "structured" : "legacy"));
    const modeBlocked = allCandidates.filter(candidate => candidate.mode !== (structuredPdf ? "structured" : "legacy"));
    const panel = node("section", undefined, "maintenance-task document-pdf-preview");
    panel.id = "document-pdf-preview-panel";
    panel.append(node("h4", "Texto extraído de PDFs nuevos o modificados"));
    panel.append(node("p", "La vista es opcional y no equivale a una revisión humana. Los PDFs no abiertos siguen el flujo habitual de publicación.", "compact"));
    const count = node("p", "Vistas abiertas: 0 de " + allCandidates.length + " PDFs con cambios.", "compact");
    count.id = "document-pdf-preview-count";
    count.setAttribute("role", "status");
    count.setAttribute("aria-live", "polite");
    panel.append(count);
    const entriesHost = node("div", undefined, "document-pdf-preview-items");
    panel.append(entriesHost);
    container.append(panel);
    if (!candidateListValid) {
      entriesHost.append(node("p", "El servidor no confirmó la lista de PDFs elegibles para este diff. No se habilita la vista de contenido; genera un diff nuevo.", "alert compact"));
    }

    const opened = new Map();
    const busy = new Set();
    let blocked = false;
    let disposed = false;
    const entries = [];

    function notify() {
      count.textContent = `Vistas abiertas: ${opened.size} de ${allCandidates.length} PDFs con cambios. Abrir una vista no indica revisión humana completa.`
        + (modeBlocked.length ? ` ${modeBlocked.length} ${modeBlocked.length === 1 ? "requiere" : "requieren"} un modo distinto al selector.` : "");
      for (const entry of entries) entry.updateButtons();
      if (typeof onStateChange === "function") onStateChange({ busy: busy.size > 0, opened: opened.size, total: allCandidates.length, blocked, modeMismatch: modeBlocked.length > 0 });
    }

    function abortAll() {
      for (const entry of entries) {
        entry.generation++;
        entry.controller?.abort();
        entry.controller = null;
        entry.cancel.hidden = true;
        entry.state.textContent = "La solicitud se interrumpió; no se volverá a enviar automáticamente.";
        busy.delete(entry);
      }
      notify();
    }

    function dispose() {
      if (disposed) return opened.size;
      disposed = true;
      abortAll();
      panel.remove();
      return opened.size;
    }

    for (const [index, candidate] of allCandidates.entries()) {
      const card = node("article", undefined, "document-pdf-preview-card");
      const header = node("div", undefined, "document-pdf-preview-card-heading");
      header.append(node("strong", candidate.path), node("span", "Añadido o con SHA distinto al publicado", "muted compact"));
      const candidateMode = candidate.mode === "structured" ? "estructurado" : "legacy";
      const modeMatches = eligible.includes(candidate);
      const state = node("p", modeMatches
        ? "Sin vista de contenido abierta."
        : `Este PDF requiere modo ${candidateMode}; el selector del diff no coincide. La UI no cambiará el modo ni sustituirá tokens automáticamente.`, modeMatches ? "compact" : "alert compact");
      state.id = `document-pdf-preview-state-${index}`;
      state.setAttribute("role", "status");
      state.setAttribute("aria-live", "polite");
      const resultHost = node("div");
      resultHost.id = `document-pdf-preview-result-${index}`;
      resultHost.hidden = true;
      const controls = node("div", undefined, "document-pdf-preview-controls");
      const open = makeButton(`document-pdf-preview-open-${index}`, "Ver extracción", () => void loadPage(1));
      const previous = makeButton(`document-pdf-preview-prev-${index}`, "Página anterior", () => void loadPage(entry.currentPage - 1));
      const next = makeButton(`document-pdf-preview-next-${index}`, "Página siguiente", () => void loadPage(entry.currentPage + 1));
      const cancel = makeButton(`document-pdf-preview-cancel-${index}`, "Cancelar carga", () => {
        if (!entry.controller) return;
        entry.generation++;
        entry.state.textContent = "Cancelación solicitada; se conserva cualquier token de informe que ya estuviera abierto.";
        entry.controller.abort();
      });
      previous.hidden = true;
      next.hidden = true;
      cancel.hidden = true;
      const pager = node("span", "", "document-pdf-preview-page");
      pager.id = `document-pdf-preview-page-${index}`;
      controls.append(open, previous, pager, next, cancel);
      const entry = {
        path: candidate.path, resourceId: candidate.resourceId, generation: 0, controller: null, currentPage: 1, pageCount: 0,
        open, previous, next, cancel, pager, state, resultHost,
        updateButtons() {
          const anyInFlight = busy.size > 0;
          const thisInFlight = busy.has(entry);
          open.disabled = disposed || anyInFlight || blocked || !modeMatches || (!opened.has(entry.path) && opened.size >= MAX_PREVIEWS);
          previous.disabled = anyInFlight || entry.currentPage <= 1;
          next.disabled = anyInFlight || entry.pageCount < 1 || entry.currentPage >= entry.pageCount;
          previous.hidden = entry.pageCount < 1;
          next.hidden = entry.pageCount < 1;
          pager.textContent = entry.pageCount ? `Página ${entry.currentPage} de ${entry.pageCount}` : "";
          cancel.hidden = !thisInFlight;
        }
      };
      entries.push(entry);
      card.append(header, controls, state, resultHost);
      entriesHost.append(card);

      async function loadPage(page) {
        if (disposed || signal?.aborted || busy.size > 0 || blocked || !modeMatches || !Number.isSafeInteger(page) || page < 1 || page > 64) return;
        if (!opened.has(entry.path) && opened.size >= MAX_PREVIEWS) {
          state.textContent = `Se alcanzó el límite de ${MAX_PREVIEWS} PDFs con vista abierta para este diff. Genera otro diff para reemplazar las vistas.`;
          return;
        }
        const existing = opened.get(entry.path);
        const controller = new AbortController();
        const generation = ++entry.generation;
        entry.controller = controller;
        busy.add(entry);
        state.textContent = `Cargando página ${page}; no se ejecutarán cargas paralelas de vista PDF.`;
        entry.updateButtons();
        notify();
        const abortFromPage = () => controller.abort();
        signal?.addEventListener("abort", abortFromPage, { once: true });
        const body = { refreshId, path: entry.path, structuredPdf: structuredPdf === true, page };
        if (existing?.token) body.token = existing.token;
        try {
          const payload = await request(body, controller.signal);
          if (disposed || signal?.aborted || controller.signal.aborted || generation !== entry.generation || entry.controller !== controller) return;
          const result = validateResponse(payload, body, candidate, structuredPdf === true);
          if (existing && (existing.resourceId !== result.resourceId || existing.token !== result.token
            || existing.reportSha256 !== result.reportSha256 || existing.sourceSha256 !== result.sourceSha256 || existing.mode !== result.mode)) {
            blocked = true;
            throw new Error("La página recibida no pertenece al informe ya abierto. Genera un diff nuevo antes de aplicar.");
          }
          const conflict = [...opened.values()].find(item => item.resourceId === result.resourceId && item.path !== entry.path);
          if (conflict) throw new Error("La respuesta asignó un PDF ya usado a otra ruta. La vista se bloqueó.");
          opened.set(entry.path, {
            path: entry.path, resourceId: result.resourceId, token: result.token,
            reportSha256: result.reportSha256, sourceSha256: result.sourceSha256, mode: result.mode
          });
          entry.resourceId = result.resourceId;
          entry.currentPage = result.page;
          entry.pageCount = result.pageCount;
          renderReport(result, structuredPdf === true, resultHost);
          resultHost.hidden = false;
          state.textContent = `${result.mode === "structured" ? "Informe estructurado" : "Informe legacy"} abierto. Expira ${new Date(result.expiresUtc).toLocaleString()}. El token se reutilizará en Apply.`;
        } catch (error) {
          if (controller.signal.aborted || signal?.aborted || disposed || generation !== entry.generation) {
            state.textContent = "Carga cancelada. La vista anterior y su token, si ya existían, se conservan.";
          } else {
            if (error?.status === 409) blocked = true;
            if (error?.status === 409 && error?.code === "pdf_mode_conflict") {
              state.textContent = `${error.message} No se cambió el selector ni se sustituyeron tokens. Elige manualmente el modo persistido y genera otra comparación.`;
            } else {
              state.textContent = error?.status === 409
                ? `${error.message} La vista dejó de ser aplicable; genera una comparación nueva.`
                : error?.message || "No se pudo abrir el contenido PDF.";
            }
          }
        } finally {
          signal?.removeEventListener("abort", abortFromPage);
          if (entry.controller === controller) {
            entry.controller = null;
            busy.delete(entry);
          }
          if (!disposed) {
            entry.updateButtons();
            notify();
          }
        }
      }

      entry.loadPage = loadPage;
      entry.updateButtons();
    }

    if (!allCandidates.length && candidateListValid) entriesHost.append(node("p", "No hay PDFs nuevos o con SHA distinto al publicado en este diff.", "muted compact"));
    if (signal) signal.addEventListener("abort", dispose, { once: true });
    notify();

    return {
      abortRequests: abortAll,
      dispose,
      getTokens() {
        return [...opened.values()].map(({ resourceId, token }) => ({ resourceId, token }));
      },
      getTokenCount() { return opened.size; },
      isBusy() { return busy.size > 0; },
      isBlocked() { return blocked; },
      isModeBlocked() { return modeBlocked.length > 0; }
    };
  }

  window.documentPdfPreview = { create };
})();
