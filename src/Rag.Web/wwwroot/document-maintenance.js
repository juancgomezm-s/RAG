"use strict";

const documentMaintenanceApi = "/api/library/maintenance";
let documentMaintenancePage;
let documentPublication;
let documentPdfPreviewView;

function clearDocumentMaintenance() {
  documentPdfPreviewView?.dispose();
  documentPdfPreviewView = null;
  documentMaintenancePage?.abort();
  documentMaintenancePage = null;
}

function documentMaintenanceLink(params, label) {
  const link = element("a", label);
  link.href = "#mantenimientos?" + new URLSearchParams({ tipo: "documentos", ...params });
  return link;
}

function documentMaintenanceActions(...controls) {
  const row = element("div", null, "code-actions maintenance-actions");
  row.append(...controls);
  return row;
}

function documentMaintenancePanel(title, text) {
  const panel = element("section", null, "review-results maintenance-task maint-group");
  panel.append(element("h3", title));
  if (text) panel.append(element("p", text, "muted compact"));
  return panel;
}

function documentMaintenanceStatus() {
  const output = element("div", null, "maintenance-result maint-status");
  output.setAttribute("aria-live", "polite");
  return output;
}

function documentPresentationList(presentation) {
  const list = element("dl", null, "maintenance-summary");
  for (const [label, value] of [
    ["Título", presentation?.title], ["Resumen", presentation?.summary],
    ["Idioma", presentation?.language], ["Alias", presentation?.aliases?.join(", ")],
    ["Colaboradores", presentation?.contributors?.join(", ")]
  ]) if (value) list.append(element("dt", label), element("dd", value));
  return list;
}

function documentMaintenanceDraft(view, output, signal) {
  let request = 0;
  output.addEventListener("maintenance-reset", () => {
    ++request;
    output.replaceChildren();
  });
  return async (action, fields = {}) => {
    const current = ++request;
    const change = { action, expectedRevision: view.maintenance?.revision ?? 0, operationId: crypto.randomUUID(), ...fields };
    output.textContent = "Preparando vista previa…";
    try {
      const preview = await api(documentMaintenanceApi + "/preview", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ change }), signal
      });
      if (signal.aborted || current !== request) return;
      const doc = preview.document;
      const actions = { Register: "Registrar fuente", Title: "Guardar nombre", Add: "Incorporar documento", Move: "Confirmar movimiento",
        Edit: "Guardar metadatos", Retire: "Retirar documento", Restore: "Reactivar documento", Disable: "Retirar fuente", Enable: "Reactivar fuente" };
      const note = action === "Register" ? "El registro habilita la edición de la fuente. Los documentos publicados conservan su identidad y estado de acceso."
        : action === "Add" ? "El documento se incorpora con acceso revocado. Para consultarlo, publícalo y restaura el acceso de forma explícita."
        : action === "Move" ? "La ruta anterior deja de estar disponible. La identidad y la decisión de acceso se conservan."
        : action === "Retire" || action === "Disable" ? "El contenido queda fuera de consulta y citas. Los originales y el historial se conservan."
        : action === "Restore" || action === "Enable" ? "La reactivación mantiene las revocaciones individuales."
        : "El cambio queda registrado en el historial de mantenimiento.";
      const apply = codeButton(actions[action], () => void operateLibrary(() => postLibrary(documentMaintenanceApi + "/apply", { change, previewId: preview.id }),
        () => "Mantenimiento guardado.", { accessChanged: ["Move", "Retire", "Restore", "Disable", "Enable"].includes(action) }));
      apply.className = "";
      const cancel = codeButton("Descartar vista previa", () => output.dispatchEvent(new Event("maintenance-reset")));
      output.replaceChildren(element("h4", "Revisa el cambio"),
        element("p", `Configuración propuesta ${preview.revision} · ${preview.title} · ${preview.active ? "Activa" : "Retirada"}.`));
      if (doc) output.append(element("p", preview.from && preview.from !== doc.path ? `${preview.from} → ${doc.path}` : doc.path));
      if (doc?.presentation) output.append(documentPresentationList(doc.presentation));
      output.append(element("p", note, "compact"), documentMaintenanceActions(apply, cancel));
    } catch (error) { if (!signal.aborted && current === request) output.textContent = error.message; }
  };
}

function documentMetadata(doc, prepare) {
  const current = doc.presentation ?? {};
  const form = element("form", null, "judgment-form maintenance-form maint-fields");
  const fields = {
    title: codeField("Título del documento", current.title), summary: codeField("Resumen", current.summary, true),
    language: codeField("Idioma", current.language), aliases: codeField("Alias, uno por línea", current.aliases?.join("\n"), true),
    contributors: codeField("Colaboradores, uno por línea", current.contributors?.join("\n"), true)
  };
  const save = element("button", "Revisar metadatos", "secondary");
  save.type = "submit";
  form.append(...Object.values(fields).map(field => field.group), documentMaintenanceActions(save));
  form.addEventListener("submit", event => {
    event.preventDefault();
    const value = key => fields[key].input.value.trim() || null;
    const lines = key => value(key)?.split(/\r?\n/).map(item => item.trim()).filter(Boolean) ?? null;
    void prepare("Edit", { resourceId: doc.resourceId, presentation: { title: value("title"), summary: value("summary"),
      language: value("language"), aliases: lines("aliases"), contributors: lines("contributors") } });
  });
  return form;
}

