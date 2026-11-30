"use strict";

(() => {
  let active = null;
  let nextGeneration = 0;

  function node(tag, text, className) {
    const item = document.createElement(tag);
    if (text !== undefined && text !== null) item.textContent = String(text);
    if (className) item.className = className;
    return item;
  }

  function button(id, label, action, disabled = false) {
    const item = node("button", label, "secondary");
    item.type = "button";
    item.id = id;
    item.disabled = disabled;
    item.addEventListener("click", action);
    return item;
  }

  function addField(parent, labelText, value, className = "compact") {
    const row = node("p", null, className);
    const label = node("strong", labelText + ": ");
    row.append(label, node("span", value === null || value === undefined || value === "" ? "No declarado" : value));
    parent.append(row);
    return row;
  }

  function apiError(error) {
    return error && typeof error.message === "string" ? error.message : "No se pudo confirmar la operación.";
  }

  function render(host, context) {
    clear();
    if (!host || !context || !context.signal || context.signal.aborted) return false;
    const generation = ++nextGeneration;
    const session = { generation, host, context, controllers: new Set(), busy: false, uncertain: false,
      catalog: null, selectedPlanId: null, selectedReportId: null, selectedPartition: null,
      partitionPreview: true, catalogLoading: false, rendered: true };
    active = session;
    context.signal.addEventListener("abort", () => dispose(session), { once: true });

    const panel = node("section", null, "panel code-abl-synthesis");
    panel.id = "code-abl-synthesis-panel";
    const heading = node("h2", "Síntesis generativa de propuestas ABL");
    const warning = node("p", "La salida del generador es una propuesta técnica, no una regla aprobada ni evidencia de comportamiento ejecutado. La generación no prepara, ejecuta ni acepta hipótesis automáticamente.", "badge warning");
    const status = node("p", "Consultando contexto fijado.", "compact");
    status.id = "code-abl-synthesis-status";
    status.setAttribute("role", "status");
    status.setAttribute("aria-live", "polite");
    const toolbar = node("div", null, "code-abl-synthesis-toolbar");
    const back = button("code-abl-synthesis-back", "Volver a exploración", () => context.onBack?.());
    const refresh = button("code-abl-synthesis-refresh", "Actualizar contexto", () => void loadCatalog(session));
    const viewToggle = button("code-abl-synthesis-view-toggle", "Usar contexto completo (vista clásica)", () => {
      if (!live(session) || session.busy || session.catalogLoading) return;
      session.partitionPreview = !session.partitionPreview;
      viewToggle.disabled = true;
      void loadCatalog(session);
    });
    toolbar.append(back, refresh, viewToggle);
    const body = node("div", null, "code-abl-synthesis-body");
    body.id = "code-abl-synthesis-body";
    const citationLimit = node("p", "Las citas se vinculan a los aspectos. Concepto, resumen y alias son propuestas con soporte agregado del candidato, no verificación semántica independiente por campo.", "compact");
    panel.append(heading, warning, citationLimit, status, toolbar, body);
    host.replaceChildren(panel);
    session.status = status;
    session.body = body;
    session.refreshButton = refresh;
    session.viewToggle = viewToggle;
    void loadCatalog(session);
    return true;
  }

  function dispose(session) {
    if (!session || !session.rendered) return;
    session.rendered = false;
    for (const controller of session.controllers) controller.abort();
    session.controllers.clear();
    if (active === session) active = null;
  }

  function clear() {
    if (active) dispose(active);
    active = null;
  }

  function live(session, token) {
    return active === session && session.rendered && !session.context.signal.aborted
      && (!token || token === session.generation);
  }

  async function request(session, url, options = {}) {
    const controller = new AbortController();
    session.controllers.add(controller);
    session.context.signal.addEventListener("abort", () => controller.abort(), { once: true });
    try { return await api(url, { ...options, signal: controller.signal }); }
    finally { session.controllers.delete(controller); }
  }

  function base(session) {
    return session.context.basePath + "/revisions/" + encodeURIComponent(session.context.snapshotId)
      + "/exploration/" + encodeURIComponent(session.context.exploreResultId) + "/abl-synthesis";
  }

  function contextQuery(session) {
    const query = new URLSearchParams({ generation: String(session.context.generation),
      ruleCandidateReportId: session.context.ruleCandidateReportId });
    if (session.partitionPreview) query.set("partitionPreview", "true");
    if (session.context.memberAssignmentMapId) query.set("memberAssignmentMapId", session.context.memberAssignmentMapId);
    return query;
  }

  async function loadCatalog(session) {
    if (!live(session) || session.busy || session.catalogLoading) return;
    session.catalogLoading = true;
    const token = session.generation;
    session.catalog = null;
    session.selectedPlanId = null;
    session.selectedReportId = null;
    session.selectedProtocol = null;
    session.selectedPartition = null;
    session.plan = null;
    session.report = null;
    session.body.replaceChildren();
    session.status.textContent = "Verificando revisión, perfil, reporte y citas físicas.";
    session.refreshButton.disabled = true;
    try {
      const catalog = await request(session, base(session) + "?" + contextQuery(session));
      if (!live(session, token)) return;
      if (!catalog || catalog.snapshotId !== session.context.snapshotId
        || catalog.generation !== session.context.generation
        || !Array.isArray(catalog.compatibleProtocols) || !Array.isArray(catalog.plans))
        throw new Error("El contexto devuelto no coincide con la revisión y generación fijadas.");
      if (catalog.partitionPreview === true && catalog.partitionManifest
        && (catalog.partitionManifest.exploreResultId !== session.context.exploreResultId
          || catalog.partitionManifest.ruleCandidateReportId !== session.context.ruleCandidateReportId
          || catalog.partitionManifest.snapshotId !== session.context.snapshotId
          || catalog.partitionManifest.generation !== session.context.generation
          || !Array.isArray(catalog.partitionManifest.candidates)))
        throw new Error("El manifiesto de particiones no coincide con el recorrido, reporte o generación fijados.");
      session.catalog = catalog;
      session.uncertain = false;
      renderCatalog(session, catalog);
      session.status.textContent = catalog.blockReason || (catalog.canPrepare === true
        ? "Contexto consultado. Selecciona explícitamente un protocolo y una variante compatibles antes de preparar un plan."
        : "Consulta de solo lectura; el servidor no habilita una nueva generación en este alcance.");
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.catalog = null;
      session.body.replaceChildren(node("p", apiError(error), "alert"));
      session.status.textContent = "No se confirmó el contexto; las acciones de escritura siguen bloqueadas.";
    } finally {
      if (live(session, token)) {
        session.catalogLoading = false;
        session.refreshButton.disabled = false;
        session.viewToggle.disabled = false;
        session.viewToggle.textContent = session.partitionPreview
          ? "Usar contexto completo (vista clásica)"
          : "Volver a vista por particiones";
      }
    }
  }

  function renderCatalog(session, catalog) {
    const body = session.body;
    const meta = node("section", null, "code-abl-synthesis-card");
    meta.append(node("h3", "Alcance fijado"));
    addField(meta, "Snapshot", catalog.snapshotId);
    addField(meta, "Perfil de análisis", catalog.profileId);
    addField(meta, "Generación", catalog.generation);
    addField(meta, "Reporte determinista", session.context.ruleCandidateReportId);
    addField(meta, "Estado de vigencia", catalog.current === true && catalog.analysisCurrent === true ? "Actual" : "Histórico o no confirmado");
    addField(meta, "Solo lectura", catalog.readOnly === true ? "Sí" : "No");
    const generator = catalog.generator;
    meta.append(node("h3", "Perfil local configurado"));
    if (!generator || generator.enabled !== true || !generator.identity) {
      meta.append(node("p", generator?.reason || "Generación deshabilitada: no hay un perfil local explícito --code-generator.", "badge warning"));
    } else {
      const identity = generator.identity;
      addField(meta, "Proveedor", identity.provider);
      addField(meta, "Modelo", identity.model);
      addField(meta, "Revisión del modelo", identity.modelRevision);
      addField(meta, "Huella del modelo", identity.modelFingerprint);
      addField(meta, "Backend", identity.backend);
      addField(meta, "Huella de configuración", identity.configurationSha256);
      addField(meta, "Huella del prompt", identity.promptSha256);
      addField(meta, "Versión del sistema", identity.systemVersion);
      addField(meta, "Versión de instrucciones", identity.promptVersion);
      addField(meta, "Versión de esquema", identity.schemaVersion);
    }
    if (catalog.context) {
      addField(meta, "Huella del contexto", catalog.context.inputSha256);
      addField(meta, "Contexto UTF-8", catalog.context.contextUtf8Bytes);
      addField(meta, "Citas físicas verificadas", catalog.context.citations?.length ?? 0);
      addField(meta, "Presupuesto", JSON.stringify(catalog.context.limits ?? {}));
      if (Array.isArray(catalog.context.warnings) && catalog.context.warnings.length)
        meta.append(listBlock("Advertencias del contexto", catalog.context.warnings));
    }
    body.append(meta);

    renderProtocolPicker(session, catalog);
    renderPartitionManifest(session, catalog.partitionManifest);
    renderContext(session, catalog.context);
    renderPlans(session, catalog.plans);
  }

  function renderProtocolPicker(session, catalog) {
    const card = node("section", null, "code-abl-synthesis-card");
    card.append(node("h3", "Protocolo y variante preregistrados"),
      node("p", "No se crea ni modifica un protocolo aquí. Registra y congela la referencia antes de generar; un protocolo añadido retrospectivamente no convierte una salida previa en evaluación ciega.", "compact muted"));
    const picker = document.createElement("select");
    picker.id = "code-abl-synthesis-variant";
    picker.setAttribute("aria-label", "Protocolo y variante compatibles");
    const placeholder = document.createElement("option");
    placeholder.value = "";
    placeholder.textContent = "Selecciona un protocolo y una variante";
    picker.append(placeholder);
    const compatible = [];
    for (const protocol of catalog.compatibleProtocols) {
      if (!protocol || typeof protocol.protocolId !== "string" || !Array.isArray(protocol.variants)) continue;
      for (const variant of protocol.variants) {
        if (!variant || variant.compatible !== true || typeof variant.variantKey !== "string") continue;
        const value = JSON.stringify({ protocolId: protocol.protocolId, variantKey: variant.variantKey });
        const option = document.createElement("option");
        option.value = value;
        option.textContent = `${protocol.protocolId} · ${variant.variantKey} · registrada ${protocol.registeredRevision ?? "?"}`;
        picker.append(option);
        compatible.push(value);
      }
    }
    picker.addEventListener("change", () => {
      session.selectedProtocol = null;
      if (picker.value) {
        try { session.selectedProtocol = JSON.parse(picker.value); } catch { session.selectedProtocol = null; }
      }
      if (session.prepareButton) session.prepareButton.disabled = !canPrepare(session);
    });
    const prepare = button("code-abl-synthesis-prepare", "Preparar plan (sin generar)", () => void preparePlan(session), true);
    session.prepareButton = prepare;
    card.append(picker);
    if (catalog.partitionPreview !== true) card.append(prepare);
    if (!compatible.length) card.append(node("p", "No hay una variante vigente compatible con el sistema, prompt y revisión del modelo configurados. Revisa el protocolo antes de iniciar una generación.", "badge warning"));
    if (catalog.blockReason) card.append(node("p", catalog.blockReason, "badge warning"));
    session.body.append(card);
  }

  function canPrepare(session) {
    const catalog = session.catalog;
    return live(session) && !session.busy && !session.uncertain && !!catalog
      && catalog.canPrepare === true && catalog.current === true && catalog.analysisCurrent === true
      && catalog.readOnly !== true && catalog.generator?.enabled === true
      && catalog.context?.inputSha256 && (catalog.context.citations?.length ?? 0) > 0
      && !!session.selectedProtocol;
  }

  function selectedPartitionEntry(session) {
    const manifest = session.catalog?.partitionManifest;
    if (!manifest || typeof session.selectedPartition !== "string" || !Array.isArray(manifest.candidates)) return null;
    return manifest.candidates.find(entry => entry && entry.partitionId === session.selectedPartition) ?? null;
  }

  function canPreparePartition(session) {
    const entry = selectedPartitionEntry(session);
    return live(session) && !session.busy && !session.uncertain && !!session.catalog
      && session.catalog.partitionPreview === true && session.catalog.canPreparePartition === true
      && session.catalog.current === true && session.catalog.analysisCurrent === true
      && session.catalog.readOnly !== true && session.catalog.generator?.enabled === true
      && session.catalog.partitionManifest?.id && entry?.status === "Ready"
      && entry.candidateContextComplete === true && typeof entry.candidateInputSha256 === "string"
      && !!session.selectedProtocol;
  }

  function renderPartitionManifest(session, manifest) {
    if (session.body.querySelector("#code-abl-synthesis-partitions"))
      session.body.querySelector("#code-abl-synthesis-partitions").remove();
    const section = node("section", null, "code-abl-synthesis-card");
    section.id = "code-abl-synthesis-partitions";
    section.append(node("h3", "Vista previa de particiones por candidato"),
      node("p", "Una partici\u00f3n conserva el candidato completo con su soporte y citas; seleccionar o preparar no genera. Ready es elegibilidad estructural local, no cobertura ni aceptaci\u00f3n global.", "compact muted"));
    if (!manifest) {
      section.append(node("p", session.catalog?.partitionPreview === true
        ? "No hay un manifiesto de particiones disponible para este alcance."
        : "La vista previa por candidato no est\u00e1 habilitada para esta respuesta.", "badge warning"));
      session.body.append(section);
      return;
    }
    const entries = Array.isArray(manifest.candidates) ? manifest.candidates : [];
    const ready = entries.filter(entry => entry?.status === "Ready").length;
    const blocked = entries.length - ready;
    const coverage = node("div", null, "code-abl-synthesis-coverage");
    addField(coverage, "Manifiesto", manifest.id);
    addField(coverage, "Versi\u00f3n", manifest.version);
    addField(coverage, "Inventario de candidatos", entries.length);
    addField(coverage, "Listos / bloqueados", `${ready} / ${blocked}`);
    addField(coverage, "Reporte fuente completo", manifest.sourceReportComplete === true ? "S\u00ed" : "No; hay huecos globales");
    addField(coverage, "Inventario completo", manifest.inventoryComplete === true ? "S\u00ed" : "No confirmado");
    addField(coverage, "Todas las particiones listas", manifest.allPartitionsReady === true ? "S\u00ed" : "No");
    addField(coverage, "SHA de entrada", manifest.inputSha256);
    if (Array.isArray(manifest.coverageGaps) && manifest.coverageGaps.length)
      coverage.append(listBlock("Huecos globales", manifest.coverageGaps));
    section.append(coverage);

    const inventory = node("details", null, "code-abl-synthesis-partition-inventory");
    inventory.append(node("summary", `Inventario por candidato (${ready} Ready / ${blocked} Blocked)`));
    for (const entry of entries) {
      if (!entry) continue;
      const row = node("article", null, "code-abl-synthesis-candidate");
      row.append(node("strong", `${entry.candidateKey ?? "Candidato"} \u00b7 ${entry.status ?? "Desconocido"}`),
        node("p", `${entry.supportIds?.length ?? 0} soportes \u00b7 ${entry.evidenceIds?.length ?? 0} citas \u00b7 contexto ${entry.contextUtf8Bytes ?? "no disponible"} B \u00b7 prompt ${entry.promptUtf8Bytes ?? "no disponible"} B`, "compact muted"));
      if (Array.isArray(entry.blockedReasons) && entry.blockedReasons.length)
        row.append(listBlock("Motivos de bloqueo", entry.blockedReasons));
      else if (entry.status === "Ready")
        row.append(node("p", "Candidato completo dentro de su partici\u00f3n local; no implica cobertura global.", "compact muted"));
      inventory.append(row);
    }
    section.append(inventory);

    const picker = document.createElement("select");
    picker.id = "code-abl-synthesis-partition";
    picker.setAttribute("aria-label", "Partici\u00f3n de candidato" );
    const placeholder = document.createElement("option");
    placeholder.value = "";
    placeholder.textContent = "Selecciona una partici\u00f3n Ready";
    picker.append(placeholder);
    for (const entry of entries) {
      if (!entry || typeof entry.partitionId !== "string") continue;
      const option = document.createElement("option");
      option.value = entry.partitionId;
      option.disabled = entry.status !== "Ready" || entry.candidateContextComplete !== true;
      option.textContent = `${entry.candidateKey ?? "Candidato"} \u00b7 ${entry.status ?? "Desconocido"} \u00b7 ${entry.supportIds?.length ?? 0} soportes / ${entry.evidenceIds?.length ?? 0} citas \u00b7 ${entry.contextUtf8Bytes ?? "?"} B`;
      picker.append(option);
    }
    picker.addEventListener("change", () => {
      session.selectedPartition = picker.value || null;
      if (session.partitionPrepareButton) session.partitionPrepareButton.disabled = !canPreparePartition(session);
      const entry = selectedPartitionEntry(session);
      if (entry?.blockedReasons?.length) session.partitionReasons.replaceChildren(listBlock("Motivos de bloqueo", entry.blockedReasons));
      else if (session.partitionReasons) session.partitionReasons.replaceChildren(node("p", entry
        ? "Esta partici\u00f3n est\u00e1 lista dentro de su alcance local; no acredita cobertura global."
        : "Elige una partici\u00f3n para ver su estado.", "compact muted"));
    });
    section.append(picker);
    session.partitionReasons = node("div", null, "code-abl-synthesis-partition-reasons");
    session.partitionReasons.append(node("p", "Elige una partici\u00f3n para ver su estado.", "compact muted"));
    section.append(session.partitionReasons);
    const prepare = button("code-abl-synthesis-partition-prepare", "Preparar partici\u00f3n (sin generar)",
      () => void preparePartitionPlan(session), true);
    session.partitionPrepareButton = prepare;
    section.append(prepare,
      node("p", "Despu\u00e9s de preparar, la generaci\u00f3n requiere pulsar por separado \u00abEjecutar generaci\u00f3n ahora\u00bb en el plan. No se procesan en lote otras particiones.", "compact muted"));
    if (session.catalog?.blockReason) section.append(node("p", session.catalog.blockReason, "badge warning"));
    session.body.append(section);
  }

  async function preparePartitionPlan(session) {
    if (!canPreparePartition(session)) return;
    const catalog = session.catalog;
    const manifest = catalog.partitionManifest;
    const partition = selectedPartitionEntry(session);
    const token = session.generation;
    session.busy = true;
    session.partitionPrepareButton.disabled = true;
    session.status.textContent = "Revalidando el manifiesto exacto y preparando solo la partici\u00f3n elegida; no se llama al modelo.";
    const endpoint = base(session) + "/plans?configuration=" + encodeURIComponent(session.context.configuration);
    try {
      const plan = await request(session, endpoint, { method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedSnapshotId: catalog.snapshotId, expectedGeneration: catalog.generation,
          expectedInputSha256: partition.candidateInputSha256, ruleCandidateReportId: session.context.ruleCandidateReportId,
          protocolId: session.selectedProtocol.protocolId, variantKey: session.selectedProtocol.variantKey,
          memberAssignmentMapId: session.context.memberAssignmentMapId ?? null, limits: manifest.limits,
          expectedPartitionManifestId: manifest.id, partitionId: partition.partitionId }) });
      if (!live(session, token)) return;
      if (!plan || typeof plan.id !== "string" || plan.inputSha256 !== partition.candidateInputSha256
        || plan.partitionManifestId !== manifest.id || plan.partitionId !== partition.partitionId)
        throw new Error("El plan no conserva la partici\u00f3n, manifiesto y entrada exactos seleccionados.");
      session.selectedPlanId = plan.id;
      session.status.textContent = "Partici\u00f3n preparada y persistida. No se gener\u00f3 ni se despach\u00f3 al modelo.";
      session.busy = false;
      await loadPlan(session, plan.id, token);
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.uncertain = true;
      session.status.textContent = "La preparaci\u00f3n no se confirm\u00f3; no se repiti\u00f3. Actualiza el estado antes de decidir otra acci\u00f3n.";
      session.body.append(node("p", apiError(error), "alert"),
        button("code-abl-synthesis-partition-refresh", "Actualizar estado sin reenviar", () => void loadCatalog(session)));
    } finally {
      if (live(session, token)) {
        session.busy = false;
        session.partitionPrepareButton.disabled = !canPreparePartition(session);
      }
    }
  }

  async function preparePlan(session) {
    if (!canPrepare(session)) return;
    const catalog = session.catalog;
    const token = session.generation;
    session.busy = true;
    session.prepareButton.disabled = true;
    session.status.textContent = "Preparando el plan versionado; no se llama al modelo en esta acción.";
    const endpoint = base(session) + "/plans?configuration=" + encodeURIComponent(session.context.configuration);
    try {
      const plan = await request(session, endpoint, { method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedSnapshotId: catalog.snapshotId, expectedGeneration: catalog.generation,
          expectedInputSha256: catalog.context.inputSha256, ruleCandidateReportId: session.context.ruleCandidateReportId,
          protocolId: session.selectedProtocol.protocolId, variantKey: session.selectedProtocol.variantKey,
          memberAssignmentMapId: session.context.memberAssignmentMapId ?? null, limits: catalog.context.limits }) });
      if (!live(session, token)) return;
      if (!plan || typeof plan.id !== "string" || plan.inputSha256 !== catalog.context.inputSha256
        || plan.protocolId !== session.selectedProtocol.protocolId || plan.variantKey !== session.selectedProtocol.variantKey)
        throw new Error("El plan recibido no coincide con el contexto y la variante seleccionados.");
      session.selectedPlanId = plan.id;
      session.status.textContent = "Plan preparado y persistido. No se llamó al modelo.";
      session.busy = false;
      await loadPlan(session, plan.id, token);
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.uncertain = true;
      session.status.textContent = "La respuesta del POST no se confirmó; no se reintentó. Actualiza el estado antes de decidir otra acción.";
      session.body.append(node("p", apiError(error), "alert"));
      const refresh = button("code-abl-synthesis-refresh-uncertain", "Actualizar estado sin reenviar", () => void loadCatalog(session));
      session.body.append(refresh);
    } finally {
      if (live(session, token)) {
        session.busy = false;
        session.prepareButton.disabled = !canPrepare(session);
      }
    }
  }

  function renderContext(session, context) {
    const card = node("details", null, "code-abl-synthesis-card");
    card.open = true;
    card.append(node("summary", `Candidatos y citas del contexto (${context?.candidates?.length ?? 0})`),
      node("p", "El texto se revalidó desde rangos físicos del original. La cita identifica una ubicación, no confirma el significado de negocio.", "compact muted"));
    if (!context) {
      card.append(node("p", session.catalog?.partitionPreview === true
        ? "El contexto monol\u00edtico no se construy\u00f3. La vista previa separa presupuesto y citas completas por candidato para evitar que una partici\u00f3n grande o bloqueada oculte el inventario."
        : "No hay un contexto disponible para este alcance.", "compact muted"));
      session.body.append(card);
      return;
    }
    card.append(node("p", context.complete === true
      ? "Cobertura del contexto: completa dentro del alcance declarado. No implica exhaustividad global."
      : "Cobertura del contexto: parcial o con omisiones; no se presenta como exhaustiva.",
      context.complete === true ? "compact" : "badge warning"));
    const citations = new Map((context.citations ?? []).filter(c => c && typeof c.evidenceId === "string").map(c => [c.evidenceId, c]));
    for (const basis of context.candidates ?? []) {
      const item = node("article", null, "code-abl-synthesis-candidate");
      item.append(node("strong", `${basis.candidateKey ?? "Candidato"} · ${basis.state ?? "Desconocido"}`));
      addField(item, "Unidad", basis.unitPath);
      addField(item, "Concepto existente", basis.concept);
      addField(item, "Resumen técnico", basis.summary);
      if (Array.isArray(basis.warnings) && basis.warnings.length) item.append(listBlock("Advertencias", basis.warnings));
      const evidence = node("details");
      evidence.append(node("summary", `Citas físicas (${(basis.evidenceIds ?? []).length})`));
      for (const id of basis.evidenceIds ?? []) {
        const citation = citations.get(id);
        if (!citation) continue;
        const row = node("article", null, "code-abl-synthesis-citation");
        row.append(node("strong", citation.evidenceId),
          node("p", `${citation.unitPath} · bytes ${citation.byteOffset}+${citation.byteLength}`, "compact"),
          node("p", `SHA fuente ${citation.sourceSha256} · SHA rango ${citation.rangeSha256}`, "compact muted"),
          node("pre", citation.text, "code-abl-synthesis-excerpt"));
        evidence.append(row);
      }
      item.append(evidence);
      card.append(item);
    }
    session.body.append(card);
  }

  function renderPlans(session, plans) {
    const section = node("section", null, "code-abl-synthesis-card");
    section.append(node("h3", "Planes persistidos de esta revisión"));
    const items = Array.isArray(plans) ? plans : [];
    if (!items.length) section.append(node("p", "No hay planes para el reporte y revisión seleccionados.", "compact muted"));
    for (const entry of items) {
      const plan = entry.plan ?? entry;
      if (!plan || typeof plan.id !== "string") continue;
      const row = node("article", null, "code-abl-synthesis-plan");
      row.append(node("strong", `${plan.id} · ${entry.current === false ? "histórico" : "estado registrado"}`),
        node("p", `${plan.protocolId} · ${plan.variantKey} · tarea ${plan.taskId}`, "compact muted"));
      if (typeof plan.partitionId === "string") {
        row.append(node("p", `Partición ${plan.partitionId} · manifiesto ${plan.partitionManifestId ?? "no disponible"}`, "compact muted"));
      }
      row.append(button("code-abl-synthesis-open-plan-" + safeDomId(plan.id), "Abrir plan y reportes", () => void loadPlan(session, plan.id, session.generation, entry.current === false), false));
      section.append(row);
    }
    session.body.append(section);
  }

  function safeDomId(value) { return String(value).replace(/[^A-Za-z0-9_-]/g, "-").slice(0, 80); }

  async function loadPlan(session, planId, token = session.generation, historical = false) {
    if (!live(session, token) || session.busy) return;
    session.busy = true;
    session.selectedPlanId = planId;
    session.plan = null;
    session.report = null;
    session.selectedReportId = null;
    session.body.querySelector("#code-abl-synthesis-plan-detail")?.remove();
    session.body.querySelector("#code-abl-synthesis-report-detail")?.remove();
    session.status.textContent = "Leyendo el plan y los reportes persistidos por ID exacto.";
    try {
      const query = new URLSearchParams({ generation: String(session.context.generation), historical: String(historical) });
      const value = await request(session, base(session) + "/plans/" + encodeURIComponent(planId) + "?" + query);
      if (!live(session, token)) return;
      if (!value || !(value.plan?.id === planId || value.id === planId)) throw new Error("La respuesta no corresponde al plan solicitado.");
      const plan = value.plan ?? value;
      session.plan = plan;
      session.planView = value;
      renderPlan(session, plan, value);
      session.status.textContent = value.current === false ? "El plan es histórico; permanece disponible solo para lectura." : "Plan leído por ID exacto.";
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.plan = null;
      session.report = null;
      session.selectedReportId = null;
      session.body.querySelector("#code-abl-synthesis-plan-detail")?.remove();
      session.body.querySelector("#code-abl-synthesis-report-detail")?.remove();
      session.status.textContent = "No se pudo confirmar la lectura del plan; no se enviará una acción de escritura.";
      session.body.append(node("p", apiError(error), "alert"));
    } finally { if (live(session, token)) session.busy = false; }
  }

  function renderPlan(session, plan, view) {
    session.body.querySelector("#code-abl-synthesis-plan-detail")?.remove();
    const section = node("section", null, "code-abl-synthesis-card");
    section.id = "code-abl-synthesis-plan-detail";
    section.append(node("h3", "Plan de generación"));
    addField(section, "Plan", plan.id);
    addField(section, "Tarea", plan.taskId);
    addField(section, "Protocolo / variante", `${plan.protocolId} · ${plan.variantKey}`);
    addField(section, "Huella de entrada", plan.inputSha256);
    addField(section, "Estado actual", view.current === false ? "Histórico" : "Vigente según el servidor");
    if (typeof plan.partitionId === "string") {
      addField(section, "Manifiesto de particiones", plan.partitionManifestId ?? "no disponible");
      addField(section, "Partición preparada", plan.partitionId);
      section.append(node("p", "Este plan cubre una partición de candidato seleccionada explícitamente; no representa cobertura global.", "badge warning"));
    }
    if (plan.dispatchStartedUtc) section.append(node("p", "El despacho al generador ya comenzó; no se reenviará automáticamente.", "badge warning"));
    const reports = view.reports ?? [];
    const reportList = node("div", null, "code-abl-synthesis-reports");
    reportList.append(node("h4", `Reportes (${reports.length})`));
    if (!reports.length) reportList.append(node("p", "Aún no hay reporte de generación persistido.", "compact muted"));
    for (const entry of reports) {
      const report = entry.report ?? entry;
      if (!report || typeof report.id !== "string") continue;
      const row = node("article", null, "code-abl-synthesis-plan");
      row.append(node("strong", `${report.id} · ${report.state ?? "estado no indicado"}`),
        node("p", `Generación terminada: ${report.complete === true ? "sí" : "no"} · contexto ${report.contextComplete === true ? "completo dentro del alcance" : "parcial o no confirmado"} · SHA de salida: ${report.outputSha256 ?? "no disponible"}`, "compact muted"));
      row.append(button("code-abl-synthesis-open-report-" + safeDomId(report.id), "Abrir reporte", () => void loadReportById(session, report.id, entry.current === false)));
      reportList.append(row);
    }
    section.append(reportList);
    const canRunThisPlan = typeof plan.partitionId === "string"
      ? session.catalog?.canRunPartition === true
      : session.catalog?.canRun === true;
    if (view.current !== false && canRunThisPlan && session.catalog?.analysisCurrent === true
      && !plan.dispatchStartedUtc && !session.uncertain) {
      const runButton = button("code-abl-synthesis-run", "Ejecutar generación ahora", () => void runPlan(session, plan), false);
      section.append(node("p", "Esta acción llama explícitamente al perfil local y puede tardar. No se ejecuta desde una lectura ni desde la preparación del plan.", "compact muted"), runButton);
    } else if (view.current === false || session.catalog?.analysisCurrent !== true) {
      section.append(node("p", "Plan no elegible para generación en este estado; solo lectura.", "badge warning"));
    }
    session.body.append(section);
  }

  async function runPlan(session, plan) {
    const canRunThisPlan = typeof plan?.partitionId === "string"
      ? session.catalog?.canRunPartition === true
      : session.catalog?.canRun === true;
    if (!live(session) || session.busy || session.uncertain || canRunThisPlan !== true
      || session.catalog?.analysisCurrent !== true || session.plan?.id !== plan.id) return;
    session.busy = true;
    const token = session.generation;
    const buttonElement = session.body.querySelector("#code-abl-synthesis-run");
    if (buttonElement) { buttonElement.disabled = true; buttonElement.textContent = "Generando con el perfil local…"; }
    session.status.textContent = "Generación explícita en curso; al salir de la subvista se solicita cancelación.";
    try {
      const endpoint = base(session) + "/plans/" + encodeURIComponent(plan.id)
        + "/run?configuration=" + encodeURIComponent(session.context.configuration);
      const receipt = await request(session, endpoint, { method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedSnapshotId: session.catalog.snapshotId,
          expectedGeneration: session.catalog.generation, expectedInputSha256: plan.inputSha256 }) });
      if (!live(session, token)) return;
      session.status.textContent = `Respuesta recibida: ${receipt?.taskState ?? "estado no indicado"}. Releyendo el plan para mostrar el reporte persistido.`;
      session.busy = false;
      await loadPlan(session, plan.id, token);
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.uncertain = true;
      session.status.textContent = "Resultado del POST incierto; no se reenviará la inferencia. Lee el estado del plan antes de otra decisión.";
      session.body.append(node("p", apiError(error), "alert"),
        button("code-abl-synthesis-refresh-plan", "Consultar el plan sin repetir generación", () => void loadPlan(session, plan.id)));
      if (buttonElement) buttonElement.textContent = "Generación no reenviable hasta consultar estado";
    } finally { if (live(session, token)) session.busy = false; }
  }

  async function loadReportById(session, reportId, historical = false) {
    if (!live(session) || session.busy) return;
    session.busy = true;
    const token = session.generation;
    session.report = null;
    session.selectedReportId = null;
    session.body.querySelector("#code-abl-synthesis-report-detail")?.remove();
    session.status.textContent = "Leyendo el reporte generado por ID exacto.";
    try {
      const query = new URLSearchParams({ generation: String(session.context.generation), historical: String(historical) });
      const value = await request(session, base(session) + "/reports/" + encodeURIComponent(reportId) + "?" + query);
      if (!live(session, token)) return;
      const report = value.report ?? value;
      if (report.id !== reportId || report.planId !== session.selectedPlanId) throw new Error("El reporte no pertenece al plan seleccionado.");
      session.report = report;
      session.selectedReportId = report.id;
      renderReport(session, report, value.current !== false);
      session.status.textContent = report.complete === true && value.current !== false
        ? "Reporte completo leído. Selecciona explícitamente las propuestas que quieras preparar como hipótesis pendiente."
        : "Reporte parcial o histórico; se conserva para lectura y no se prepara una hipótesis.";
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.report = null;
      session.selectedReportId = null;
      session.body.querySelector("#code-abl-synthesis-report-detail")?.remove();
      session.status.textContent = "No se pudo confirmar el reporte por ID; no se preparó ninguna hipótesis.";
      session.body.append(node("p", apiError(error), "alert"));
    } finally { if (live(session, token)) session.busy = false; }
  }

  function renderReport(session, report, current) {
    session.body.querySelector("#code-abl-synthesis-report-detail")?.remove();
    const section = node("section", null, "code-abl-synthesis-card");
    section.id = "code-abl-synthesis-report-detail";
    section.append(node("h3", "Propuestas de la salida generada registrada"));
    addField(section, "Reporte", report.id);
    addField(section, "Estado", report.state);
    const legacyVersion = /^abl-code-synthesis\/(\d+)$/.exec(report.generator?.systemVersion ?? "");
    if (legacyVersion && Number(legacyVersion[1]) < 13)
      section.append(node("p", `Contrato histórico ${report.generator.systemVersion}: antes de la versión 13 la validación podía aceptar FINALLY como soporte de excepción y no rechazaba etiquetas internas (E#/S#) ni afirmaciones de ejecución. Se conserva para lectura; revisa cada afirmación contra sus citas antes de usarla.`, "badge warning"));
    addField(section, "Generación terminada", report.complete === true ? "Sí" : "No");
    addField(section, "Cobertura del contexto", report.contextComplete === true ? "Completa dentro del alcance declarado" : "Parcial o no confirmada");
    addField(section, "SHA-256 de entrada", report.inputSha256);
    addField(section, "SHA-256 de salida", report.outputSha256);
    section.append(node("p", "Las propuestas son candidatas técnicas; la coincidencia de citas no verifica la semántica. Desconocidos siguen sin afirmación.", "badge warning"));
    if (Array.isArray(report.warnings) && report.warnings.length) section.append(listBlock("Advertencias", report.warnings));
    if (Array.isArray(report.stopReasons) && report.stopReasons.length) section.append(listBlock("Motivos de detención", report.stopReasons));
    if (report.state === "Abstained") {
      const fallback = node("section", null, "code-abl-synthesis-card");
      fallback.append(node("h4", "Lectura estructural, no regla validada"),
        node("p", "La síntesis se abstuvo. Puedes consultar las condiciones, acciones y citas del reporte determinista original; esto no sustituye la síntesis ni valida una regla de negocio.", "compact"));
      const link = node("a", "Ver condiciones, acciones y citas existentes", "button secondary");
      link.id = "code-abl-synthesis-extractive";
      const query = new URLSearchParams({ source: session.context.source,
        configuration: String(session.context.configuration), revision: session.context.snapshotId,
        explorationResult: session.context.exploreResultId,
        ruleCandidateReportId: session.context.ruleCandidateReportId, extractive: "1" });
      if (session.context.memberAssignmentMapId) query.set("memberAssignmentMapId", session.context.memberAssignmentMapId);
      const focusKeys = [...new Set([report.partitionCandidateKey,
        ...(Array.isArray(report.candidates) ? report.candidates.map(candidate => candidate?.candidateKey) : [])]
        .filter(key => typeof key === "string" && /^rc_[0-9a-f]{24}$/.test(key)))].slice(0, 24);
      if (focusKeys.length) query.set("ruleCandidateKeys", focusKeys.join(","));
      link.href = "#codigo?" + query;
      fallback.append(link);
      section.append(fallback);
    }
    const diagnosis = report.validationDiagnostic;
    if (diagnosis?.code === "MODEL_OUTPUT_SUPPORT_KIND_MISMATCH") {
      const details = node("section", null, "code-abl-synthesis-card");
      details.append(node("h4", "Diagnóstico de selección de soporte"));
      addField(details, "Aspecto solicitado", diagnosis.aspectKind);
      addField(details, "Soporte seleccionado", diagnosis.supportId);
      addField(details, "Tipo de soporte disponible", diagnosis.supportKind);
      addField(details, "Candidato", diagnosis.candidateKey);
      section.append(details);
    }
    const candidates = report.spec?.candidates ?? [];
    const cited = new Map((report.citations ?? []).filter(item => item && typeof item.evidenceId === "string").map(item => [item.evidenceId, item]));
    const selection = node("div", null, "code-abl-synthesis-candidates");
    for (const candidate of candidates) {
      const article = node("article", null, "code-abl-synthesis-candidate");
      const label = node("label", null, "code-abl-synthesis-select");
      const check = document.createElement("input");
      check.type = "checkbox";
      check.value = candidate.key;
      check.dataset.ablSynthesisCandidateKey = candidate.key;
      check.disabled = !current || report.complete !== true;
      label.append(check, node("strong", `${candidate.concept ?? candidate.key} · propuesta`));
      article.append(label);
      addField(article, "Clave", candidate.key);
      addField(article, "Resumen", candidate.summary);
      if (Array.isArray(candidate.aliases) && candidate.aliases.length) addField(article, "Alias", candidate.aliases.join(", "));
      for (const aspect of candidate.aspects ?? []) {
        const field = node("div", null, "code-abl-synthesis-aspect");
        field.append(node("strong", `${aspect.kind} · ${aspect.key}`), node("p", aspect.proposal ?? "Desconocido / null", "compact"));
        for (const id of aspect.evidenceIds ?? []) {
          const citation = cited.get(id);
          const cite = node("details", null, "code-abl-synthesis-citation");
          cite.append(node("summary", citation ? `Cita física ${id}` : `Cita no disponible en reporte: ${id}`));
          if (citation) cite.append(node("p", `${citation.unitPath} · bytes ${citation.byteOffset}+${citation.byteLength} · fuente ${citation.sourceSha256} · rango ${citation.rangeSha256}`, "compact muted"), node("pre", citation.text, "code-abl-synthesis-excerpt"));
          field.append(cite);
        }
        article.append(field);
      }
      selection.append(article);
    }
    if (!candidates.length) selection.append(node("p", "La salida no contiene candidatos; no se preparará una propuesta vacía.", "compact muted"));
    section.append(selection);
    const prepare = button("code-abl-synthesis-prepare-hypothesis", "Preparar hipótesis pendiente", () => void prepareHypothesis(session), true);
    session.prepareHypothesisButton = prepare;
    for (const checkbox of selection.querySelectorAll("input[data-abl-synthesis-candidate-key]"))
      checkbox.addEventListener("change", () => { prepare.disabled = !current || report.complete !== true
        || selection.querySelectorAll("input[data-abl-synthesis-candidate-key]:checked").length < 1 || session.busy; });
    section.append(prepare, node("p", "Preparar solo crea una tarea/plan pendiente; esta vista no lo ejecuta, no lo evalúa ni lo acepta.", "compact muted"));
    session.body.append(section);
  }

  async function prepareHypothesis(session) {
    const report = session.report;
    const selectedKeys = [...session.body.querySelectorAll("input[data-abl-synthesis-candidate-key]:checked")]
      .map(item => item.value).filter(Boolean);
    if (!live(session) || session.busy || session.uncertain || !report || report.complete !== true
      || selectedKeys.length < 1 || session.catalog?.current !== true || session.catalog?.analysisCurrent !== true) return;
    session.busy = true;
    const token = session.generation;
    session.prepareHypothesisButton.disabled = true;
    session.status.textContent = "Preparando solo el plan de hipótesis seleccionado; no se ejecutará.";
    const endpoint = base(session) + "/reports/" + encodeURIComponent(report.id)
      + "/prepare-hypothesis?configuration=" + encodeURIComponent(session.context.configuration);
    try {
      const receipt = await request(session, endpoint, { method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedSnapshotId: report.snapshotId, expectedGeneration: report.generation,
          expectedReportId: report.id, selectedKeys }) });
      if (!live(session, token)) return;
      if (!receipt || typeof receipt.id !== "string" || !receipt.generatedBy
        || receipt.generatedBy.reportId !== report.id) throw new Error("El recibo no conserva la procedencia del reporte seleccionado.");
      const receiptPanel = node("section", null, "code-abl-synthesis-receipt");
      receiptPanel.id = "code-abl-synthesis-hypothesis-receipt";
      receiptPanel.append(node("h3", "Hipótesis pendiente preparada"),
        node("p", `Plan ${receipt.id} · tarea ${receipt.taskId}`, "compact"),
        node("p", "La hipótesis no se ejecutó, no se evaluó y no se aprobó.", "badge warning"));
      session.body.append(receiptPanel);
      session.status.textContent = "Plan de hipótesis preparado con procedencia generativa explícita.";
    } catch (error) {
      if (!live(session, token) || error?.name === "AbortError") return;
      session.uncertain = true;
      session.status.textContent = "Respuesta de preparación no confirmada; no se reintentó.";
      session.body.append(node("p", apiError(error), "alert"),
        button("code-abl-synthesis-refresh-before-retry", "Actualizar contexto sin reenviar", () => void loadCatalog(session)));
    } finally { if (live(session, token)) session.busy = false; }
  }

  function listBlock(title, values) {
    const details = node("details", null, "code-abl-synthesis-notes");
    details.append(node("summary", title));
    const list = document.createElement("ul");
    for (const value of values) list.append(node("li", value));
    details.append(list);
    return details;
  }

  window.codeAblSynthesis = { render, clear };
})();
