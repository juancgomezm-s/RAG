"use strict";
(() => {
  const byId = id => document.getElementById(id);
  const limit = 64 * 1024 * 1024;
  let active = null;
  function node(tag, text) { const e = document.createElement(tag); e.textContent = text; return e; }
  function cancel() { if (active) { active.abort(); active = null; } byId("backup-verify-run").disabled = false; byId("backup-verify-cancel").hidden = true; }
  function render(packet) {
    const r = packet?.result;
    if (packet?.format !== "rag-backup-verification/1" || packet.restored !== false || packet.workspaceChanged !== false
      || typeof r?.valid !== "boolean" || !Number.isSafeInteger(r.fileCount) || r.fileCount < 0
      || !Number.isSafeInteger(r.totalBytes) || r.totalBytes < 0 || !Array.isArray(r.issues)
      || !Array.isArray(r.files) || r.files.length > 400000 || !Array.isArray(r.externalDependencies)
      || !Array.isArray(r.limitations)) throw new Error("Respuesta de verificación no reconocida.");
    const host = byId("backup-verify-result"); host.replaceChildren();
    host.append(node("h4", r.valid ? "Integridad del paquete verificada" : "Paquete no válido"),
      node("p", `${r.fileCount} archivos; ${r.totalBytes} bytes de contenido. No se restauró ni cambió el espacio.`));
    if (r.packageSha256) host.append(node("p", "SHA-256 del paquete: " + r.packageSha256));
    if (r.manifestSha256) host.append(node("p", "SHA-256 del manifiesto: " + r.manifestSha256));
    if (r.createdUtc) host.append(node("p", "Creación declarada: " + r.createdUtc));
    if (r.stateDirectory) host.append(node("p", "Origen declarado del respaldo (no se abre): " + r.stateDirectory));
    for (const issue of r.issues) host.append(node("p", "Incidencia: " + issue.code + (issue.relativePath ? " · " + issue.relativePath : "")));
    const files = node("details", ""); files.append(node("summary", `Archivos del manifiesto (${r.files.length})`));
    for (const file of r.files.slice(0, 2000)) files.append(node("p", `${file.relativePath} · ${file.bytes} bytes · ${file.sha256}`));
    if (r.files.length > 2000) files.append(node("p", `Se muestran los primeros 2000 de ${r.files.length}.`));
    host.append(files, node("h4", "Dependencias externas no incluidas"));
    for (const value of r.externalDependencies) host.append(node("p", String(value)));
    host.append(node("h4", "Límites de esta verificación"));
    for (const value of r.limitations) host.append(node("p", String(value)));
    if (packet.drill) {
      const d = packet.drill;
      if (typeof d.completed !== "boolean" || typeof d.temporaryFilesRemoved !== "boolean" || d.applicationStarted !== false
        || !Number.isSafeInteger(d.filesVerified) || d.filesVerified < 0 || !Number.isSafeInteger(d.bytesVerified) || d.bytesVerified < 0
        || !Number.isSafeInteger(d.elapsedMilliseconds) || d.elapsedMilliseconds < 0 || !Array.isArray(d.issues)) throw new Error("Ensayo no reconocido.");
      host.append(node("h4", d.completed ? "Extracción aislada y relectura verificadas" : "Ensayo aislado incompleto"),
        node("p", `${d.filesVerified} archivos; ${d.bytesVerified} bytes; ${d.elapsedMilliseconds} ms. No es un RTO de servicio.`),
        node("p", d.temporaryFilesRemoved ? "Archivos de ensayo eliminados." : "No se pudo completar la limpieza temporal."));
      for (const issue of d.issues) host.append(node("p", "Incidencia de ensayo: " + issue));
      host.append(node("p", "No se inició la aplicación, no se probaron credenciales ni dependencias externas."));
    }
    host.append(node("p", "Integridad no acredita restauración exitosa, consistencia empresarial, RPO/RTO ni disponibilidad de fuentes externas."));
  }
  async function verify() {
    if (active) return;
    const status = byId("backup-verify-status"), host = byId("backup-verify-result");
    host.replaceChildren();
    const file = byId("backup-verify-file").files?.[0];
    if (!file || file.size === 0 || file.size > limit) { status.textContent = "Selecciona un paquete no vacío de hasta 64 MiB."; return; }
    const controller = new AbortController(); active = controller;
    byId("backup-verify-run").disabled = true; byId("backup-verify-cancel").hidden = false;
    status.textContent = "Subiendo y verificando la copia temporal local…";
    try {
      const response = await fetch(byId("backup-verify-drill")?.checked ? "/api/workspace-backup/drill" : "/api/workspace-backup/verify", { method: "POST", body: file,
        headers: { "Content-Type": "application/octet-stream" }, signal: controller.signal, credentials: "same-origin" });
      if (!response.ok) throw new Error(response.status === 413 ? "El paquete supera el límite de 64 MiB." : response.status === 429 ? "Ya hay otra verificación en curso." : "No fue posible verificar el paquete.");
      const data = await response.json();
      if (active !== controller || controller.signal.aborted) return;
      render(data); status.textContent = data.drill && !data.drill.completed ? "Ensayo incompleto; revisa las incidencias. No se restauró nada." : data.result.valid ? "Verificación terminada. No se restauró nada." : "Verificación terminada con incidencias. No se restauró nada.";
    } catch (error) {
      if (active === controller && !controller.signal.aborted) { host.replaceChildren(); status.textContent = error.message || "Verificación fallida."; }
    } finally { if (active === controller) cancel(); }
  }
  function bind() {
    if (!byId("backup-verify-run")) return;
    byId("backup-verify-run").addEventListener("click", () => void verify());
    byId("backup-verify-cancel").addEventListener("click", () => { cancel(); byId("backup-verify-status").textContent = "Verificación cancelada; no se restauró nada."; });
    window.addEventListener("hashchange", () => { if (active) { cancel(); byId("backup-verify-result").replaceChildren(); byId("backup-verify-status").textContent = "Verificación cancelada al navegar."; } });
  }
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", bind, { once: true }); else bind();
})();