function documentUploads(allowPdf, refreshFiles, allowDocx = false, allowCsv = false) {
  const box = documentMaintenancePanel("Cargar archivos", "Selecciona o arrastra hasta ocho archivos de 1 MiB. Declara el idioma del lote.");
  if (allowDocx === true)
    box.append(element("p", "DOCX: extracción local de párrafos y párrafos dentro de celdas. No se infieren páginas ni formato visual; la estructura fuera del subconjunto se rechaza.", "muted compact"));
  if (allowCsv === true)
    box.append(element("p", "CSV: UTF-8, cabecera y filas de anchura fija. Las citas son texto derivado de filas; no representan rangos de bytes ni citas literales del original.", "muted compact"));
  const picker = codeField("Archivos para incorporar");
  picker.input.type = "file";
  picker.input.multiple = true;
  picker.input.accept = [".md", ".txt", ...(allowPdf ? [".pdf"] : []), ...(allowDocx === true ? [".docx"] : []), ...(allowCsv === true ? [".csv"] : [])].join(",");
  const language = codeField("Idioma del lote, por ejemplo es-MX");
  language.input.maxLength = 35;
  const table = element("div", null, "maint-list");
  const status = element("p", "", "compact maint-status");
  status.setAttribute("role", "status");
  let files = [];
  let batch;
  let writing = false;
  const send = codeButton("Cargar lote revisado", async () => {
    if (writing || state.operating || state.querying) return;
    const body = new FormData();
    body.append("batch", batch);
    body.append("language", language.input.value.trim());
    for (const file of files) body.append("files", file);
    writing = true;
    render();
    try {
      const uploaded = await api(documentMaintenanceApi + "/upload", { method: "POST", body });
      status.textContent = "Carga guardada. Selecciona los archivos para incorporarlos: " + uploaded.map(item => item.path).join(", ") + ".";
      await refreshFiles(uploaded);
    } catch (error) {
      const diagnostic = window.documentCsvEvidence?.diagnosticMessage(error.code ?? error.message)
        ?? window.documentDocxEvidence?.diagnosticMessage(error.code ?? error.message);
      status.textContent = diagnostic ? (error.code ?? error.message) + ": " + diagnostic : error.message;
    }
    finally { writing = false; render(); }
  });
  function render() {
    const locale = language.input.value.trim();
    const rows = files.map(file => {
      const extension = file.name.split(".").at(-1).toLowerCase();
      const kind = extension === "pdf" ? "PDF" : extension === "docx" ? "Word (.docx)" : extension === "csv" ? "CSV" : extension === "md" ? "Markdown" : extension === "txt" ? "Texto" : "Otro";
      const allowedFormat = extension === "md" || extension === "txt" || (extension === "pdf" && allowPdf)
        || (extension === "docx" && allowDocx === true) || (extension === "csv" && allowCsv === true);
      const error = !allowedFormat ? "Formato fuera del alcance"
        : file.size === 0 || file.size > 1048576 ? "Tamaño fuera del límite" : /[\\/:\u0000-\u001f]/.test(file.name) ? "Nombre inválido"
        : files.filter(item => item.name.toLowerCase() === file.name.toLowerCase()).length > 1 ? "Nombre duplicado" : "Elegible";
      return [file.name, kind, file.size, locale || "Indica idioma", error];
    });
    table.replaceChildren(codeTable(["Archivo", "Tipo", "Bytes", "Idioma declarado", "Elegibilidad"], rows, "Selecciona o arrastra archivos."));
    send.disabled = writing || !rows.length || rows.length > 8 || rows.some(row => row[4] !== "Elegible") || !/^[A-Za-z][A-Za-z0-9-]{1,34}$/.test(locale);
    picker.input.disabled = language.input.disabled = writing;
  }
  function select(selected) {
    if (writing) return;
    files = [...selected];
    batch = crypto.randomUUID();
    status.textContent = files.length > 8 ? "Selecciona hasta ocho archivos." : "";
    render();
  }
  picker.input.addEventListener("change", () => select(picker.input.files));
  language.input.addEventListener("input", () => { batch = crypto.randomUUID(); render(); });
  box.addEventListener("dragover", event => event.preventDefault());
  box.addEventListener("drop", event => { event.preventDefault(); select(event.dataTransfer.files); });
  const form = element("div", null, "maintenance-form judgment-form maint-upload-group");
  form.append(picker.group, language.group, table, documentMaintenanceActions(send), status);
  box.append(form);
  render();
  return box;
}

