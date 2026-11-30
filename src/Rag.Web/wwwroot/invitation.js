"use strict";
// F5 UX-H8: la cuenta invitada ve y acepta sus invitaciones. Solo esta página y su API exigen únicamente identidad Windows.
function acceptOutcome(status, body) {
  if (status === 200) return { ok: true, message: body.notice ?? "Invitación aceptada." };
  if (status === 410) return { ok: false, message: body.error ?? "La invitación caducó y no concede acceso." };
  if (status === 409) return { ok: false, message: body.error ?? "La invitación ya no está pendiente." };
  if (status === 404) return { ok: false, message: "La invitación no existe o es para otra cuenta." };
  return { ok: false, message: typeof classifyOutcome === "function" ? classifyOutcome(status, body).message : (body.error ?? "Error.") };
}
/** Quién la emitió (nombre de cuenta si se conoce) y sus fechas, sin doble punto final cuando la fecha local ya termina en punto. */
function invitationDetail(i, format) {
  const when = format ?? (d => new Date(d).toLocaleString());
  const text = `Emitida por ${i.createdByName ?? i.createdBy}; caduca ${when(i.expiresUtc)}${i.accessExpiresUtc ? `; el acceso vence ${when(i.accessExpiresUtc)}` : ""}`;
  return text.endsWith(".") ? text : text + ".";
}
function vEl(tag, text, cls) { const n = document.createElement(tag); if (text !== undefined && text !== null) n.textContent = text; if (cls) n.className = cls; return n; }
async function startInvitation(root) {
  const status = vEl("p", "", "compact"); status.setAttribute("role", "status"); root.append(status);
  const listBox = vEl("div"); root.append(listBox);
  const labels = { Pending: "pendiente", Accepted: "aceptada", Cancelled: "cancelada", Expired: "caducada" };
  async function load() {
    const r = await fetch("/api/invitations/mine", { cache: "no-store" }).catch(() => null);
    const value = r ? await r.json().catch(() => ({})) : {};
    listBox.replaceChildren();
    if (!r || r.status !== 200) { listBox.append(vEl("p", value.error ?? "No se pudieron leer tus invitaciones.", "badge warning")); return; }
    listBox.append(vEl("p", `Cuenta: ${value.name}`, "compact muted"));
    if (!value.items.length) listBox.append(vEl("p", "No tienes invitaciones.", "compact"));
    for (const i of value.items) {
      const card = vEl("article", null, "invitation-card");
      card.append(vEl("p", `${i.role === "contributor" ? "Contribuidor" : "Lector"} en ${i.space === "*" ? "todos los espacios" : i.space} · ${labels[i.state] ?? i.state}`),
        vEl("p", invitationDetail(i), "compact muted"));
      if (i.state === "Pending") {
        const accept = vEl("button", "Aceptar", "primary"); accept.type = "button";
        accept.addEventListener("click", async () => {
          accept.disabled = true;
          const a = await fetch(`/api/invitations/${encodeURIComponent(i.id)}/accept`, { method: "POST", headers: { "Content-Type": "application/json" }, body: "{}" }).catch(() => null);
          const out = a ? acceptOutcome(a.status, await a.json().catch(() => ({}))) : { ok: false, message: "No se sabe si la aceptación llegó; recarga para ver el estado." };
          status.textContent = out.message; await load();
        });
        card.append(accept);
      }
      listBox.append(card);
    }
  }
  await load();
}
if (typeof document !== "undefined" && document.getElementById && document.getElementById("invitation-root")) void startInvitation(document.getElementById("invitation-root"));
if (typeof module !== "undefined") module.exports = { acceptOutcome, invitationDetail };
