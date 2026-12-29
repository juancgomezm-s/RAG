"use strict";
// F7-H4: conectar un cliente MCP. Muestra la dirección, emite una credencial (con identidad Windows) y genera
// la configuración para Claude Code y Codex. El token se muestra una sola vez.
(async function () {
  const root = document.getElementById("connect-root");
  if (!root) return;
  const el = window.ragEl;
  const product = await window.ragProduct;
  if (!product?.can?.configure) { root.append(el("p", { class: "product-notice warning", text: "Solo un administrador prepara conexiones MCP." })); return; }
  const r = await uxFetch("/api/connect");
  if (r.outcome.kind !== "ok") { root.append(el("p", { class: "product-notice warning", text: r.outcome.message })); return; }
  const info = r.value;
  if (!info.mcp) { root.append(el("p", { class: "product-notice warning" }, "Los clientes MCP están desactivados. Actívalos en ", el("a", { href: "/settings.html", text: "Configuración" }), ".")); return; }

  root.append(el("p", { class: "product-notice", text: info.notice }));
  root.append(el("p", { text: "Herramientas disponibles: " + info.tools.join(", ") + "." + (info.memory ? " Todas son de solo lectura salvo actualizar-contexto, que propone cambios en la memoria del equipo." : "") }));

  function snippetBlock(title, text) {
    const pre = el("pre", { text });
    const copy = el("button", { type: "button", class: "secondary", text: "Copiar" });
    copy.addEventListener("click", async () => { try { await navigator.clipboard.writeText(text); copy.textContent = "Copiado"; } catch { copy.textContent = "Selecciona y copia a mano"; } });
    return el("div", { class: "snippet" }, el("h3", { text: title }), pre, copy);
  }
  function showSnippets(target, url, withToken, token) {
    const s = mcpSnippets(url, withToken);
    target.replaceChildren();
    if (withToken) {
      target.append(el("h3", { text: "1. Guarda el token en el otro equipo" }),
        el("p", { class: "compact", text: `En PowerShell del otro equipo (se guarda en tu usuario; abre una terminal nueva después):` }),
        snippetBlock("Variable de entorno", s.setToken.replace("<token>", token ?? "<token>")));
    }
    target.append(el("h3", { text: withToken ? "2. Configura el cliente" : "Configura el cliente" }),
      snippetBlock("Claude Code (terminal)", s.claudeCli),
      snippetBlock("Claude Code (.mcp.json del proyecto)", s.claudeJson),
      snippetBlock("Codex (~/.codex/config.toml)", s.codexToml));
    if (url.startsWith("https://")) target.append(el("p", { class: "compact muted", text: "Si el certificado usa una CA local autorizada, configura confianza acotada al cliente (por ejemplo NODE_EXTRA_CA_CERTS para Claude Code). Instalar una raíz global requiere autorización aparte; no desactives la validación TLS." }));
  }

  // Este equipo.
  const local = el("section", { class: "panel doc-section" }, el("h2", { text: "En este mismo equipo" }), el("p", { class: "compact", text: info.localUrl }));
  const localSnippets = el("div");
  local.append(localSnippets);
  root.append(local);
  if (info.identity) localSnippets.append(el("p", { class: "compact muted", text: "Con cuentas de Windows activas, también los clientes de este equipo usan una credencial (emítela abajo)." }));
  else showSnippets(localSnippets, info.localUrl, false);

  // Otro equipo.
  const remote = el("section", { class: "panel doc-section" }, el("h2", { text: "Desde otro equipo" }));
  root.append(remote);
  if (!info.credentials) { remote.append(el("p", {}, "Para conectar otro equipo activa las cuentas de Windows y el acceso desde la red en ", el("a", { href: "/settings.html", text: "Configuración" }), " y reinicia RAG.")); return; }
  const url = info.networkUrl ?? info.localUrl;
  if (!info.networkUrl) remote.append(el("p", { class: "product-notice warning", text: "El acceso desde la red está desactivado: la credencial solo servirá en este equipo hasta que lo actives." }));
  const nameInput = el("input", { id: "cred-name", value: "cliente-mcp", maxlength: "64" });
  const days = el("input", { id: "cred-days", value: "30", inputmode: "numeric" });
  const role = el("select", { id: "cred-role" }, el("option", { value: "reader", text: "Solo consultar" }),
    info.memory ? el("option", { value: "contributor", text: "Consultar y anotar en la memoria del equipo" }) : null);
  const issue = el("button", { type: "button", text: "Emitir credencial" });
  const out = el("div", { role: "status", "aria-live": "polite" });
  remote.append(el("div", { class: "settings-field" }, el("label", { for: "cred-name", text: "Nombre del cliente (letras, números, - o _)" }), nameInput),
    el("div", { class: "settings-field" }, el("label", { for: "cred-days", text: "Días de validez (1-90)" }), days),
    el("div", { class: "settings-field" }, el("label", { for: "cred-role", text: "Qué puede hacer" }), role,
      info.memory ? el("p", { class: "compact muted", text: "Anotar requiere el rol de contribuidor, que también permite cargar y publicar documentos en esta biblioteca. Dalo solo a clientes de confianza." }) : null), issue, out);
  issue.addEventListener("click", async () => {
    issue.disabled = true;
    const space = product.library.id ? "library:" + product.library.id : "*";
    const res = await uxFetch("/api/admin/service-credentials", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name: nameInput.value.trim(), expiresInDays: Number(days.value), grants: [{ space, role: role.value }] }) });
    issue.disabled = false;
    if (res.outcome.kind !== "ok") { out.replaceChildren(el("p", { class: "product-notice warning", text: res.outcome.message })); return; }
    out.replaceChildren(el("p", { class: "product-notice", text: res.value.notice }), snippetBlock("Token (se muestra una sola vez)", res.value.token));
    const snippets = el("div"); out.append(snippets);
    showSnippets(snippets, url, true, res.value.token);
  });
})();