function documentArchivePreview(signal, view = null, refreshFiles = null) {
  const canImport = !!view?.maintenance?.active && typeof refreshFiles === "function";
  const panel = documentMaintenancePanel("Revisar un ZIP", canImport
    ? "La vista previa solo lee el inventario. Elige entradas explícitamente; la incorporación no publica ni concede acceso. Límite: ZIP de 1 MiB, hasta 128 entradas y ocho archivos elegibles de hasta 1 MiB cada uno."
    : "Consulta las rutas y los formatos declarados en el ZIP. La vista previa solo lee el inventario.");
  const form = element("form", null, "judgment-form maintenance-form maint-zip-group");
  const picker = codeField("Archivo ZIP para inspeccionar");
  picker.input.type = "file";
  picker.input.accept = ".zip,application/zip";
  const inspect = element("button", "Ver contenido del ZIP", "secondary");
  inspect.type = "submit";
  const status = element("p", "", "compact maint-status");
  status.setAttribute("role", "status");
  const output = element("div", null, "maint-list");
  let preview = null;
  let readyEntries = [];
  let selectedPaths = new Set();
  let reviewed = null;
  let requestController = null;
  let submitting = false;
  let ambiguous = false;
  let receipt = null;
  let language = null;
  let selection = null;
  let reviewArea = null;
  let receiptArea = null;
  let choose = null;
  let checkboxes = [];

  function resetIntent(message = "", clearSelection = false) {
    if (submitting) return;
    if (clearSelection) selectedPaths.clear();
    reviewed = null;
    ambiguous = false;
    receipt = null;
    reviewArea?.replaceChildren();
    receiptArea?.replaceChildren();
    status.textContent = message;
    updateSelectionControls();
  }

  function mountEntries() {
    checkboxes = [];
    const controls = readyEntries.map(entry => {
      const label = element("label", null, "maint-zip-entry");
      const check = element("input");
      check.type = "checkbox";
      checkboxes.push({ check, path: entry.path });
      check.addEventListener("change", () => {
        if (check.checked) selectedPaths.add(entry.path);
        else selectedPaths.delete(entry.path);
        resetIntent("La selección cambió. Revisa de nuevo antes de confirmar.");
      });
      label.append(check, element("span", `${entry.path} · ${entry.bytes} bytes`));
      return label;
    });
    selection.replaceChildren(element("h4", "Elige los documentos que quieres incorporar"),
      language.group, ...controls, documentMaintenanceActions(choose));
    updateSelectionControls();
  }

  function updateSelectionControls() {
    if (!choose || !language) return;
    const frozen = submitting || ambiguous;
    language.input.disabled = frozen;
    for (const { check, path } of checkboxes) {
      check.checked = selectedPaths.has(path);
      check.disabled = frozen;
    }
    const selected = readyEntries.filter(entry => selectedPaths.has(entry.path));
    const names = selected.map(entry => entry.path.split(/[\\/]/).at(-1).toLowerCase());
    const duplicates = names.some((name, index) => names.indexOf(name) !== index);
    const validLanguage = /^[A-Za-z][A-Za-z0-9-]{1,34}$/.test(language?.input.value.trim() ?? "");
    choose.disabled = frozen || selected.length < 1 || selected.length > 8 || duplicates || !validLanguage || !preview?.sha256;
    choose.title = duplicates ? "Las rutas seleccionadas tienen nombres de archivo duplicados." : "";
  }

  function renderReview() {
    if (!reviewArea || !reviewed) return;
    reviewArea.replaceChildren(element("h4", "Confirma la incorporación"),
      element("p", `${reviewed.paths.length} archivos · idioma ${reviewed.language} · revisión ${reviewed.expectedRevision}.`),
      codeTable(["Ruta en el ZIP", "Archivo resultante", "Bytes"], reviewed.entries.map(entry => [
        entry.path, entry.path.split(/[\\/]/).at(-1), entry.bytes
      ]), "Sin archivos seleccionados."),
      element("p", "La confirmación guardará solo estos documentos, con acceso revocado. La publicación se revisa por separado.", "compact"));
    const send = codeButton(ambiguous ? "Reintentar la misma confirmación" : "Confirmar e incorporar", () => void submitReviewed());
    send.disabled = submitting || state.operating || state.querying;
    const discard = codeButton("Cancelar y descartar", () => {
      if (submitting) {
        requestController?.abort();
        ambiguous = true;
        status.textContent = "Solicitud interrumpida; el resultado puede ser incierto. Reintenta la misma confirmación para consultar el mismo lote, o descarta la selección.";
        renderReview();
      } else {
        const wasAmbiguous = ambiguous;
        resetIntent(wasAmbiguous ? "Se descartó el reintento. Consulta Documentos para comprobar si se guardó el lote."
          : "Selección descartada antes de incorporar.", true);
        inspect.disabled = picker.input.disabled = false;
      }
    });
    reviewArea.append(documentMaintenanceActions(send, discard));
  }

  async function submitReviewed() {
    if (!reviewed || submitting || state.operating || state.querying) return;
    const body = new FormData();
    body.append("archive", reviewed.file);
    body.append("archiveSha256", reviewed.sha256);
    body.append("paths", JSON.stringify(reviewed.paths));
    body.append("language", reviewed.language);
    body.append("batch", reviewed.batch);
    body.append("expectedRevision", String(reviewed.expectedRevision));
    requestController = new AbortController();
    const abortPage = () => requestController?.abort();
    signal.addEventListener("abort", abortPage, { once: true });
    submitting = true;
    ambiguous = false;
    picker.input.disabled = inspect.disabled = true;
    updateSelectionControls();
    renderReview();
    status.textContent = "Incorporando el lote…";
    try {
      const result = await api(documentMaintenanceApi + "/archive-import", {
        method: "POST", body, signal: requestController.signal
      });
      receipt = Array.isArray(result) ? result : result.receipts;
      if (!Array.isArray(receipt)) throw new Error("La respuesta no contiene los comprobantes esperados; conserva esta confirmación para reintentar el mismo lote.");
      status.textContent = "Lote incorporado. Los documentos tienen acceso revocado; no se publicó ningún archivo.";
      receiptArea?.replaceChildren(element("h4", "Comprobante de incorporación"),
        codeTable(["Ruta en el ZIP", "Ruta", "Bytes", "SHA-256", "Idioma", "ID de recurso"], receipt.map(item => [
          item.archivePath, item.path, item.bytes, item.sha256, item.language, item.resourceId
        ]), "El servidor no devolvió elementos."),
        documentMaintenanceLink({}, "Ver documentos incorporados"));
      reviewed = null;
      ambiguous = false;
      selectedPaths.clear();
      reviewArea?.replaceChildren();
      try {
        const current = await api(documentMaintenanceApi, { signal });
        view.maintenance = current.maintenance;
        await refreshFiles();
      } catch { /* The confirmed receipt remains visible even when a refresh is unavailable. */ }
    } catch (error) {
      if (!requestController?.signal.aborted) {
        ambiguous = true;
        status.textContent = "No se confirmó el resultado. Puedes reintentar exactamente el mismo lote (mismo identificador) o descartarlo: " + error.message;
      }
    } finally {
      submitting = false;
      picker.input.disabled = inspect.disabled = ambiguous;
      signal.removeEventListener("abort", abortPage);
      requestController = null;
      updateSelectionControls();
      if (reviewed) renderReview();
    }
  }

  picker.input.addEventListener("change", () => {
    resetIntent("El ZIP cambió. Vuelve a generar la vista previa.", true);
    preview = null;
    readyEntries = [];
    output.replaceChildren();
  });
  form.addEventListener("submit", async event => {
    event.preventDefault();
    const file = picker.input.files[0];
    output.replaceChildren();
    if (!file || !/\.zip$/i.test(file.name) || !file.size || file.size > 1048576) {
      status.textContent = "Selecciona un ZIP de hasta 1 MiB.";
      return;
    }
    inspect.disabled = picker.input.disabled = true;
    status.textContent = "Leyendo el inventario del ZIP…";
    try {
      preview = await api(documentMaintenanceApi + "/archive-preview", {
        method: "POST", headers: { "Content-Type": "application/zip" }, body: file, signal
      });
      if (signal.aborted) return;
      readyEntries = preview.entries.filter(entry => entry.status === "Ready");
      status.textContent = canImport ? `Vista previa lista: ${readyEntries.length} entradas elegibles. No se ha escrito ni publicado nada.`
        : "Vista previa lista. Extrae los documentos elegibles antes de cargarlos.";
      output.replaceChildren(codeTable(["Ruta en el ZIP", "Bytes declarados", "Elegibilidad"], preview.entries.map(entry => {
        const diagnostic = window.documentCsvEvidence?.diagnosticMessage(entry.reason)
          ?? window.documentDocxEvidence?.diagnosticMessage(entry.reason);
        const reason = diagnostic ? entry.reason + ": " + diagnostic : entry.reason;
        return [entry.path, entry.bytes, entry.status === "Ready" ? "Formato admitido" : reason];
      }), "El ZIP no contiene documentos."));
      if (canImport) {
        selectedPaths.clear();
        reviewed = null;
        language = codeField("Idioma del lote, por ejemplo es-MX");
        language.input.maxLength = 35;
        selection = element("div", null, "maint-list");
        reviewArea = element("section", null, "maint-list");
        receiptArea = element("section", null, "maint-list");
        choose = codeButton("Revisar selección", () => {
          const entries = readyEntries.filter(entry => selectedPaths.has(entry.path));
          if (!entries.length || entries.length > 8 || !/^[A-Za-z][A-Za-z0-9-]{1,34}$/.test(language.input.value.trim())) return;
          reviewed = { file, sha256: preview.sha256, paths: entries.map(entry => entry.path), entries,
            language: language.input.value.trim(), batch: crypto.randomUUID(), expectedRevision: view.maintenance.revision };
          renderReview();
          status.textContent = "Revisa los archivos y confirma explícitamente para escribir.";
        });
        language.input.addEventListener("input", () => resetIntent("El idioma cambió. Revisa de nuevo antes de confirmar."));
        output.append(selection, reviewArea, receiptArea);
        mountEntries();
      }
    } catch (error) {
      if (!signal.aborted) status.textContent = error.message;
    } finally {
      inspect.disabled = picker.input.disabled = false;
    }
  });
  form.append(picker.group, documentMaintenanceActions(inspect), status, output);
  panel.append(form);
  return panel;
}

