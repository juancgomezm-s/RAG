"use strict";
function mcpClientConfiguration(origin, command, variable) {
  let url;
  try { url = new URL(origin); } catch { throw new Error("Indica un origen HTTPS válido."); }
  if (!(url.protocol === "https:" || url.protocol === "http:" && url.hostname === "127.0.0.1")
      || url.username || url.password || url.pathname !== "/" || url.search || url.hash
      || !/^[A-Za-z0-9_]{1,128}$/.test(variable) || !command.trim() || /[\r\n]/.test(command))
    throw new Error("Usa un origen HTTPS sin ruta ni credenciales y el nombre de una variable; HTTP solo admite 127.0.0.1.");
  return { mcpServers: { rag: { command: command.trim(), args: ["--scope", "personal-local", "--rag-web", url.origin, "--token-env", variable, "--protocol", "2025-11-25"] } } };
}
if (typeof document !== "undefined") {
  const form = document.getElementById("mcp-config-form"), output = document.getElementById("mcp-config-output"), status = document.getElementById("mcp-config-status"), copy = document.getElementById("mcp-copy");
  const clear = () => { output.textContent = ""; copy.disabled = true; status.textContent = ""; };
  form.addEventListener("input", clear);
  form.addEventListener("submit", e => {
    e.preventDefault(); clear();
    try {
      output.textContent = JSON.stringify(mcpClientConfiguration(document.getElementById("mcp-origin").value, document.getElementById("mcp-command").value, document.getElementById("mcp-token-env").value), null, 2);
      status.textContent = "Configuración preparada. Todavía no se ha probado la conexión."; copy.disabled = false;
    } catch (error) { status.textContent = error.message; }
  });
  copy.addEventListener("click", async () => {
    try { await navigator.clipboard.writeText(output.textContent); status.textContent = "Configuración copiada sin secretos."; }
    catch { status.textContent = "Selecciona y copia el JSON; el navegador no permitió usar el portapapeles."; }
  });
}
if (typeof module !== "undefined") module.exports = { mcpClientConfiguration };
