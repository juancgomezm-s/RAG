"use strict";
// F5 UX: consola de administración. La UI no decide permisos: el servidor valida rol, vista previa, duplicados y caducidad.
function adminEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }

/** UX-007: altas en lote. Una línea por concesión: principal, rol, espacio[, caducidad ISO]. Devuelve entradas y errores por línea. */
function parseBatchGrants(text) {
  const grants = [], errors = [];
  String(text).split(/\r?\n/).forEach((raw, i) => {
    const line = raw.trim();
    if (!line || line.startsWith("#")) return;
    const parts = line.split(",").map(p => p.trim());
    if (parts.length < 3 || parts.length > 4 || parts.slice(0, 3).some(p => !p)) { errors.push(`Línea ${i + 1}: usa principal, rol, espacio[, caducidad].`); return; }
    const entry = { principal: parts[0], role: parts[1], space: parts[2] };
    if (parts[3]) entry.expiresUtc = parts[3];
    grants.push(entry);
  });
  return { grants, errors };
}
function describePolicyChange(c) {
  return c.kind === "Added" ? `+ ${c.principal} · ${c.space} → ${c.after}`
    : c.kind === "Removed" ? `− ${c.principal} · ${c.space} (era ${c.before})`
    : `~ ${c.principal} · ${c.space}: ${c.before} → ${c.after}`;
}
function roleLabel(role) { return ({ Reader: "lector", Contributor: "contribuidor", Administrator: "administrador", reader: "lector", contributor: "contribuidor", administrator: "administrador" })[role] ?? role; }

async function adminRequest(path, body) {
  const response = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const value = await response.json().catch(() => ({}));
  return { status: response.status, value };
}