function renderDocumentMaintenanceTabs(area, active) {
  const nav = element("nav", null, "maintenance-subnav");
  nav.setAttribute("aria-label", "Tareas documentales");
  for (const [view, label] of [
    ["lista", "Documentos"], ["incorporar", "Incorporar"], ["publicar", "Publicar"],
    ["acceso", "Acceso"], ["configuracion", "Configuración"], ["historial", "Historial"]
  ]) {
    const link = documentMaintenanceLink(view === "lista" ? {} : { vista: view }, label);
    if (view === active) link.setAttribute("aria-current", "page");
    nav.append(link);
  }
  area.append(nav);
}

function renderDocumentSettings(area, view, signal, management) {
  const { maintenance } = view;
  const settings = documentMaintenancePanel("Configuración de la biblioteca", "Administra el nombre y el estado de la fuente.");
  const output = documentMaintenanceStatus();
  const prepare = documentMaintenanceDraft(view, output, signal);
  const title = codeField("Nombre de la fuente documental", maintenance?.title ?? view.id);
  title.input.maxLength = 120;
  title.input.addEventListener("input", () => output.dispatchEvent(new Event("maintenance-reset")));
  const form = element("div", null, "judgment-form maintenance-form maint-fields");
  if (maintenance) {
    form.append(title.group, documentMaintenanceActions(
      codeButton("Revisar nombre documental", () => void prepare("Title", { title: title.input.value.trim() })),
      codeButton(maintenance.active ? "Preparar retirada documental" : "Preparar reactivación documental",
        () => void prepare(maintenance.active ? "Disable" : "Enable"))));
  } else if (view.canRegister) {
    form.append(title.group, documentMaintenanceActions(codeButton("Preparar registro documental",
      () => void prepare("Register", { title: title.input.value.trim() }))));
  } else {
    form.append(element("p", "El registro requiere una carpeta documental autorizada."));
  }
  settings.append(form, output);
  if (management?.canConfigureIngestionBudget === true)
    renderIngestionBudgetSettings(settings, signal, management);
  area.append(settings);
}

