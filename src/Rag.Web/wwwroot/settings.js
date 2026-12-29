"use strict";
// F7-H3: configuración en pantalla. Cada grupo muestra su origen (archivo, arranque o por defecto); lo que fija el arranque
// no se edita aquí. Guardar exige una vista previa válida y el cambio se aplica al reiniciar RAG.
(async function () {
  const root = document.getElementById("settings-root");
  if (!root) return;
  const el = window.ragEl;
  const product = await window.ragProduct;
  if (!product?.can?.configure) { root.append(el("p", { class: "product-notice warning", text: "Solo un administrador puede ver y cambiar la configuración." })); return; }
  const r = await uxFetch("/api/settings");
  if (r.outcome.kind !== "ok") { root.append(el("p", { class: "product-notice warning", text: r.outcome.message })); return; }
  const data = r.value;
  const s = data.settings || {};
  const origin = Object.fromEntries(data.groups.map((g) => [g.id, g.origin]));
  const originText = { archivo: "Valor guardado en esta pantalla.", arranque: "Lo fija el arranque del servidor; no se cambia aquí.", defecto: "Valor por defecto." };
  const status = el("p", { class: "compact", role: "status", "aria-live": "polite" });

  if (!data.applies) root.append(el("p", { class: "product-notice warning", text: "Este servidor arrancó en un modo de ensayo y no usa el archivo de configuración." }));
  if (data.error) root.append(el("p", { class: "product-notice warning", text: data.error }));
  if (data.pendingRestart) root.append(el("p", { class: "product-notice", text: "Hay cambios guardados que se aplicarán cuando reinicies RAG." }));
  for (const issue of data.issues || []) root.append(el("p", { class: "product-notice warning", text: "No se aplicó: " + issue.message }));

  function field(id, label, value, attrs, help) {
    const input = el("input", { id, value: value ?? "", ...(attrs || {}) });
    return { input, node: el("div", { class: "settings-field" }, el("label", { for: id, text: label }), input, help ? el("p", { class: "compact muted", text: help }) : null) };
  }
  function check(id, label, checked) {
    const input = el("input", { type: "checkbox", id, checked: Boolean(checked) });
    return { input, node: el("label", { class: "settings-check", for: id }, input, label) };
  }
  function radio(name, id, value, label, checked) {
    const input = el("input", { type: "radio", name, id, value, checked: Boolean(checked) });
    return { input, node: el("label", { class: "settings-check", for: id }, input, label) };
  }
  function group(id, title, description, ...nodes) {
    const box = el("fieldset", { class: "settings-group", disabled: origin[id] === "arranque" || !data.applies });
    box.append(el("legend", { text: title }), el("p", { class: "settings-origin", text: originText[origin[id]] || "" }));
    if (description) box.append(el("p", { class: "compact muted", text: description }));
    for (const n of nodes) if (n) box.append(n);
    return box;
  }

  const form = el("form", { novalidate: true });
  // Interfaz
  const uiProduct = radio("ui", "ui-product", "product", "Producto: la página de inicio es Preguntar", (s.ui ?? data.effective.ui) === "product");
  const uiBench = radio("ui", "ui-workbench", "workbench", "Banco de pruebas: la página de inicio muestra todas las herramientas", (s.ui ?? data.effective.ui) === "workbench");
  form.append(group("ui", "Interfaz", "Las herramientas avanzadas siguen disponibles para administración en ambos casos.", uiProduct.node, uiBench.node));

  // Identidad
  const idLocal = radio("identity", "id-local", "local", "Local: sin cuentas, solo este equipo", (s.identity?.mode ?? data.effective.identity) !== "windows");
  const idWindows = radio("identity", "id-windows", "windows", "Cuentas de Windows: cada persona entra con su cuenta y ve lo que su rol permite", (s.identity?.mode ?? data.effective.identity) === "windows");
  const policy = field("id-policy", "Política de acceso (ruta del archivo access-policy/1)", s.identity?.accessPolicy, { placeholder: "C:\\RAG\\politica-acceso.json" },
    "Debe incluirte como administrador; si no, la vista previa no deja guardar. La política se edita después en Herramientas avanzadas › Administración.");
  form.append(group("identity", "Identidad y acceso", null, idLocal.node, idWindows.node, policy.node));

  // Red
  const net = s.network || {};
  const netOn = check("net-on", "Permitir conexiones desde otros equipos (HTTPS)", net.enabled);
  const bind = field("net-bind", "Dirección IP de este equipo en la red", net.bind, { placeholder: "192.168.1.20" });
  const port = field("net-port", "Puerto HTTPS", net.port, { inputmode: "numeric", placeholder: "puerto local + 1" });
  const name = field("net-name", "Nombre con el que te conectan (opcional)", net.publicName, { placeholder: "rag.miempresa.local" }, "Debe coincidir con el certificado.");
  const clients = field("net-clients", "Equipos permitidos (rangos CIDR separados por comas)", net.allowedClients, { placeholder: "192.168.1.0/24" });
  const cert = field("net-cert", "Certificado PFX (ruta)", net.certificate, { placeholder: "C:\\RAG\\certificado.pfx" });
  const certEnv = field("net-cert-env", "Variable de entorno con la contraseña del certificado", net.certificatePasswordEnv, { placeholder: "RAG_CERT_PASSWORD" },
    "Se guarda el nombre de la variable, nunca la contraseña.");
  form.append(group("network", "Acceso desde la red", "Requiere cuentas de Windows. Sin esto, RAG solo atiende a este equipo.", netOn.node, bind.node, port.node, name.node, clients.node, cert.node, certEnv.node));

  // Diario
  const act = s.activity || {};
  const actOn = check("act-on", "Registrar la actividad (quién consultó o cambió qué)", act.enabled ?? data.effective.activity);
  const actDays = field("act-days", "Días que se conserva", act.retentionDays ?? 30, { inputmode: "numeric" });
  form.append(group("activity", "Diario de actividad", null, actOn.node, actDays.node));

  // Negocio
  const bus = s.business || {};
  const busOn = check("bus-on", "Activar la fuente de negocio de ejemplo (datos ficticios)", bus.fixture ?? data.effective.business);
  const busScope = field("bus-scope", "Política business-scope/1 (ruta)", bus.scopePolicy, { placeholder: "C:\\RAG\\ambito-negocio.json" });
  form.append(group("business", "Fuente de negocio", "La conexión con una base o servicio real está pendiente: hace falta la fuente de la organización.", busOn.node, busScope.node));

  // MCP
  const mcpOn = check("mcp-on", "Permitir clientes MCP (Claude Code, Codex…)", s.mcp?.enabled ?? data.effective.mcp);
  form.append(group("mcp", "Clientes MCP", "Solo lectura. La conexión se prepara en «Conectar un cliente MCP».", mcpOn.node));

  // Búsqueda web (F8-W)
  const web = s.web || {};
  const webRestrict = check("web-restrict-libraries", "Limitar la búsqueda web a bibliotecas autorizadas", web.allowedLibraries != null);
  const webLibraries = field("web-libraries", "IDs de bibliotecas autorizadas (separados por comas)", (web.allowedLibraries || []).join(", "), {},
    "Con la restricción activada, dejarlo vacío bloquea todas las bibliotecas. Biblioteca actual: " + (product.library?.id || "sin biblioteca") + ".");
  const webScopeHelp = el("p", { class: "compact muted", text: "Sin esta restricción se conserva el permiso global existente. El control también se aplica a SearXNG, que puede reenviar la pregunta a otros buscadores. Los cambios guardados requieren reiniciar RAG." });
  const webOn = check("web-on", "Buscar en la web cuando tus documentos no tengan la respuesta", web.enabled ?? Boolean(data.effective.web));
  const webProvider = el("select", { id: "web-provider" },
    el("option", { value: "searxng", text: "SearXNG interno (en la red de la organización, sin clave)" }),
    el("option", { value: "brave", text: "Brave Search (externo, con clave)" }),
    el("option", { value: "google", text: "Google Programmable Search (externo, con clave e identificador de motor)" }));
  webProvider.value = web.provider || "searxng";
  const webProviderNode = el("div", { class: "settings-field" }, el("label", { for: "web-provider", text: "Proveedor" }), webProvider);
  const webEndpoint = field("web-endpoint", "Dirección del servidor", web.endpoint, { placeholder: "http://searxng.miempresa.local:8080" },
    "Obligatoria para SearXNG, que debe tener activado el formato json. En Brave y Google déjala vacía para usar la dirección oficial.");
  const webKey = field("web-key", "Variable de entorno con la clave del proveedor", web.keyEnv, { placeholder: "RAG_WEB_SEARCH_KEY" }, "Se guarda el nombre de la variable, nunca la clave.");
  const webEngine = field("web-engine", "Variable de entorno con el identificador del motor (cx) de Google", web.engineEnv, { placeholder: "RAG_WEB_SEARCH_CX" });
  const webAllowed = field("web-allowed", "Solo estos dominios (opcional, separados por comas)", web.allowedDomains, { placeholder: "learn.microsoft.com, docs.progress.com" });
  const webExcluded = field("web-excluded", "Excluir estos dominios (opcional)", web.excludedDomains, { placeholder: "ejemplo-no-fiable.com" });
  const webFresh = el("select", { id: "web-fresh" }, el("option", { value: "", text: "Cualquier fecha" }), el("option", { value: "day", text: "Último día" }),
    el("option", { value: "week", text: "Última semana" }), el("option", { value: "month", text: "Último mes" }), el("option", { value: "year", text: "Último año" }));
  webFresh.value = web.freshness || "";
  const webFreshNode = el("div", { class: "settings-field" }, el("label", { for: "web-fresh", text: "Antigüedad de los resultados" }), webFresh);
  const webMax = field("web-max", "Número de resultados (1 a 10)", web.maxResults ?? 5, { inputmode: "numeric" });
  const webNotice = el("p", { class: "product-notice warning", hidden: true, text: "Con un proveedor externo, la pregunta de la persona sale de la organización hacia ese servicio." });
  function syncWeb() {
    webLibraries.node.hidden = !webRestrict.input.checked;
    const p = webProvider.value;
    webKey.node.hidden = p === "searxng"; webEngine.node.hidden = p !== "google"; webNotice.hidden = !webOn.input.checked || p === "searxng";
  }
  webProvider.addEventListener("change", syncWeb); webOn.input.addEventListener("change", syncWeb); syncWeb();
  webRestrict.input.addEventListener("change", syncWeb);
  form.append(group("web", "Búsqueda web", "Solo se consulta cuando tus documentos no tienen coincidencias o no alcanzan para responder, o cuando la persona lo pide. Los resultados se muestran aparte, con su enlace.",
    webOn.node, webRestrict.node, webLibraries.node, webScopeHelp, webProviderNode, webEndpoint.node, webKey.node, webEngine.node, webAllowed.node, webExcluded.node, webFreshNode, webMax.node, webNotice));

  // Recursos (bloque 6)
  const vectorMemory = field("vector-memory", "Memoria para la búsqueda por significado (MiB)", s.resources?.vectorMemoryMiB ?? data.effective.vectorMemoryMiB ?? 256, { inputmode: "numeric" },
    "Por defecto, 256. Con más memoria se lee menos del disco; las respuestas son las mismas. Con 0 no se conserva nada entre preguntas. El uso real se ve en «Uso y mantenimiento».");
  form.append(group("resources", "Recursos", null, vectorMemory.node));

  const previewButton = el("button", { type: "button", text: "Revisar cambios" });
  const save = el("button", { type: "button", text: "Guardar", hidden: true });
  const result = el("div", { class: "settings-changes" });
  form.append(el("div", { class: "settings-actions" }, previewButton, save, status), result);
  root.append(form, el("p", { class: "compact muted", text: "Archivo: " + data.file + ". Los modelos se configuran en Herramientas avanzadas › Mantenimientos › Inferencia y se aplican sin reiniciar." }));

  const num = (v) => v.trim() === "" ? null : Number(v.trim());
  function proposal() {
    const doc = { version: "rag-settings/1" };
    if (origin.ui !== "arranque") doc.ui = uiProduct.input.checked ? "product" : "workbench";
    if (origin.identity !== "arranque") doc.identity = idWindows.input.checked ? { mode: "windows", accessPolicy: policy.input.value } : { mode: "local" };
    if (origin.network !== "arranque") doc.network = { enabled: netOn.input.checked, bind: bind.input.value, port: num(port.input.value), publicName: name.input.value,
      allowedClients: clients.input.value, certificate: cert.input.value, certificatePasswordEnv: certEnv.input.value };
    if (origin.activity !== "arranque") doc.activity = { enabled: actOn.input.checked, retentionDays: num(actDays.input.value) };
    if (origin.business !== "arranque") doc.business = { fixture: busOn.input.checked, scopePolicy: busScope.input.value, sourceAgeMinutes: null };
    if (origin.mcp !== "arranque") doc.mcp = { enabled: mcpOn.input.checked };
    if (origin.web !== "arranque") doc.web = { enabled: webOn.input.checked, provider: webProvider.value, endpoint: webEndpoint.input.value,
      keyEnv: webKey.input.value, engineEnv: webEngine.input.value, allowedDomains: webAllowed.input.value, excludedDomains: webExcluded.input.value,
      freshness: webFresh.value || null, maxResults: num(String(webMax.input.value)),
      allowedLibraries: webRestrict.input.checked ? webLibraries.input.value.split(",").map(id => id.trim()).filter(Boolean) : null };
    if (origin.resources !== "arranque") { const mib = num(vectorMemory.input.value); doc.resources = { vectorMemoryMiB: mib === null || Number.isInteger(mib) ? mib : -1 }; }
    return doc;
  }
  let reviewed = null;
  form.addEventListener("input", () => { save.hidden = true; reviewed = null; });
  previewButton.addEventListener("click", async () => {
    status.textContent = "Revisando…"; result.replaceChildren(); save.hidden = true;
    const settings = proposal();
    const p = await uxFetch("/api/settings/preview", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ settings }) });
    if (p.outcome.kind !== "ok") { status.textContent = p.outcome.message; return; }
    status.textContent = "";
    if (!p.value.valid) {
      result.append(el("p", { class: "product-notice warning", role: "alert", text: "Corrige esto antes de guardar:" }), el("ul", {}, ...p.value.issues.map((i) => el("li", { text: i.message }))));
      return;
    }
    if (!p.value.changes.length) { result.append(el("p", { class: "muted", text: "No hay cambios respecto a lo guardado." })); return; }
    result.append(el("p", { text: "Cambios:" }), el("ul", {}, ...p.value.changes.map((c) => el("li", { text: c }))), el("p", { class: "compact muted", text: p.value.notice }));
    reviewed = { settings, previewId: p.value.previewId }; save.hidden = false; save.focus();
  });
  save.addEventListener("click", async () => {
    if (!reviewed) return;
    save.disabled = true;
    const a = await uxFetch("/api/settings/apply", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(reviewed) });
    save.disabled = false;
    if (a.outcome.kind !== "ok") { status.textContent = a.outcome.message; return; }
    save.hidden = true; reviewed = null; result.replaceChildren(el("p", { class: "product-notice", role: "status", text: a.value.message }));
  });
})();
