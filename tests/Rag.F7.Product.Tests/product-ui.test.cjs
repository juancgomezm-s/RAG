"use strict";
// F7: presentación de respuestas en Preguntar y configuración generada para clientes MCP.
const test = require("node:test"), assert = require("node:assert/strict"), path = require("node:path");
const web = path.join(__dirname, "../../src/Rag.Web/wwwroot");
const { describeTurn, citationPlace } = require(path.join(web, "ask-view.js"));
const { mcpSnippets } = require(path.join(web, "connect-snippets.js"));
const cite = { resultId: "r1", id: "e1", unitPath: "politicas/viaticos.md", page: null, text: "Los viáticos se reportan en 5 días." };

test("una respuesta redactada se presenta con sus fuentes numeradas", () => {
  const v = describeTurn({ state: "Completed", status: "Answered", answer: "En 5 días.", citations: [cite] }, { generation: true });
  assert.equal(v.state, "answer");
  assert.equal(v.title, "Respuesta");
  assert.equal(v.citations[0].n, 1);
  assert.equal(citationPlace(v.citations[0]), "viaticos.md");
});
test("sin generación nunca se promete una respuesta: se muestran pasajes", () => {
  const v = describeTurn({ state: "Completed", status: "Results", answer: null, citations: [cite] }, { generation: false });
  assert.equal(v.state, "passages");
  assert.equal(v.answer, null);
  assert.match(v.title, /^Pasajes encontrados/);
});
test("sin evidencia suficiente se dice así y se muestran los pasajes cercanos", () => {
  const v = describeTurn({ state: "Completed", status: "NoAnswer", answer: null, citations: [cite] }, { generation: true });
  assert.equal(v.state, "passages");
  assert.match(v.title, /No hay evidencia suficiente/);
});
test("sin resultados, fallos, cancelaciones y retenidas se distinguen", () => {
  assert.equal(describeTurn({ state: "Completed", status: "NoResults", citations: [] }).state, "none");
  assert.equal(describeTurn({ state: "Failed", error: "ocupado", citations: [] }).state, "failed");
  assert.equal(describeTurn({ state: "Cancelled", citations: [] }).state, "cancelled");
  assert.equal(describeTurn({ state: "Running", citations: [] }).state, "running");
  const withheld = describeTurn({ state: "Completed", withheld: true, answer: null, citations: [{ ...cite, withheld: true, text: "" }] });
  assert.equal(withheld.state, "withheld");
  assert.equal(withheld.citations[0].withheld, true);
});
test("la respuesta parcial se marca como parcial", () => {
  const v = describeTurn({ state: "Completed", status: "Partial", answer: "Solo una parte.", citations: [cite] }, { generation: true });
  assert.equal(v.state, "partial");
  assert.match(v.title, /parcial/);
});
test("la página se muestra en la ubicación de la cita", () => {
  assert.equal(citationPlace({ document: "manual.pdf", page: 4 }), "manual.pdf, página 4");
});
test("la configuración MCP con token usa la variable de entorno y no incrusta el token en archivos", () => {
  const s = mcpSnippets("https://rag.local:5079/mcp", true);
  assert.match(s.claudeCli, /^claude mcp add --transport http rag https:\/\/rag\.local:5079\/mcp --header "Authorization: Bearer \$env:RAG_MCP_TOKEN"$/);
  assert.equal(JSON.parse(s.claudeJson).mcpServers.rag.headers.Authorization, "Bearer ${RAG_MCP_TOKEN}");
  assert.match(s.codexToml, /bearer_token_env_var = "RAG_MCP_TOKEN"/);
  assert.match(s.setToken, /^setx RAG_MCP_TOKEN "<token>"$/);
});
test("en este equipo sin identidad no hay token", () => {
  const s = mcpSnippets("http://127.0.0.1:5078/mcp", false);
  assert.equal(s.setToken, null);
  assert.equal(JSON.parse(s.claudeJson).mcpServers.rag.headers, undefined);
  assert.doesNotMatch(s.codexToml, /bearer/);
});
test("el menú agrupado abre el grupo de la sección actual y oculta grupos vacíos", () => {
  const { railGroupState } = require(path.join(web, "workbench-nav.js"));
  const links = [{ href: "#revision", hidden: false }, { href: "#campanas", hidden: false }];
  assert.deepEqual(railGroupState(links, "#campanas", "/"), { hidden: false, open: true });
  assert.deepEqual(railGroupState(links, "#consulta", "/"), { hidden: false, open: false });
  assert.equal(railGroupState([{ href: "/admin.html", hidden: true }, { href: "/invitation", hidden: true }], "", "/").hidden, true);
  assert.equal(railGroupState([{ href: "#consulta", hidden: false, current: true }], "", "/").open, true);
  assert.equal(railGroupState([{ href: "#conocimiento", hidden: true }], "#conocimiento", "/").open, false);
});