function renderIngestionBudgetSettings(host, signal, management) {
  const panel = documentMaintenancePanel("Presupuesto de ingesta", "Configura el máximo de fragmentos por documento; guardar no publica ni reingiere contenido.");
  const status = documentMaintenanceStatus();
  panel.append(status);
  host.append(panel);
  let view = null;
  let preview = null;
  let generation = 0;
  let busy = false;
  const send = (url, body) => api(url, {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal
  });
  const refresh = async () => {
    status.replaceChildren(element("p", "Consultando presupuesto de esta biblioteca.", "muted compact"));
    try {
      const result = await api("/api/library/ingestion-budget", { signal });
      if (signal.aborted) return;
      view = result;
      if (management) management.ingestionBudget = result;
      preview = null;
      generation++;
      render();
      if (typeof renderLibraryControls === "function") renderLibraryControls();
    } catch (error) {
      if (!signal.aborted) status.replaceChildren(element("p", error.message, "alert"));
    }
  };
  const render = () => {
    if (!view) return;
    const output = documentMaintenanceStatus();
    const configured = view.configured?.maxSegmentsPerDocument ?? 32;
    const published = view.published?.maxSegmentsPerDocument ?? "sin publicación";
    const pending = view.pending?.maxSegmentsPerDocument ?? "ninguno";
    output.append(element("p", `Configurado: ${configured} · Publicado: ${published} · Pendiente: ${pending}`, "compact"));
    output.append(element("p", `${view.maxDocuments} documentos por biblioteca · ${view.maxFileBytes} bytes por original · ${view.maxSegmentBytes} bytes por fragmento · ${view.maxTotalBytes} bytes derivados por documento.`, "muted compact"));
    output.append(element("p", `Límite global: ${view.globalMaxSegments} fragmentos y ${view.globalMaxVectorComponents} componentes vectoriales. El máximo por documento no garantiza que todos quepan en el índice.`, "muted compact"));
    if (view.publishedSpaceDimensions != null)
      output.append(element("p", `Publicación vigente: ${view.publishedSpaceMaxSegments ?? "sin dato"} fragmentos · ${view.publishedSpaceDimensions} dimensiones.`, "muted compact"));
    const number = element("input");
    number.type = "number";
    number.min = "1";
    number.max = "512";
    number.step = "1";
    number.value = String(configured);
    number.setAttribute("aria-label", "Máximo de fragmentos por documento");
    const group = element("label", "Máximo de fragmentos por documento");
    group.append(number);
    const result = documentMaintenanceStatus();
    result.textContent = preview ? "Revisa la vista previa antes de guardar." : "Editar invalida cualquier vista previa anterior.";
    const previewButton = codeButton("Previsualizar presupuesto", () => void prepare());
    const cancelButton = codeButton("Descartar vista previa", () => invalidatePreview());
    const applyButton = codeButton("Guardar configuración", () => void apply());
    const buttons = documentMaintenanceActions(previewButton, cancelButton, applyButton);
    const syncButtons = () => {
      previewButton.disabled = busy || signal.aborted;
      cancelButton.disabled = busy || !preview;
      applyButton.disabled = busy || !preview || preview.generation !== generation || number.value !== preview.value;
      cancelButton.hidden = !preview;
      applyButton.hidden = !preview;
    };
    const currentChange = () => ({
      expectedRevision: view.revision,
      operationId: crypto.randomUUID(),
      maxSegmentsPerDocument: Number(number.value)
    });
    const prepare = async () => {
      if (busy || signal.aborted) return;
      const value = number.value;
      if (!/^([1-9]|[1-9][0-9]|[1-4][0-9]{2}|5[0-1][0-2])$/.test(value) || Number(value) > 512) {
        preview = null;
        result.replaceChildren(element("p", "Indica un entero entre 1 y 512.", "alert"));
        syncButtons();
        return;
      }
      const requestGeneration = generation;
      const change = currentChange();
      busy = true;
      syncButtons();
      result.textContent = "Preparando una vista previa ligada a la revisión actual.";
      try {
        const next = await send("/api/library/ingestion-budget/preview", { change });
        if (signal.aborted || requestGeneration !== generation || value !== number.value) return;
        preview = { ...next, change, generation: requestGeneration, value };
        result.replaceChildren(element("h4", "Vista previa del presupuesto"),
          element("p", `Revisión ${next.revision}: ${next.current.maxSegmentsPerDocument} → ${next.proposed.maxSegmentsPerDocument}.`, "compact"),
          element("p", next.requiresReingestion ? "El siguiente diff y una sincronización explícita tendrán que reingestar; esta publicación no cambia al guardar." : "No requiere reingesta para esta configuración." , "compact"),
          ...(next.warnings ?? []).map(warning => element("p", warning, "muted compact")));
      } catch (error) {
        if (!signal.aborted && requestGeneration === generation) {
          preview = null;
          result.replaceChildren(element("p", error.message, "alert"));
        }
      } finally { busy = false; syncButtons(); }
    };
    const invalidatePreview = () => {
      generation++;
      preview = null;
      result.textContent = "La vista previa quedó invalidada; vuelve a previsualizar antes de guardar.";
      syncButtons();
    };
    const apply = async () => {
      const approved = preview;
      if (busy || !approved || approved.generation !== generation || approved.value !== number.value || signal.aborted) return;
      busy = true;
      syncButtons();
      result.textContent = "Guardando la configuración; no se publicará ni reingestará contenido.";
      try {
        const response = await send("/api/library/ingestion-budget/apply", { change: approved.change, previewId: approved.id });
        if (signal.aborted || preview !== approved || generation !== approved.generation) return;
        view = response.current;
        if (management) management.ingestionBudget = response.current;
        preview = null;
        generation++;
        render();
        if (typeof renderLibraryControls === "function") renderLibraryControls();
        const notice = element("p", response.replayed ? "Se reconoció el guardado anterior; no se aplicó dos veces." : "Configuración guardada. La publicación vigente no cambió; usa un diff y sincronización explícitos para reingestar.", "compact");
        if (status.firstElementChild) status.firstElementChild.prepend(notice);
        else status.append(notice);
      } catch (error) {
        if (!signal.aborted && preview === approved) {
          preview = null;
          generation++;
          result.replaceChildren(element("p", error.message, "alert"), element("p", "La vista previa se descartó. Consulta el estado y genera una nueva antes de aplicar.", "muted compact"));
          await refresh();
          if (!signal.aborted) {
            const note = element("p", "El estado del presupuesto se volvió a consultar; genera una vista previa nueva antes de guardar.", "muted compact");
            if (status.firstElementChild) status.firstElementChild.prepend(note);
            else status.append(note);
          }
        }
      } finally { busy = false; syncButtons(); }
    };
    number.addEventListener("input", invalidatePreview);
    output.append(group, buttons, result);
    status.replaceChildren(output);
    syncButtons();
  };
  void refresh();
}

function renderDocumentList(area, view, management, info, params, signal) {
  const { maintenance } = view;
  const published = new Map((management.documents ?? []).map(row => [row.document.resourceId, row]));
  const known = Object.values(maintenance.documents).sort((a, b) => a.path.localeCompare(b.path));
  const accessLabel = doc => {
    const current = published.get(doc.resourceId);
    return doc.retired ? "Retirado" : !maintenance.active ? "Fuente retirada"
      : current?.document.path !== doc.path ? "Pendiente de publicar" : current.allowed ? "Acceso activo" : "Acceso revocado";
  };
  const chosen = known.find(doc => doc.resourceId === params.get("doc"));
  if (!chosen) {
    const list = documentMaintenancePanel("Documentos de la biblioteca", "Abre un documento para revisar su ficha o modificar su estado.");
    list.classList.add("maint-list");
    list.append(codeTable(["Documento", "Ruta vigente", "Estado"], known.map(doc => [
      documentMaintenanceLink({ doc: doc.resourceId }, doc.presentation?.title || doc.path), doc.path, accessLabel(doc)
    ]), "No hay documentos incorporados."));
    if (params.has("doc")) list.append(element("p", "Ese documento no figura en esta biblioteca.", "alert"));
    area.append(list);
    return;
  }
  const back = documentMaintenanceLink({}, "Volver a documentos");
  const detail = documentMaintenancePanel(chosen.presentation?.title || chosen.path);
  const current = published.get(chosen.resourceId);
  detail.append(badge(accessLabel(chosen), accessLabel(chosen) === "Acceso activo" ? "good" : "warning"),
    element("p", chosen.path, "compact"),
    element("p", current?.document.path === chosen.path ? "Versión " + current.document.versionId.slice(0, 12) : null, "muted compact"));
  const canMove = maintenance.active && !chosen.retired;
  const selected = params.get("vista") ?? "metadatos";
  const nav = element("nav", null, "maintenance-subnav");
  nav.setAttribute("aria-label", "Tareas del documento");
  const views = [["metadatos", "Metadatos"], ["estado", "Estado y acceso"]];
  if (canMove) views.push(["mover", "Mover"]);
  const active = views.some(([key]) => key === selected) ? selected : "metadatos";
  for (const [key, label] of views) {
    const link = documentMaintenanceLink({ doc: chosen.resourceId, ...(key === "metadatos" ? {} : { vista: key }) }, label);
    if (key === active) link.setAttribute("aria-current", "page");
    nav.append(link);
  }
  area.append(back, detail, nav);
  if (active === "metadatos") {
    const metadata = documentMaintenancePanel("Metadatos");
    const editResult = documentMaintenanceStatus();
    const metadataForm = documentMetadata(chosen, documentMaintenanceDraft(view, editResult, signal));
    metadataForm.addEventListener("input", () => editResult.dispatchEvent(new Event("maintenance-reset")));
    metadata.append(metadataForm, editResult);
    area.append(metadata);
    return;
  }
  if (active === "mover") {
    renderDocumentFilePicker(area, view, signal, chosen);
    return;
  }
  const lifecycle = documentMaintenancePanel("Estado y acceso");
  const result = documentMaintenanceStatus();
  const prepare = documentMaintenanceDraft(view, result, signal);
  const actions = documentMaintenanceActions();
  actions.append(codeButton(chosen.retired ? "Preparar reactivación de documento" : "Preparar retirada de documento",
    () => void prepare(chosen.retired ? "Restore" : "Retire", { resourceId: chosen.resourceId })));
  if (maintenance.active && !chosen.retired && current?.document.path === chosen.path
      && (!current.exclusion || current.exclusion === "Revoked")) {
    const action = codeButton(current.allowed ? "Revocar acceso" : "Restaurar acceso",
      () => void changeLibraryAccess(info.publishedId, current));
    action.setAttribute("aria-label", action.textContent + " a " + chosen.path);
    action.disabled = state.operating || state.querying;
    actions.append(action);
  }
  lifecycle.append(actions, result);
  area.append(lifecycle);
}

