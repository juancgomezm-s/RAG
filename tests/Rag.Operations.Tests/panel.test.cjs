'use strict';
const test = require('node:test'), assert = require('node:assert');
const { upkeepBytes, upkeepProgress } = require('../../src/Rag.Web/wwwroot/upkeep.js');

test('los tamaños se leen de un vistazo', () => {
  assert.equal(upkeepBytes(0), '0 bytes'); assert.equal(upkeepBytes(1023), '1023 bytes'); assert.equal(upkeepBytes(1536), '1,5 KiB');
  assert.equal(upkeepBytes(256 * 1048576), '256 MiB'); assert.equal(upkeepBytes(4.25 * 1073741824), '4,3 GiB'); assert.equal(upkeepBytes(2 ** 50), '1024 TiB');
});
test('el avance dice qué se está haciendo', () => {
  assert.equal(upkeepProgress({ task: 'comprobar', state: 'Running', progress: null }), 'Comprobar la biblioteca…');
  assert.equal(upkeepProgress({ task: 'comprobar', state: 'Running', progress: { part: 'originales', done: 300, total: 900 } }), 'Comprobar la biblioteca: copia de los documentos publicados, 300 de 900.');
  assert.equal(upkeepProgress({ task: 'medir', state: 'Running', progress: { part: 'espacio', done: 40000, total: 0 } }), 'Medir el espacio: archivos, 40.000…');
  assert.equal(upkeepProgress({ task: 'medir', state: 'Stopping', progress: null }), 'Medir el espacio: deteniendo…');
});
