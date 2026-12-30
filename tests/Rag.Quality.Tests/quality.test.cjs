'use strict';
const test = require('node:test'), assert = require('node:assert');
const { qualityProgress, qualityScore, qualityChange, qualityOutdated, qualityPace, qualityWeight } = require('../../src/Rag.Web/wwwroot/quality.js');

test('el avance dice por dónde va', () => {
  assert.equal(qualityProgress({ task: 'busqueda', state: 'Running', part: 'preguntas', done: 3, total: 20 }), 'Midiendo la búsqueda: pregunta 4 de 20.');
  assert.equal(qualityProgress({ task: 'revision', state: 'Running', part: 'textos', done: 1500, total: 12000 }), 'Revisando los documentos: leyendo documentos 1500 de 12.000.');
  assert.equal(qualityProgress({ task: 'revision', state: 'Running', part: 'parecidos', done: 0, total: 0 }), 'Revisando los documentos: buscando repetidos…');
  assert.equal(qualityProgress({ task: 'respuesta', state: 'Stopping', part: '', done: 0, total: 0 }), 'Midiendo la respuesta completa: deteniendo…');
});
test('lo que no se midió no cuenta', () => {
  assert.equal(qualityScore({ right: 18, wrong: 2, unmeasured: 0 }), '18 de 20 preguntas bien');
  assert.equal(qualityScore({ right: 1, wrong: 0, unmeasured: 3 }), '1 de 1 pregunta bien (3 sin medir)');
  assert.equal(qualityScore({ right: 0, wrong: 0, unmeasured: 2 }), 'ninguna pregunta se pudo medir');
});
test('la comparación dice qué cambió', () => {
  const before = { right: 17, wrong: 3 };
  assert.equal(qualityChange({ before, better: 2, worse: 1, changed: ['los documentos publicados', 'la versión de RAG'] }), 'Antes, 17 de 20: 2 mejoran y 1 empeora. Entre las dos cambiaron los documentos publicados y la versión de RAG.');
  assert.equal(qualityChange({ before, better: 0, worse: 0, changed: [] }), 'Antes, 17 de 20: ninguna cambia de resultado.');
  assert.equal(qualityChange({ before: null, better: 0, worse: 0, changed: [] }), '');
});
test('avisa de una medición que ya no vale y dice cuánto tarda', () => {
  assert.equal(qualityOutdated({ outdated: ['los documentos publicados'] }), 'Después de esta medición cambiaron los documentos publicados. Vuelve a medir para saber cómo responde ahora.');
  assert.equal(qualityOutdated({ outdated: [] }), '');
  assert.deepEqual([null, 40, 2340].map(qualityPace), ['', ' · menos de 0,1 s por pregunta', ' · 2,3 s por pregunta']);
});
test('primero lo que empeora', () => {
  const q = (search, answer = null, active = true) => ({ search, answer, active }), r = (outcome, change = 'Same') => ({ outcome, change });
  assert.deepEqual([q(r('mal', 'Worse')), q(r('mal')), q(null), q(r('sin-medir')), q(r('bien')), q(r('bien'), null, false)].map(qualityWeight), [0, 1, 2, 3, 4, 5]);
  assert.equal(qualityWeight(q(r('bien'), r('mal', 'Worse'))), 0);
});