function renderDocumentFilePicker(area, view, signal, chosen, management) {
  const { maintenance } = view;
  const files = documentMaintenancePanel(chosen ? "Mover documento" : "Incorporar desde la carpeta",
    chosen ? "Selecciona la nueva ruta de este mismo documento." : "Lee la carpeta autorizada y elige qué archivo incorporar.");
  const options = element("div", null, "judgment-form maintenance-form");
  const result = documentMaintenanceStatus();
  const prepare = documentMaintenanceDraft(view, result, signal);
  const localeByPath = new Map();
  async function refreshFiles(uploaded = []) {
    for (const item of uploaded) localeByPath.set(item.path, item.language);
    result.dispatchEvent(new Event("maintenance-reset"));
    read.disabled = true;
    options.textContent = "Leyendo archivos disponibles…";
    try {
      const candidates = await api(documentMaintenanceApi + "/files", { signal });
      if (signal.aborted) return;
      const registered = new Map(Object.entries(view.maintenance.knownPaths).map(([path, id]) => [path.toLowerCase(), id]));
      const available = candidates.filter(item => {
        const id = registered.get(item.path.toLowerCase());
        return !id || (chosen && id === chosen.resourceId && item.path !== chosen.path);
      });
      if (!available.length) {
        options.textContent = "No hay rutas disponibles para esta operación.";
        return;
      }
      const choices = evaluationPicker(chosen ? "Destino del movimiento" : "Archivo de la carpeta autorizada", "Selecciona una ruta");
      for (const item of available) choices.select.append(option(item.path, item.path));
      const action = codeButton(chosen ? "Preparar movimiento a esta ruta" : "Preparar incorporación", () => {
        const path = choices.select.value;
        if (chosen) void prepare("Move", { resourceId: chosen.resourceId, path });
        else {
          const language = localeByPath.get(path);
          void prepare("Add", { path, presentation: language ? { language } : null });
        }
      });
      action.disabled = true;
      choices.select.addEventListener("change", () => {
        action.disabled = !choices.select.value;
        result.dispatchEvent(new Event("maintenance-reset"));
      });
      options.replaceChildren(choices.group, documentMaintenanceActions(action));
    } catch (error) {
      if (!signal.aborted) options.textContent = error.message;
    } finally { read.disabled = false; }
  }
  const read = codeButton("Leer archivos disponibles", () => void refreshFiles());
  files.append(documentMaintenanceActions(read), options, result);
  if (management?.canUpload) area.append(documentUploads(management.canUploadPdf, refreshFiles, management.canUploadDocx === true,
    management.canUploadCsv === true), documentArchivePreview(signal, maintenance.active ? view : null, maintenance.active ? refreshFiles : null));
  area.append(files);
}

