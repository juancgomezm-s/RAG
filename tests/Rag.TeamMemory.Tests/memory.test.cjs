"use strict";
const test = require("node:test"), assert = require("node:assert/strict");
const { parseEvidence, formatEvidence, memoryAuthor, memoryApproval, memoryPlace } = require("../../src/Rag.Web/wwwroot/memory.js");
test("las evidencias se leen y se escriben igual", () => {
  const list = [{ tipo: "codigo", referencia: "src/A.cs:4", revision: "a1b2", nota: "aquí — y allí" }, { tipo: "enlace", referencia: "https://ejemplo.test/@equipo/x", revision: null, nota: null }, { tipo: "prueba", referencia: "npm test @web: 4 bien", revision: null, nota: null }];
  assert.deepEqual(parseEvidence(formatEvidence(list)), list);
  assert.deepEqual(parseEvidence("\n Código src/B.cs \n"), [{ tipo: "codigo", referencia: "src/B.cs", revision: null, nota: null }]);
  const quoted = [{ tipo: "codigo", referencia: "src/A.cs:4", revision: "a1", nota: "aquí", texto: "lista[\"«x»\"] — y @b" }, { tipo: "codigo", referencia: "src/B.cs", revision: null, nota: null, texto: "return a;" }];
  assert.deepEqual(parseEvidence(formatEvidence(quoted)), quoted);
  assert.deepEqual(parseEvidence("enlace https://ejemplo.test/«a»")[0].referencia, "https://ejemplo.test/«a»");
  assert.throws(() => parseEvidence("informe.pdf"), /Empieza cada evidencia/);
});
test("quién aprobó", () => {
  assert.equal(memoryApproval(null), "");
  assert.equal(memoryApproval({ nombre: "Ana", comprobado: true, declarada: false }), " · aprobada por Ana");
  assert.equal(memoryApproval({ nombre: "Ana", comprobado: false, declarada: false }), " · aprobada por Ana (nombre declarado)");
  assert.equal(memoryApproval({ nombre: "sin identificar", comprobado: false, declarada: false }), " · aprobada en la pantalla");
  assert.equal(memoryApproval({ nombre: "Ana", comprobado: false, declarada: true }), " · aprobación declarada por el agente");
});
test("autor y lugar", () => {
  assert.equal(memoryAuthor({ nombre: "Ana", comprobado: true, agente: null }), "Ana");
  assert.equal(memoryAuthor({ nombre: "Ana", comprobado: false, agente: "Codex" }), "Ana (nombre declarado) con Codex");
  assert.equal(memoryPlace({ alcance: "proyecto" }), "Todo el proyecto");
});
