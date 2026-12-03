"use strict";
// F7-H4: configuración de clientes MCP por HTTP. Lógica pura para probarla con Node.
// .mcp.json y Codex leen el token de la variable de entorno RAG_MCP_TOKEN; la orden de terminal lo copia al registrarlo.
function mcpSnippets(url, withToken) {
  const name = "rag";
  const variable = "RAG_MCP_TOKEN";
  const header = withToken ? ` --header "Authorization: Bearer $env:${variable}"` : "";
  const claudeCli = `claude mcp add --transport http ${name} ${url}${header}`;
  const claudeJson = JSON.stringify({ mcpServers: { [name]: withToken
    ? { type: "http", url, headers: { Authorization: "Bearer ${" + variable + "}" } }
    : { type: "http", url } } }, null, 2);
  const codexToml = [`[mcp_servers.${name}]`, `url = "${url}"`].concat(withToken ? [`bearer_token_env_var = "${variable}"`] : []).join("\n");
  const setToken = withToken ? `setx ${variable} "<token>"` : null;
  return { variable, claudeCli, claudeJson, codexToml, setToken };
}
if (typeof module !== "undefined") module.exports = { mcpSnippets };