function renderDocumentPublication(area, view, info, signal, management) {
  const panel = documentMaintenancePanel("Publicación de la biblioteca", "Revisa las diferencias antes de publicar.");
  const output = documentMaintenanceStatus();
  const ingestionBudget = management?.ingestionBudget;
  if (ingestionBudget?.requiresReingestion)
    panel.append(badge("Reingesta pendiente", "warning"), element("p", `Configurado ${ingestionBudget.configured.maxSegmentsPerDocument}, publicado ${ingestionBudget.published?.maxSegmentsPerDocument ?? "sin perfil"}. La publicación vigente se conserva hasta que generes un nuevo diff y sincronices; aun sin cambios de archivos, la reingesta requiere una vista previa explícita.`, "compact"));
  const structuredAvailable = management?.canStructuredPdf === true;
  const productToggle = element("input");productToggle.type = "checkbox";productToggle.checked = false;
  productToggle.disabled = management?.canPdfFigures !== true;
  const productLabel = element("label",null,"check-label maintenance-product-cards");
  productLabel.append(productToggle,document.createTextNode(" Preparar fichas e ilustraciones de productos"));
  const structuredToggle = element("input");
  structuredToggle.type = "checkbox";
  structuredToggle.checked = false;
  structuredToggle.disabled = !structuredAvailable;
  const structuredLabel = element("label", null, "check-label maintenance-structured-pdf");
  structuredLabel.append(structuredToggle, document.createTextNode(" Conservar bloques del PDF"));
  const structuredNote = element("p", structuredAvailable
    ? "Opcional para PDFs nuevos o modificados; no reextrae documentos vigentes. El extractor actual conserva los elementos como bloques genéricos; no identifica encabezados ni listas automáticamente."
    : "No disponible: esta instancia no tiene un extractor PDF configurado. La publicación seguirá el modo habitual.", "muted compact");
  let previewRequest = null;
  let previewGeneration = 0;
  let previewBusy = false;
  let applyBusy = false;
  let selectedPreview = null;
  signal.addEventListener("abort", () => {
    previewRequest?.abort();
    documentPublication?.abort();
  }, { once: true });
  if (info?.pendingId) panel.append(element("p", info.completed + " completados · " + info.remaining + " pendientes.", "compact"));
  if (info?.blocked) panel.append(element("p", info.blocked, "alert"));
  if (!view.maintenance) {
    panel.append(element("p", "Registra la fuente para revisar la publicación."),
      documentMaintenanceLink({ vista: "configuracion" }, "Abrir configuración"));
  } else if (!view.maintenance.active) {
    panel.append(element("p", "Reactiva la fuente desde Configuración para publicar."));
  } else {
    const review = codeButton("Previsualizar publicación", async () => {
      if (previewBusy || applyBusy || signal.aborted) return;
      const structuredPdf = structuredToggle.checked === true;
      const invalidatedPdfTokens = documentPdfPreviewView?.getTokenCount() ?? 0;
      documentPdfPreviewView?.dispose();
      documentPdfPreviewView = null;
      const generation = ++previewGeneration;
      previewRequest?.abort();
      previewRequest = new AbortController();
      previewBusy = true;
      selectedPreview = null;
      review.disabled = true;
      output.replaceChildren(element("p", invalidatedPdfTokens
        ? `Comparando con la publicación vigente. Las ${invalidatedPdfTokens} vistas PDF del diff anterior quedan invalidadas.`
        : "Comparando con la publicación vigente."));
      try {
        const query = new URLSearchParams({ structuredPdf: structuredPdf ? "true" : "false" });
        const preview = await api(documentMaintenanceApi + "/refresh?" + query, { signal: previewRequest.signal });
        if (signal.aborted || generation !== previewGeneration || structuredToggle.checked !== structuredPdf) return;
        selectedPreview = { id: preview.id, structuredPdf };
        output.replaceChildren(element("h4", "Cambios de la próxima publicación"),
          element("p", structuredPdf
            ? "Vista previa con conservación estructurada solicitada para PDFs nuevos o modificados."
            : "Vista previa con extracción habitual; la estructura opcional está desactivada.", "compact"),
          codeTable(["Ruta", "Cambio"], preview.changes.map(change => [change.path, change.kind]), "Sin cambios de documentos."));
        if (ingestionBudget?.requiresReingestion && preview.changes.length === 0)
          output.append(element("p", "No cambiaron los archivos, pero el perfil de ingesta pendiente exige recalcular y publicar el corpus completo.", "compact"));
        if (preview.unregistered.length) output.append(element("p", "Rutas pendientes de incorporación: " + preview.unregistered.join(", ") + "."));
        let applyButton;
        let pdfView;
        pdfView = window.documentPdfPreview?.create({
          container: output,
          refreshId: preview.id,
          structuredPdf,
          candidates: preview.pdfPreviewCandidates,
          candidateListAvailable: Array.isArray(preview.pdfPreviewCandidates),
          signal,
          request: (body, requestSignal) => api(documentMaintenanceApi + "/refresh/pdf-preview", {
            method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body), signal: requestSignal
          }),
          onStateChange: status => {
            if (applyButton) applyButton.disabled = status.busy || status.blocked || status.modeMismatch || applyBusy || signal.aborted;
          }
        }) ?? null;
        documentPdfPreviewView = pdfView;
        if (invalidatedPdfTokens) output.append(element("p", `Las vistas abiertas en el diff anterior no se reutilizarán. Vistas PDF abiertas en este diff: 0.`, "muted compact"));
        const stop = codeButton("Interrumpir solicitud de publicación", () => documentPublication?.abort());
        stop.hidden = true;
        applyButton = codeButton("Aplicar cambios de esta vista previa", async () => {
          if (documentPublication || state.operating || state.querying || applyBusy
            || pdfView?.isBusy() || pdfView?.isBlocked() || pdfView?.isModeBlocked()
            || selectedPreview?.id !== preview.id || selectedPreview.structuredPdf !== structuredToggle.checked) return;
          const pdfPreviewTokens = pdfView?.getTokens() ?? [];
          pdfView?.abortRequests();
          pdfView?.dispose();
          if (documentPdfPreviewView === pdfView) documentPdfPreviewView = null;
          const publication = new AbortController();
          documentPublication = publication;
          applyBusy = true;
          selectedPreview = null;
          structuredToggle.disabled = true;
          const prepareProductCards = productToggle.checked === true;productToggle.disabled = true;
          review.disabled = true;
          output.replaceChildren(element("p", "Solicitud enviada. Esta vista previa no se reutilizará; si la respuesta se interrumpe, consulta el estado antes de volver a previsualizar.", "compact"),
            documentMaintenanceActions(stop));
          stop.hidden = false;
          applyButton.disabled = true;
          try {
            await operateLibrary(feedback => syncLibrary(feedback, preview.id, publication.signal, structuredPdf, pdfPreviewTokens, prepareProductCards), result => {
              const message=result.outcome === "Published" ? "Publicación guardada." : result.library.blocked ?? "La publicación ya está al día.";
              const items=result.pdfPreparation;
              return message+(!items?"":" Ilustraciones: "+items.filter(i=>i.state==="Complete").length+" preparadas; "+items.filter(i=>i.state==="AccessRevoked").length+" pendientes por acceso; "+items.filter(i=>i.state==="Failed").length+" fallidas.");
            });
          } finally {
            documentPublication = null;
            applyBusy = false;
            stop.hidden = true;
            structuredToggle.disabled = !structuredAvailable || signal.aborted;
            productToggle.disabled = management?.canPdfFigures !== true || signal.aborted;
            review.disabled = signal.aborted;
            if (!signal.aborted) output.replaceChildren(element("p", "Intento finalizado. Consulta el estado y genera una nueva vista previa antes de cualquier otro intento.", "compact"));
          }
        });
        applyButton.className = "";
        applyButton.disabled = pdfView?.isBusy() === true || pdfView?.isBlocked() === true || pdfView?.isModeBlocked() === true;
        output.append(documentMaintenanceActions(applyButton, stop));
      } catch (error) {
        if (!signal.aborted && generation === previewGeneration) {
          output.replaceChildren(element("p", error.message));
          if (invalidatedPdfTokens) output.append(element("p", `El diff anterior y sus ${invalidatedPdfTokens} tokens de PDF quedaron invalidados.`, "muted compact"));
        }
      } finally {
        if (generation === previewGeneration) {
          previewBusy = false;
          review.disabled = signal.aborted || applyBusy;
        }
      }
    });
    structuredToggle.addEventListener("change", () => {
      const invalidatedPdfTokens = documentPdfPreviewView?.getTokenCount() ?? 0;
      documentPdfPreviewView?.dispose();
      documentPdfPreviewView = null;
      ++previewGeneration;
      previewRequest?.abort();
      previewRequest = null;
      previewBusy = false;
      selectedPreview = null;
      if (!applyBusy) review.disabled = signal.aborted;
      output.replaceChildren(element("p", invalidatedPdfTokens
        ? `La opción cambió. El diff anterior y sus ${invalidatedPdfTokens} tokens PDF quedaron invalidados; previsualiza de nuevo para continuar.`
        : "La opción cambió. La vista previa anterior se descartó; previsualiza de nuevo para continuar.", "compact"));
    });
    output.textContent = "Selecciona el modo opcional y previsualiza antes de publicar.";
    panel.append(structuredLabel, structuredNote, productLabel,
      element("p","Opcional. Admite fichas declaradas y títulos con regiones separadas. Si la asociación es dudosa, no elige una imagen. Los documentos sin acceso quedan pendientes.","muted compact"),documentMaintenanceActions(review), output);
  }
  area.append(panel);
}
function renderDocumentHistory(area, maintenance, params) {
  const panel = documentMaintenancePanel("Historial documental", "Consulta las configuraciones guardadas y los documentos que cambiaron.");
  const labels = { Register: "Registro", Title: "Cambio de nombre", Add: "Incorporación", Move: "Movimiento",
    Edit: "Metadatos", Retire: "Retirada de documento", Restore: "Reactivación de documento", Disable: "Retirada de fuente", Enable: "Reactivación de fuente" };
  panel.append(codeTable(["Configuración", "Fecha", "Acción", "Documento"],
    [...maintenance.history].reverse().map(event => [documentMaintenanceLink({ docrev: event.revision }, `Configuración ${event.revision}`),
      date(event.atUtc), labels[event.action] ?? event.action, event.document?.path]), "Sin cambios registrados."));
  const pinned = maintenance.history.find(event => String(event.revision) === params.get("docrev"));
  if (pinned) panel.append(element("h4", `Configuración documental histórica ${pinned.revision}`),
    element("p", `${pinned.title} · ${pinned.active ? "Activa" : "Retirada"}`),
    ...(pinned.document ? [element("p", pinned.document.path), documentPresentationList(pinned.document.presentation)] : []),
    ...(pinned.archive ? [element("p", "Ruta dentro del ZIP: " + pinned.archive.archivePath),
      element("p", "Huella del ZIP: " + pinned.archive.archiveSha256, "compact"),
      element("p", "Huella del documento: " + pinned.archive.contentSha256, "compact")] : []));
  area.append(panel);
}

