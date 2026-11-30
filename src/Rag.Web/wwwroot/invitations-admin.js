"use strict";
// F5 UX-H8: invitaciones (UX-007), administración. Lote mixto con resultado por entrada, estado, caducidad y cancelación.
/** Una línea por invitación: cuenta, rol, espacio[, caducidad del acceso ISO]. */
function parseInvitations(text) {
  const entries = [], errors = [];
  String(text ?? "").split(/\r?\n/).forEach((raw, i) => {
    const line = raw.trim(); if (!line || line.startsWith("#")) return;
    const parts = line.split(",").map(p => p.trim());
    if (parts.length < 3 || parts.length > 4 || parts.slice(0, 3).some(p => !p)) { errors.push(`Línea ${i + 1}: usa cuenta, rol, espacio[, caducidad del acceso].`); return; }
    const entry = { principal: parts[0], role: parts[1], space: parts[2] }; if (parts[3]) entry.accessExpiresUtc = parts[3]; entries.push(entry);
  });
  return { entries, errors };
}
const invitationStateLabel = { Pending: "pendiente", Accepted: "aceptada", Cancelled: "cancelada", Expired: "caducada" };
function iEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
async function iRequest(path, body) {
  let r;
  try { r = await fetch(path, body === undefined ? { cache: "no-store" } : { method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }); }
  catch { return { status: 0, value: {}, message: "No se sabe si la operación llegó al servidor; revisa la lista antes de repetirla." }; }
  const value = await r.json().catch(() => ({}));
  return { status: r.status, value, message: r.ok ? "" : (typeof classifyOutcome === "function" ? classifyOutcome(r.status, value).message : value.error) };
}
async function startInvitationsAdmin(root) {
  const form = iEl("section", null, "panel"), list = iEl("section", null, "panel"), status = iEl("p", "", "compact"); status.setAttribute("role", "status");
  const text = document.createElement("textarea"); text.rows = 6; text.setAttribute("aria-label", "Invitaciones: una por línea");
  text.placeholder = "EQUIPO\\persona, reader, library:manuales\nDOMINIO\\otra, contributor, code:erp, 2027-06-30T00:00:00Z";
  const days = document.createElement("input"); days.type = "number"; days.min = 1; days.max = 30; days.value = 7;
  const daysLabel = iEl("label", "Días hasta que caduque la invitación "); daysLabel.append(days);
  const check = iEl("button", "Revisar", "secondary"), send = iEl("button", "Emitir invitaciones válidas", "primary"), results = iEl("ul", null, "compact");
  check.type = "button"; send.type = "button";
  form.append(iEl("h2", "Invitar"), text, daysLabel, check, send, results); root.append(status, form, list);
  const body = () => { const p = parseInvitations(text.value); return { parsed: p, request: { entries: p.entries, validDays: Number(days.value) } }; };
  const showEntries = (entries) => {
    results.replaceChildren();
    for (const e of entries) results.append(iEl("li", `${e.index + 1}. ${e.principal} · ${e.role} · ${e.space}: ${e.error ?? (e.invitationId ? "invitación emitida" : "válida")}`, e.error ? "badge warning" : "compact"));
  };
  check.addEventListener("click", async () => {
    const { parsed, request } = body(); if (parsed.errors.length) { status.textContent = parsed.errors.join(" "); return; }
    const r = await iRequest("/api/admin/invitations/preview", request); if (r.status !== 200) { status.textContent = r.message; return; }
    showEntries(r.value.entries); status.textContent = `${r.value.valid} válidas, ${r.value.invalid} con errores.`;
  });
  send.addEventListener("click", async () => {
    const { parsed, request } = body(); if (parsed.errors.length) { status.textContent = parsed.errors.join(" "); return; }
    send.disabled = true; const r = await iRequest("/api/admin/invitations/create", request); send.disabled = false;
    if (r.status !== 200) { status.textContent = r.message; return; }
    showEntries(r.value.entries); status.textContent = `${r.value.issued} emitidas, ${r.value.failed} con errores. ${r.value.notice}`; await load();
  });
  async function load() {
    const r = await iRequest("/api/admin/invitations"); list.replaceChildren(iEl("h2", "Invitaciones emitidas"));
    // Sin identidad Windows la API no existe: se explica y no se ofrece un formulario que no puede funcionar.
    if (r.status === 404) { form.hidden = true; list.append(iEl("p", "Las invitaciones necesitan la identidad Windows: arranca la Web con --identity windows y una política de acceso.", "badge warning")); return; }
    if (r.status !== 200) { list.append(iEl("p", r.message, "badge warning")); return; }
    if (!r.value.items.length) list.append(iEl("p", "No hay invitaciones.", "compact muted"));
    for (const i of r.value.items) {
      const row = iEl("article", null, "code-card");
      row.append(iEl("p", `${i.displayName} · ${i.role === "contributor" ? "contribuidor" : "lector"} · ${i.space === "*" ? "todos los espacios" : i.space} · ${invitationStateLabel[i.state] ?? i.state} · caduca ${new Date(i.expiresUtc).toLocaleString()}`));
      if (i.state === "Pending") {
        const cancel = iEl("button", "Cancelar", "secondary"); cancel.type = "button";
        cancel.addEventListener("click", async () => {
          cancel.disabled = true; const c = await iRequest(`/api/admin/invitations/${i.id}/cancel`, {});
          status.textContent = c.status === 200 ? "Invitación cancelada: ya no concede acceso." : c.message; await load();
        });
        row.append(cancel);
      }
      list.append(row);
    }
  }
  await load();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("invitations-admin-root")) void startInvitationsAdmin(document.getElementById("invitations-admin-root"));
if (typeof module !== "undefined") module.exports = { parseInvitations, invitationStateLabel };