async function startAdmin(root) {
  window.renderAdminDirectory?.(root);
  window.renderPointsSourceAdmin?.(root);
  window.renderLibraryMigrationAdmin?.(root);
  const section = (title) => { const s = adminEl("section", null, "panel"); s.append(adminEl("h2", title)); root.append(s); return s; };
  // UX-001: identidad y estado de acceso.
  const me = section("Mi identidad");
  const { status: idStatus, value: identity } = await adminRequest("/api/identity");
  if (idStatus !== 200) { me.append(adminEl("p", "No se pudo comprobar tu identidad. Los mantenimientos verificarán el acceso en el servidor.", "badge warning")); return; }
  if (!identity.enabled) { me.append(adminEl("p", "Modo local en este equipo. Miembros, permisos por identidad y emisión de credenciales requieren que el operador habilite identidad Windows; los mantenimientos locales siguen disponibles arriba.", "compact muted")); return; }
  me.append(adminEl("p", `${identity.name} · ${identity.package} · política ${identity.policySha256.slice(0, 12)}`),
    adminEl("p", identity.grants.map(g => `${roleLabel(g.role)} en ${g.space === "*" ? "todos los espacios" : g.space}`).join(" · ") || "Sin concesiones.", "compact muted"));

  // UX-005 y UX-009: espacios visibles y su inicio.
  const spaces = section("Espacios");
  const { value: spaceList } = await adminRequest("/api/spaces");
  for (const s of spaceList ?? []) {
    const card = adminEl("article", null, "code-card"), open = adminEl("button", "Ver inicio", "secondary"); open.type = "button";
    card.append(adminEl("h3", `${s.title} (${s.space})`), adminEl("p", "Tu rol: " + roleLabel(s.role), "compact"), open);
    open.addEventListener("click", async () => {
      const { status, value } = await adminRequest("/api/spaces/summary?space=" + encodeURIComponent(s.space));
      card.querySelector(".space-summary")?.remove();
      const box = adminEl("p", null, "compact space-summary");
      box.textContent = status !== 200 ? (value.error ?? "Sin acceso.") : value.kind === "library"
        ? `Estado ${value.status} · recibidos ${value.received}, procesados ${value.processed}, consultables ${value.queryable}` + (value.pendingSync ? " · sincronización pendiente" : "") + (value.staleCatalogFields ? ` · ${value.staleCatalogFields} campos de versión anterior` : "")
        : `${value.active ? "Activa" : "Inactiva"} · revisión ${value.revision} · ${value.updatedUtc}`;
      card.append(box);
    });
    spaces.append(card);
  }
  if (!(spaceList ?? []).length) spaces.append(adminEl("p", "No tienes espacios visibles.", "compact muted"));

  const isAdmin = identity.grants.some(g => g.space === "*" && g.role === "Administrator");
  if (!isAdmin) { root.append(adminEl("p", "La administración de miembros, credenciales y actividad requiere el rol de administrador sobre todos los espacios.", "compact muted")); return; }

  // UX-004/UX-007: miembros y permisos, con vista previa obligatoria.
  const members = section("Miembros y permisos");
  const { value: policy } = await adminRequest("/api/admin/access-policy");
  const editor = adminEl("textarea"); editor.rows = 8; editor.setAttribute("aria-label", "Concesiones, una por línea");
  editor.value = policy.grants.map(g => [g.principal, g.role, g.space, g.expiresUtc ?? ""].filter((v, i) => i < 3 || v).join(", ")).join("\n");
  const previewButton = adminEl("button", "Vista previa", "secondary"), applyButton = adminEl("button", "Aplicar cambios"); previewButton.type = applyButton.type = "button"; applyButton.disabled = true;
  const out = adminEl("div"); let preview = null, lastGrants = null;
  members.append(adminEl("p", "Una concesión por línea: principal (DOMINIO\\nombre, EQUIPO\\nombre o SID), rol (reader, contributor, administrator), espacio (*, library:ID, code:ID) y caducidad opcional en ISO 8601.", "compact muted"), editor, previewButton, applyButton, out);
  editor.addEventListener("input", () => { preview = null; applyButton.disabled = true; });
  previewButton.addEventListener("click", async () => {
    out.replaceChildren(); const parsed = parseBatchGrants(editor.value);
    for (const e of parsed.errors) out.append(adminEl("p", e, "badge bad"));
    if (parsed.errors.length) return;
    lastGrants = parsed.grants;
    const { value } = await adminRequest("/api/admin/access-policy/preview", { grants: parsed.grants, audiences: policy.audiences.map(a => ({ principal: a.principal, audience: a.audience })) });
    preview = value;
    for (const e of value.entries.filter(e => e.error)) out.append(adminEl("p", `Línea ${e.index + 1} (${e.principal}): ${e.error}`, "badge bad"));
    for (const e of value.errors) out.append(adminEl("p", e, "badge bad"));
    const list = adminEl("ul"); for (const c of value.changes) list.append(adminEl("li", describePolicyChange(c))); out.append(adminEl("h3", `Cambios (${value.changes.length})`), list);
    applyButton.disabled = !value.valid;
  });
  applyButton.addEventListener("click", async () => {
    if (!preview?.valid) return;
    const { status, value } = await adminRequest("/api/admin/access-policy/apply", { previewId: preview.previewId, grants: lastGrants, audiences: policy.audiences.map(a => ({ principal: a.principal, audience: a.audience })) });
    out.append(adminEl("p", status === 200 ? value.notice + " Nueva huella " + value.sha256.slice(0, 12) + "." : value.error, status === 200 ? "badge good" : "badge bad"));
    applyButton.disabled = true; preview = null;
  });

  // SEG-005: credenciales de servicio.
  const creds = section("Credenciales de servicio");
  const credList = adminEl("ul"), credName = adminEl("input"), credDays = adminEl("input"), credRole = adminEl("select"), credSpace = adminEl("input"), issue = adminEl("button", "Emitir", "secondary"), tokenBox = adminEl("input"), tokenNotice = adminEl("p"), copyToken = adminEl("button", "Copiar credencial una sola vez", "secondary");
  credName.placeholder = "nombre"; credDays.type = "number"; credDays.min = "1"; credDays.max = "90"; credDays.value = "30"; issue.type = "button";
  credName.setAttribute("aria-label", "Nombre de la credencial"); credRole.setAttribute("aria-label", "Rol de la credencial"); credDays.setAttribute("aria-label", "Días de vigencia");
  credSpace.placeholder = "library:ID o code:ID"; credSpace.setAttribute("aria-label", "Espacio autorizado para la credencial");
  tokenBox.type = "password"; tokenBox.readOnly = true; tokenBox.autocomplete = "new-password"; tokenBox.hidden = true; tokenBox.setAttribute("aria-label", "Credencial emitida, oculta y temporal");
  tokenNotice.setAttribute("role", "status"); copyToken.type = "button"; copyToken.hidden = true;
  let tokenTimer;
  function clearToken() { clearTimeout(tokenTimer); tokenBox.value = ""; tokenBox.hidden = copyToken.hidden = true; }
  copyToken.addEventListener("click", async () => {
    try { await navigator.clipboard.writeText(tokenBox.value); clearToken(); tokenNotice.textContent = "Credencial copiada. Guárdala en el gestor de secretos del cliente y limpia el portapapeles cuando termines."; }
    catch { tokenNotice.textContent = "No se pudo usar el portapapeles. Revisa el permiso del navegador antes de que caduque la visualización temporal."; }
  });
  for (const r of ["reader", "contributor"]) { const o = adminEl("option", roleLabel(r)); o.value = r; credRole.append(o); }
  async function loadCreds() {
    const { value } = await adminRequest("/api/admin/service-credentials"); credList.replaceChildren();
    for (const c of value ?? []) {
      const li = adminEl("li", `${c.name} · ${c.state} · caduca ${c.expiresUtc} · ${c.grants.map(g => roleLabel(g.role) + " en " + g.space).join(", ")}`);
      if (c.state === "Active") { const r = adminEl("button", "Revocar", "secondary"); r.type = "button"; r.addEventListener("click", async () => { await adminRequest(`/api/admin/service-credentials/${c.id}/revoke`, {}); await loadCreds(); }); li.append(r); }
      credList.append(li);
    }
  }
  issue.addEventListener("click", async () => {
    clearToken();
    const { status, value } = await adminRequest("/api/admin/service-credentials", { name: credName.value.trim(), expiresInDays: Number(credDays.value), grants: [{ space: credSpace.value.trim(), role: credRole.value }] });
    tokenNotice.textContent = status === 200 ? "Credencial emitida y oculta. Cópiala al gestor de secretos; se retira de esta pantalla en 60 segundos." : (value.error ?? "No se emitió.");
    if (status === 200) { tokenBox.value = value.token; tokenBox.hidden = copyToken.hidden = false; tokenTimer = setTimeout(clearToken, 60000); }
    await loadCreds();
  });
  creds.append(adminEl("p", "Para MCP elige lector y el espacio mínimo necesario. No se concede acceso global automáticamente.", "compact muted"), credName, credRole, credSpace, credDays, issue, tokenNotice, tokenBox, copyToken, credList); await loadCreds();

  // UX-035: actividad con filtros y paginación.
  const activity = section("Actividad");
  const filters = { kind: adminEl("select"), status: adminEl("input"), principal: adminEl("input"), route: adminEl("input"), from: adminEl("input"), to: adminEl("input") };
  filters.from.type = filters.to.type = "datetime-local"; filters.from.setAttribute("aria-label", "Desde"); filters.to.setAttribute("aria-label", "Hasta");
  for (const [v, l] of [["", "todos los tipos"], ["lectura", "lectura"], ["escritura", "escritura"], ["administración", "administración"]]) { const o = adminEl("option", l); o.value = v; filters.kind.append(o); }
  filters.status.placeholder = "estado HTTP"; filters.principal.placeholder = "principal"; filters.route.placeholder = "ruta contiene";
  const rows = adminEl("ul"), more = adminEl("button", "Más antiguos", "secondary"), search = adminEl("button", "Filtrar", "secondary"); more.type = search.type = "button";
  let before = null;
  async function loadActivity(reset) {
    if (reset) { before = null; rows.replaceChildren(); }
    const query = new URLSearchParams({ limit: "50" });
    for (const [k, n] of Object.entries(filters)) if (n.value.trim()) query.set(k, k === "from" || k === "to" ? new Date(n.value).toISOString() : n.value.trim());
    if (before) query.set("before", String(before));
    const { status, value } = await adminRequest("/api/admin/activity?" + query);
    if (status !== 200) { rows.append(adminEl("li", value.error ?? "El diario de actividad no está habilitado (--activity-journal true).", "badge warning")); more.disabled = true; return; }
    for (const r of [...value.items].reverse()) rows.append(adminEl("li", `${r.atUtc} · ${r.principal} · ${r.method} ${r.route} · ${r.status} · ${r.durationMs} ms · ${r.correlationId}`));
    before = value.previousCursor; more.disabled = before === null || before === undefined;
  }
  search.addEventListener("click", () => void loadActivity(true)); more.addEventListener("click", () => void loadActivity(false));
  activity.append(...Object.values(filters), search, rows, more); await loadActivity(true);
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("admin-root")) {
  const root = document.getElementById("admin-root");
  const maintenance = document.getElementById("administration-maintenance");
  let allowed = false, interaction = 0;
  let pending = { hash: location.hash, interaction, source: document.activeElement, initial: true };
  // Observe intent before awaiting capabilities. Late content must not take focus back from the user.
  for (const type of ["keydown", "pointerdown", "touchstart", "wheel"])
    document.addEventListener(type, event => { if (event.isTrusted) interaction++; }, { capture: true, passive: true });
  function followFragment() {
    if (!allowed || !pending) return;
    const request = pending;
    let id; try { id = decodeURIComponent(request.hash.slice(1)); } catch { return; }
    const target = id && document.getElementById(id);
    if (!target || !root.contains(target)) return;
    if (maintenance) maintenance.open = true;
    requestAnimationFrame(() => {
      if (pending !== request) return;
      pending = null;
      const active = document.activeElement;
      if (request.interaction !== interaction || active !== request.source
          || request.initial && request.source !== document.body && request.source !== document.documentElement && !target.contains(request.source)) return;
      const heading = target.matches("h1,h2,h3,h4,h5,h6") ? target : target.querySelector("h1,h2,h3,h4,h5,h6") || target;
      const temporary = !heading.hasAttribute("tabindex");
      if (temporary) {
        heading.setAttribute("tabindex", "-1");
        heading.addEventListener("blur", () => { if (heading.getAttribute("tabindex") === "-1") heading.removeAttribute("tabindex"); }, { once: true });
      }
      heading.focus({ preventScroll: true });
      heading.scrollIntoView({ block: "start", behavior: "instant" });
    });
  }
  new MutationObserver(followFragment).observe(root, { childList: true, subtree: true });
  window.addEventListener("hashchange", () => {
    pending = { hash: location.hash, interaction, source: document.activeElement, initial: false };
    followFragment();
  });
  function begin() {
    allowed = true;
    if (maintenance) maintenance.hidden = false;
    void startAdmin(root).then(followFragment);
    followFragment();
  }
  if (typeof window !== "undefined" && window.ragProduct) void window.ragProduct.then(product => {
    if (product?.can?.advanced) begin();
  });
  else begin();
}
if (typeof module !== "undefined") module.exports = { parseBatchGrants, describePolicyChange, roleLabel };