async function loadDocumentMaintenance(params = navigationRoute().params) {
  clearDocumentMaintenance();
  const area = byId("document-maintenance");
  const management = state.workspace?.management;
  area.hidden = false;
  if (management?.snapshotFixture) {
    const nav = element("nav", null, "maintenance-subnav");
    nav.setAttribute("aria-label", "Tareas documentales");
    const snapshots = documentMaintenanceLink({}, "Snapshots");
    const access = documentMaintenanceLink({ vista: "acceso" }, "Acceso");
    (params.get("vista") === "acceso" ? access : snapshots).setAttribute("aria-current", "page");
    nav.append(snapshots, access);
    area.replaceChildren(nav);
    return;
  }
  if (!management) {
    area.replaceChildren(element("h2", "Mantenimiento documental"),
      element("p", state.workspace ? "Esta instancia no administra una biblioteca documental." : "Cargando la biblioteca…"));
    return;
  }
  const controller = new AbortController();
  documentMaintenancePage = controller;
  const { signal } = controller;
  area.replaceChildren(element("h2", "Mantenimiento documental"), element("p", "Cargando la configuración…", "muted"));
  try {
    const view = await api(documentMaintenanceApi, { signal });
    if (signal.aborted) return;
    const { maintenance } = view;
    const info = state.workspace.library;
    const selected = params.has("doc") ? "lista" : params.has("docrev") ? "historial" : params.get("vista") ?? "lista";
    const heading = element("div", null, "maintenance-heading maint-source-summary");
    heading.append(element("h2", maintenance?.title ?? view.id),
      badge(!maintenance ? "Registro pendiente" : maintenance.active ? "Fuente activa" : "Fuente retirada",
        maintenance?.active ? "good" : "warning"));
    area.replaceChildren(heading);
    renderDocumentMaintenanceTabs(area, selected);
    if (selected === "acceso") return;
    if (selected === "configuracion") renderDocumentSettings(area, view, signal, management);
    else if (selected === "publicar") renderDocumentPublication(area, view, info, signal, management);
    else if (selected === "historial" && maintenance) renderDocumentHistory(area, maintenance, params);
    else if (selected === "incorporar" && maintenance?.active) renderDocumentFilePicker(area, view, signal, null, management);
    else if (selected === "incorporar" && management.canUpload && !maintenance) {
      area.append(documentMaintenanceLink({ vista: "configuracion" }, "Registrar la fuente para incorporar documentos"), documentArchivePreview(signal));
    } else if (maintenance) {
      if (selected === "incorporar") area.append(element("p", "Reactiva la fuente desde Configuración para incorporar documentos."));
      else renderDocumentList(area, view, management, info, params, signal);
    } else {
      const status = documentMaintenancePanel("Documentos de la publicación vigente", "Registra la fuente para administrar los documentos.");
      status.append(documentMaintenanceLink({ vista: "configuracion" }, "Abrir configuración"),
        codeTable(["Ruta", "Acceso"], (management.documents ?? []).map(row => [
          row.document.path, row.allowed ? "Acceso activo" : "Acceso revocado"
        ]), "Aún no hay documentos publicados."));
      area.append(status);
    }
  } catch (error) {
    if (!signal.aborted) area.replaceChildren(element("h2", "Mantenimiento documental"), element("p", error.message, "alert"));
  }
}
