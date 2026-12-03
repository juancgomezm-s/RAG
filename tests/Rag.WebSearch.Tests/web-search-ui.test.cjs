"use strict";
// F8-W: presentación de resultados web en Preguntar y el mantenimiento «Búsqueda web» con la miniguía de Brave.
const test = require("node:test"), assert = require("node:assert/strict"), path = require("node:path");
const web = path.join(__dirname, "../../src/Rag.Web/wwwroot");
const { describeTurn, describeWeb, safeUrl } = require(path.join(web, "ask-view.js"));
test("sin coincidencias en los documentos, la consulta muestra la web aparte y sin enlaces peligrosos", () => {
  const web = { provider: "searxng", providerLabel: "SearXNG interno", status: "results", message: "", trigger: "fallback", retrievedUtc: "2026-12-03T10:15:00Z",
    results: [{ n: 1, title: "Norma", url: "https://bueno.example/a", host: "bueno.example", snippet: "texto" }, { n: 2, title: "Mala", url: "javascript:alert(1)", host: "x" }] };
  const v = describeTurn({ state: "Completed", status: "NoResults", answer: null, citations: [], web });
  assert.equal(v.state, "web");
  assert.equal(v.web.provider, "SearXNG interno");
  assert.equal(v.web.requested, false);
  assert.equal(v.web.retrieved, "2026-12-03 10:15 UTC");
  assert.deepEqual(v.web.results.map((r) => r.n), [1]);
  assert.equal(describeTurn({ state: "Completed", status: "NoResults", citations: [], web: { ...web, status: "failed", results: [] } }).state, "none");
  assert.equal(describeWeb(null), null);
  assert.equal(describeWeb({ ...web, trigger: "requested" }).requested, true);
  assert.equal(safeUrl("data:text/html,x"), null);
  assert.equal(safeUrl("no es url"), null);
  assert.equal(safeUrl("http://a.example/x"), "http://a.example/x");
});

const { webSearchStatus, webSearchBraveGuide, webSearchSafeUrl, webSearchTestView, webSearchSuggestedBraveVariable } = require(path.join(web, "web-search-maintenance-view.js"));
test("biblioteca excluida no ofrece probar aunque el proveedor esté configurado", () => {
  const v=webSearchStatus({enabled:true,libraryAllowed:false,label:"SearXNG",host:"127.0.0.1"});
  assert.equal(v.ready,false);assert.match(v.title,/No permitida/);assert.match(v.detail,/bibliotecas autorizadas/);
});

test("el estado distingue desactivada, sin clave y activa", () => {
  assert.equal(webSearchStatus({ enabled: false }).ready, false);
  const noKey = webSearchStatus({ enabled: true, provider: "brave", label: "Brave Search", external: true, host: "api.search.brave.com", key: { name: "BRAVE_SEARCH_API_KEY", defined: false } });
  assert.equal(noKey.ready, false);
  assert.match(noKey.detail, /BRAVE_SEARCH_API_KEY no está definida/);
  const on = webSearchStatus({ enabled: true, provider: "brave", label: "Brave Search", external: true, host: "api.search.brave.com", key: { name: "K", defined: true } });
  assert.equal(on.ready, true);
  assert.match(on.detail, /salen a api\.search\.brave\.com/);
  assert.match(webSearchStatus({ enabled: true, provider: "searxng", label: "SearXNG", external: false, host: "127.0.0.1" }).detail, /interno/);
});

test("la miniguía de Brave usa el nombre de la variable y nunca pide la clave en pantalla", () => {
  const steps = webSearchBraveGuide({ enabled: false }, null);
  assert.deepEqual(steps.map((s) => s.id), ["cuenta", "variable", "configurar", "probar"]);
  assert.equal(steps[1].variable, webSearchSuggestedBraveVariable);
  assert.match(steps[1].command, /SetEnvironmentVariable\('BRAVE_SEARCH_API_KEY', 'PEGA_AQUI_TU_CLAVE', 'User'\)/);
  assert.match(steps[0].link, /^https:\/\/api-dashboard\.search\.brave\.com\//);
  assert.ok(steps.every((s) => !s.done));
  const active = webSearchBraveGuide({ enabled: true, provider: "brave", key: { name: "MI_CLAVE", defined: true } }, null);
  assert.equal(active[1].variable, "MI_CLAVE");
  assert.deepEqual(active.map((s) => s.done), [true, true, true, false]);
  const probed = webSearchBraveGuide({ enabled: false, probe: { name: "OTRA", defined: true } }, "OTRA");
  assert.equal(probed[1].done, true);
  assert.equal(probed[2].done, false);
});

test("la prueba muestra resultados seguros o el motivo del fallo", () => {
  assert.equal(webSearchSafeUrl("javascript:alert(1)"), null);
  const ok = webSearchTestView({ providerLabel: "Brave Search", status: "results", results: [{ n: 1, title: "A", url: "https://a.example/", host: "a.example" }, { n: 2, url: "data:x" }] });
  assert.equal(ok.title, "Brave Search respondió con 1 resultado");
  assert.equal(ok.results.length, 1);
  const failed = webSearchTestView({ providerLabel: "Brave Search", status: "failed", message: "Brave Search rechazó la clave o el acceso (401).", results: [] });
  assert.equal(failed.ok, false);
  assert.match(failed.message, /401/);
  assert.equal(webSearchTestView({ provider: "brave", status: "empty", message: "no encontró resultados", results: [] }).ok, true);
});
