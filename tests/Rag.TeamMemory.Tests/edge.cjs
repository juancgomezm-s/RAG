'use strict';
// Memoria del equipo en Edge contra la aplicación publicada: node edge.cjs <salida nueva> <aplicación publicada bajo artifacts>
const fs = require('node:fs'), path = require('node:path'), cp = require('node:child_process'), net = require('node:net'), http = require('node:http');
const [directory, application] = process.argv.slice(2), repo = path.resolve(__dirname, '../..'), out = path.resolve(directory || '.'), app = path.resolve(application || '.');
if (!directory || fs.existsSync(out) || !path.relative(path.join(repo, 'artifacts'), app).match(/^[^.]/) || !fs.existsSync(path.join(app, 'Rag.Web.exe'))) throw Error('Usa una salida nueva y una aplicación publicada bajo artifacts.');
fs.mkdirSync(path.join(out, 'fuente'), { recursive: true }); fs.mkdirSync(path.join(out, 'codigo/src'), { recursive: true });
// Vectores sintéticos: cada palabra suma en una posición, así lo parecido queda cerca sin ningún modelo.
const vector = (text) => { const v = Array(32).fill(0.01); for (const w of text.toLowerCase().match(/[\p{L}\d]{4,}/gu) ?? []) { let h = 7; for (const c of w.slice(0, 6)) h = (h * 31 + c.charCodeAt(0)) % 32; v[h]++; } const size = Math.hypot(...v); return v.map((x) => x / size); };
const provider = http.createServer((q, s) => { let body = ''; q.on('data', (d) => body += d); q.on('end', () => { const input = body ? [JSON.parse(body).input].flat() : []; s.setHeader('Content-Type', 'application/json'); s.end(JSON.stringify({ object: 'list', model: 'sintetico', data: input.map((t, index) => ({ object: 'embedding', index, embedding: vector(t) })), usage: { prompt_tokens: 1, total_tokens: 1 } })); }); });
const wait = (ms) => new Promise((r) => setTimeout(r, ms)), began = Date.now();
let checks = 0, web, browser, ws, id = 0, origin; const pending = new Map(), errors = [];
const check = (name, pass, detail) => { if (!pass) throw Error('FAIL ' + name + (detail ? ' · ' + detail : '')); checks++; console.log('PASS ' + ((Date.now() - began) / 1000).toFixed(1).padStart(5) + ' s ' + name + (detail ? ' · ' + detail : '')); };
const cdp = (method, params = {}) => new Promise((resolve, reject) => { const n = ++id, t = setTimeout(() => reject(Error(method + ' sin respuesta')), 30000); pending.set(n, { resolve: (v) => { clearTimeout(t); resolve(v); }, reject: (e) => { clearTimeout(t); reject(e); } }); ws.send(JSON.stringify({ id: n, method, params })); });
const ev = async (expression) => { const r = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: true }); if (r.exceptionDetails) throw Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text); return r.result.value; };
const until = async (expression, name = expression, seconds = 20) => { for (const end = Date.now() + seconds * 1000; Date.now() < end; await wait(50)) if (await ev(expression).catch(() => false)) return; throw Error('Tiempo agotado: ' + name + '\n' + (await ev('document.body.innerText').catch(() => '')).slice(0, 1500)); };
const press = async (text) => { const find = `[...document.querySelectorAll('button')].find((e) => e.textContent.startsWith(${JSON.stringify(text)}) && !e.disabled && e.offsetParent)`; await until(`!!${find}`, 'botón ' + text); await ev(`${find}.click()`); };
const says = (text) => `document.body.innerText.includes(${JSON.stringify(text)})`;
const fill = (selector, value) => ev(`(() => { const e = document.querySelector(${JSON.stringify(selector)}); e.value = ${JSON.stringify(value)}; e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true })); })()`);
const shot = async (name) => fs.writeFileSync(path.join(out, name + '.png'), Buffer.from((await cdp('Page.captureScreenshot', { format: 'png' })).data, 'base64'));
const stop = async (p) => { if (p && p.exitCode === null && p.signalCode === null) { p.kill(); await new Promise((r) => p.once('exit', r)); } };
let call = 0;
const propose = async (name, args) => { const r = await fetch(origin + '/mcp', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ jsonrpc: '2.0', id: ++call, method: 'tools/call', params: { name, arguments: args } }) }); return (await r.json()).result; };
// Un agente propone y su persona dice que sí en la conversación.
const tool = async (name, args) => { const first = await propose(name, args), made = first.structuredContent?.propuesta; return name === 'actualizar-contexto' && made ? propose(name, { propuesta: made.id, aprobada: true }) : first; };

(async () => {
  try {
    const s = net.createServer(); await new Promise((r) => s.listen(0, '127.0.0.1', r)); const port = s.address().port; await new Promise((r) => s.close(r));
    origin = 'http://127.0.0.1:' + port; await new Promise((r) => provider.listen(0, '127.0.0.1', r));
    const source = path.join(out, 'codigo/src/Cierre.cs'); fs.writeFileSync(source, 'void Cierre()\n{\n    total = Math.Round(suma);\n}\n');
    fs.writeFileSync(path.join(out, 'vectores.json'), JSON.stringify({ provider: 'openai-compatible', endpoint: 'http://127.0.0.1:' + provider.address().port, model: 'sintetico', modelRevision: 'sintetico-pruebas-v1', dimensions: 32, batchSize: 8, timeoutSeconds: 30, remote: false, verifyModel: false }));
    const log = fs.openSync(path.join(out, 'web.log'), 'a');
    web = cp.spawn(path.join(app, 'Rag.Web.exe'), ['--state', path.join(out, 'estado'), '--source', path.join(out, 'fuente'), '--library', 'equipo', '--manage-library', 'true', '--provider', path.join(out, 'vectores.json'), '--code-root', path.join(out, 'codigo'), '--port', String(port), '--ui', 'product'], { cwd: app, windowsHide: true, stdio: ['ignore', log, log] });
    for (let i = 0; ; i++) { if (web.exitCode !== null || i > 300) throw Error('La aplicación no respondió'); try { if ((await fetch(origin + '/')).ok) break; } catch { } await wait(100); }
    const profile = path.join(out, 'perfil'), edge = path.join(process.env['ProgramFiles(x86)'] || process.env.ProgramFiles, 'Microsoft/Edge/Application/msedge.exe');
    browser = cp.spawn(edge, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--remote-debugging-address=127.0.0.1', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore', windowsHide: true });
    const active = path.join(profile, 'DevToolsActivePort'); for (let i = 0; i < 200 && !fs.existsSync(active); i++) await wait(100);
    const tabs = await (await fetch('http://127.0.0.1:' + fs.readFileSync(active, 'utf8').split('\n')[0] + '/json/list')).json();
    ws = new WebSocket(tabs.find((t) => t.type === 'page').webSocketDebuggerUrl); await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    ws.onmessage = (e) => { const m = JSON.parse(e.data), p = pending.get(m.id); if (p) { pending.delete(m.id); m.error ? p.reject(Error(m.error.message)) : p.resolve(m.result); } else if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.exception?.description); };
    for (const domain of ['Page', 'Runtime', 'DOM', 'Network']) await cdp(domain + '.enable');
    await cdp('Emulation.setDeviceMetricsOverride', { width: 1440, height: 1000, deviceScaleFactor: 1, mobile: false });

    await cdp('Page.navigate', { url: origin + '/memory.html' });
    await until(says('Todavía no hay nada anotado'), 'pantalla vacía');
    check('la pantalla está en el menú y explica cómo empezar', await ev(`document.querySelector('nav [aria-current=page]').textContent === 'Memoria del equipo'`));

    // Alta con evidencias.
    await press('Nueva entrada');
    await until(`document.activeElement?.textContent === 'Nueva entrada'`, 'foco en el formulario');
    await fill('#entry-project', 'Pagos'); await fill('#entry-kind', 'decision'); await fill('#entry-title', 'Los importes van en céntimos');
    await fill('#entry-body', 'Se guardan como enteros.\n<b>Sin decimales</b>'); await fill('#entry-level', 'componente'); await fill('#entry-key', 'src/Pagos');
    await fill('#entry-evidence', 'codigo src/Pagos/Importe.cs:12 @a1b2c3 — tipo entero\nenlace https://ejemplo.test/acta'); await fill('#entry-author', 'Marta');
    await press('Guardar'); await until(says('Guardado.'), 'guardada');
    check('una persona crea una decisión con evidencias', await ev(says('Componente: src/Pagos')) && await ev(says('src/Pagos/Importe.cs:12 @a1b2c3 — tipo entero')) && await ev(`document.querySelector('.memory-evidence a').href === 'https://ejemplo.test/acta'`));
    check('el texto se muestra como texto', await ev(says('<b>Sin decimales</b>')) && await ev(`!document.querySelector('.memory-body b')`) && await ev(says('Marta (nombre declarado)')));
    await shot('1-entrada');

    // Un agente la encuentra por el archivo y la cambia mientras la persona edita.
    const found = await tool('consultar-contexto', { proyecto: 'Pagos', alcance: 'archivo', clave: 'src/Pagos/Cierre.cs' }), entry = found.structuredContent.entradas[0];
    check('un agente encuentra la entrada por el archivo en el que trabaja', entry.titulo === 'Los importes van en céntimos' && entry.revision === 1);
    await press('Cambiar'); await until(`!!document.querySelector('#entry-reason')`);
    await fill('#entry-body', 'Texto de la persona'); await fill('#entry-reason', 'aclaración');
    const byAgent = await tool('actualizar-contexto', { id: entry.id, revision: 1, cuerpo: 'Texto del agente', agente: 'Codex' });
    check('el agente guarda su cambio', !byAgent.isError);
    await press('Guardar'); await until(says('no se guardó nada'), 'aviso de conflicto');
    check('el choque enseña la versión actual y conserva lo escrito', await ev(says('Texto del agente')) && await ev(`document.querySelector('#entry-body').value === 'Texto de la persona' && document.querySelector('#entry-reason').value === 'aclaración'`));
    await shot('2-choque');
    await press('Guardar'); await until(says('Historial: 3 revisiones'), 'guardada sobre la actual');
    await ev(`document.querySelector('details').open = true`);
    check('el historial conserva la versión del agente', await ev(says('Texto del agente')) && await ev(says('sin identificar con Codex')));

    // Listado, filtros y cierre.
    await tool('actualizar-contexto', { proyecto: 'Pagos', tipo: 'tarea', titulo: 'Revisar el informe de cierre', cuerpo: 'Falta el redondeo.' });
    await tool('actualizar-contexto', { proyecto: 'Catálogo', tipo: 'hallazgo', titulo: 'Los precios llegan sin impuesto' });
    await cdp('Page.navigate', { url: origin + '/memory.html' }); await until(says('3 entradas.'), 'listado');
    await fill('#memory-project', 'Pagos'); await until(says('2 entradas.'), 'filtro de proyecto');
    await fill('#memory-words', 'redondear informes'); await press('Buscar'); await until(says('1 entrada.'), 'búsqueda');
    check('filtra por proyecto y busca por palabras', await ev(`document.querySelector('.memory-entry h2').textContent === 'Revisar el informe de cierre'`));
    await press('Revisar el informe'); await press('Cambiar'); await fill('#entry-status', 'hecha'); await press('Guardar'); await until(says('Historial: 2 revisiones'), 'tarea hecha');
    await until(says('1 cerradas sin mostrar'), 'cerrada fuera de la lista');
    await ev(`document.querySelector('#memory-closed').click()`); await until(`document.querySelectorAll('.memory-entry').length === 1`, 'cerradas visibles');
    check('lo cerrado se oculta y se puede ver', true);
    const text = await (await fetch(origin + '/api/team-memory/export')).text();
    check('se descarga completa', text.includes('Los precios llegan sin impuesto') && text.includes('Revisar el informe'));
    await press('Borrar del todo'); await press('Sí, borrar'); await until(says('Entrada borrada.'), 'borrada');
    check('borrar pide confirmación', !(await tool('consultar-contexto', { proyecto: 'Pagos', incluirCerradas: true })).content[0].text.includes('Revisar el informe'));

    // Conectar un cliente nombra las herramientas nuevas.
    await cdp('Page.navigate', { url: origin + '/connect.html' }); await until(says('actualizar-contexto'), 'herramientas');
    check('la pantalla de conexión nombra las herramientas nuevas', await ev(says('Todas son de solo lectura salvo actualizar-contexto')));

    // Una respuesta trae lo que el equipo anotó, y un dato mal puesto se corrige desde su fuente.
    const post = async (route, body) => { const r = await fetch(origin + route, { method: 'POST', headers: { 'Content-Type': 'application/json', Origin: origin }, body: JSON.stringify(body ?? {}) }), v = await r.json().catch(() => ({})); if (!r.ok) throw Error(route + ' ' + r.status + ' ' + JSON.stringify(v)); return v; };
    const publish = async (text) => {
      fs.writeFileSync(path.join(out, 'fuente/viaticos.md'), text);
      await post('/api/documents/publish', { planId: (await post('/api/documents/plan')).planId, visible: true });
      for (let i = 0; ; i++) { const { publishing } = await (await fetch(origin + '/api/documents/publish/status')).json(); if (publishing?.state === 'Done') break; if (i > 300 || publishing?.state === 'Failed') throw Error('No se publicó: ' + JSON.stringify(publishing)); await wait(100); }
    };
    const ask = async (question) => {
      await cdp('Page.navigate', { url: origin + '/ask.html' }); await until(`!!document.querySelector('#ask-question')`, 'pantalla de preguntas');
      await fill('#ask-question', question); await press('Preguntar'); await until(`!!document.querySelector('.ask-sources > li') && !document.querySelector('.ask-running')`, 'respuesta');
    };
    await publish('# Viáticos\n\nLos viáticos se reportan en 30 días naturales con sus comprobantes.');
    await tool('actualizar-contexto', { proyecto: 'Pagos', tipo: 'hallazgo', titulo: 'Los viáticos se reportan con factura', cuerpo: 'Sin factura los rechaza contabilidad.' });
    await tool('actualizar-contexto', { proyecto: 'Pagos', tipo: 'hallazgo', titulo: 'El cierre redondea', certeza: 'comprobada', evidencias: [{ tipo: 'codigo', referencia: 'src/Cierre.cs:3', texto: 'Math.Round(suma)' }] });
    await ask('¿En cuántos días se reportan los viáticos?'); await until(says('Lo que el equipo ya anotó'), 'notas');
    check('la respuesta trae lo que el equipo anotó', await ev(says('Los viáticos se reportan con factura')) && await ev(says('Sin factura los rechaza')) && await ev(`!document.querySelector('.ask-corrections') && !document.querySelector('.ask-team').innerText.includes('redondea')`));
    await shot('3-notas');
    await ev(`document.querySelector('.ask-correct').click()`); await until(`document.activeElement?.id === 'entry-says'`, 'formulario de corrección');
    check('corregir abre el formulario con su pasaje', await ev(says('30 días naturales')) && await ev(`document.querySelector('#entry-kind').value === 'correccion' && document.querySelector('#entry-evidence').value.startsWith('documento ') && !document.querySelector('#entry-certainty').offsetParent`));
    await fill('#entry-says', '20 días'); await fill('#entry-should', '45 días'); await fill('#entry-body', 'Lo cambió la norma de este año.'); await press('Guardar'); await until(says('palabras exactas'), 'aviso');
    check('avisa si el documento no dice eso', true);
    await shot('4-corregir');
    await fill('#entry-says', '30 días'); await press('Guardar'); await until(says('Guardado.'), 'corrección guardada');
    check('la corrección enseña el antes y el después', await ev(`document.querySelector('.memory-datum del').textContent === '30 días' && document.querySelector('.memory-datum ins').textContent === '45 días'`) && await ev(says('viaticos.md')));
    await ask('¿En cuántos días se reportan los viáticos?'); await until(`!!document.querySelector('.ask-corrections')`, 'corrección en la respuesta');
    check('la siguiente respuesta avisa arriba y junto al pasaje', await ev(says('donde dice «30 días» debe decir «45 días»')) && await ev(`document.querySelector('.ask-corrected').textContent.includes('«45 días»')`));
    await shot('5-corregida');
    const linked = await ev(`document.querySelector('.ask-corrections a').getAttribute('href')`);
    await publish('# Viáticos\n\nLos viáticos se reportan en 45 días naturales con sus comprobantes.');
    await ask('¿En cuántos días se reportan los viáticos?'); await until(says('Lo que el equipo ya anotó'), 'notas'); await wait(200);
    check('al publicar el documento corregido deja de avisar', await ev(`!document.querySelector('.ask-corrections') && !document.querySelector('.ask-corrected')`) && await ev(says('45 días naturales')));
    await cdp('Page.navigate', { url: origin + linked }); await until(says('Historial: 2 revisiones'), 'corrección cerrada');
    check('y la corrección se cerró sola', await ev(`document.querySelector('.memory-detail .memory-meta').textContent.includes('Aplicada')`) && await ev(says('Revisión 2')) && await ev(says('RAG')));

    // Lo que hay que revisar porque el código cambió.
    await ev(`document.querySelector('#memory-review').click()`); await until(says('No hay nada por revisar.'), 'nada por revisar');
    fs.writeFileSync(source, 'void Cierre()\n{\n    total = suma;\n}\n');
    await ev(`document.querySelector('#memory-review').click()`); await until(says('4 entradas.'), 'todas'); await ev(`document.querySelector('#memory-review').click()`); await until(says('1 entrada.'), 'una por revisar');
    await press('El cierre redondea'); await until(says('el archivo ya no dice esto'), 'evidencia cambiada');
    check('una nota sale por revisar cuando cambia su código', await ev(`document.querySelector('.memory-detail .memory-meta').textContent.includes('Por revisar') && document.querySelector('.memory-detail .memory-meta').textContent.includes('Comprobada')`));
    await shot('6-por-revisar');
    await press('Cambiar'); await until(`!!document.querySelector('#entry-certainty')`); await fill('#entry-certainty', 'hipotesis'); await fill('#entry-reason', 'El código cambió'); await press('Guardar'); await until(says('Historial: 2 revisiones'), 'degradada');
    check('se corrige desde la pantalla sin perder el texto citado', await ev(`document.querySelector('.memory-detail .memory-meta').textContent.includes('Hipótesis') && document.querySelector('.memory-evidence code').textContent === 'Math.Round(suma)'`));

    await cdp('Page.navigate', { url: 'about:blank' }); await cdp('Page.navigate', { url: origin + '/memory.html' }); await until(says('4 entradas.'), 'listado');
    await shot('7-listado');

    // Lo que propone un agente se decide en la pantalla.
    const memory = async (hash = '') => { await cdp('Page.navigate', { url: 'about:blank' }); await cdp('Page.navigate', { url: origin + '/memory.html' + hash }); };
    const inside = (title, text) => `(() => { const box = [...document.querySelectorAll('.memory-proposal')].find((e) => e.querySelector('h3').textContent.includes(${JSON.stringify(title)})), b = [...box?.querySelectorAll('button') ?? []].find((e) => e.textContent.startsWith(${JSON.stringify(text)}) && !e.disabled); b?.click(); return !!b; })()`;
    const trips = (await tool('consultar-contexto', { proyecto: 'Pagos', consulta: 'viáticos con factura' })).structuredContent.entradas[0];
    await propose('actualizar-contexto', { proyecto: 'Pagos', tipo: 'hallazgo', titulo: 'El importe va en céntimos', cuerpo: 'Visto en la carga.', agente: 'Codex' });
    await propose('actualizar-contexto', { id: trips.id, revision: 1, cuerpo: 'Sin factura los rechaza contabilidad.\nUn recibo no basta.', agente: 'Claude Code', motivo: 'lo confirmó contabilidad' });
    await memory(); await until(says('2 propuestas por decidir'), 'propuestas');
    check('las propuestas esperan arriba y en el menú', await ev(`document.querySelector('.rail-count').firstChild.textContent === '2' && !document.querySelector('#memory-list').innerText.includes('El importe va')`));
    check('enseña el antes, el después y lo parecido', await ev(says('Un recibo no basta.')) && await ev(`[...document.querySelectorAll('.memory-changes ins')].some((e) => e.textContent.endsWith('Un recibo no basta.')) && document.querySelector('.memory-proposal .warning').innerText.includes('Los importes van en céntimos')`) && await ev(says('lo confirmó contabilidad')));
    await shot('10-propuestas');
    await ev(inside('El importe va', 'Descartar')); await until(says('Propuesta descartada.'), 'descartada'); await until(says('1 propuesta por decidir'), 'queda una');
    await ev(inside('Los viáticos', 'Aprobar')); await until(says('Propuesta guardada'), 'aprobada');
    check('al decidirlas desaparecen', await ev(`!document.querySelector('.memory-proposal') && !document.querySelector('.rail-count')`));
    await memory('#entrada=' + trips.id); await until(says('Historial: 2 revisiones'), 'entrada aprobada');
    check('la entrada dice quién la propuso y quién la aprobó', await ev(says('sin identificar con Claude Code · aprobada por Marta (nombre declarado)')));

    // Volver a una versión anterior.
    await ev(`document.querySelector('.memory-detail details').open = true`); await press('Volver a esta versión'); await until(`document.activeElement?.id === 'return-reason'`, 'motivo');
    await press('Sí, volver'); await until(says('Explica en «motivo»'), 'pide el motivo'); await fill('#return-reason', 'El recibo sí basta'); await press('Sí, volver'); await until(says('Se volvió a la revisión 1.'), 'vuelta atrás');
    check('volver atrás conserva el historial', await ev(says('Historial: 3 revisiones')) && await ev(`!document.querySelector('.memory-detail > .memory-body').textContent.includes('recibo')`));

    // Una propuesta que se quedó atrás se revisa sobre la versión actual.
    await propose('actualizar-contexto', { id: trips.id, revision: 3, titulo: 'Los viáticos se reportan con factura o recibo', agente: 'Codex' });
    await tool('actualizar-contexto', { id: trips.id, revision: 3, cuerpo: 'Contabilidad los rechaza sin factura.', agente: 'Claude Code' });
    await memory(); await until(says('La entrada cambió después de esta propuesta'), 'atrasada');
    check('una propuesta atrasada no se puede aprobar', await ev(`document.querySelector('.memory-accept').disabled`));
    await press('Revisar con la versión actual'); await until(`document.querySelector('#entry-title')?.value === 'Los viáticos se reportan con factura o recibo'`, 'formulario con la propuesta');
    await press('Guardar'); await until(says('Guardado.'), 'guardada'); await until(`!document.querySelector('.memory-proposal')`, 'propuesta retirada');
    check('se guarda editada y la propuesta se retira', await ev(says('Historial: 5 revisiones')));

    // Una nota que ya existe.
    await press('Nueva entrada'); await until(`!!document.querySelector('#entry-title')`); await fill('#entry-project', 'Pagos'); await fill('#entry-title', 'El importe va en céntimos'); await press('Guardar');
    await until(says('Ya hay notas parecidas y no se guardó nada'), 'aviso de parecida');
    check('avisa de la nota parecida sin perder lo escrito', await ev(`document.querySelector('#entry-title').value === 'El importe va en céntimos' && document.querySelector('.memory-form a[target=_blank]').textContent === 'Los importes van en céntimos'`));
    await shot('11-parecida');
    await press('Guardar de todas formas'); await until(says('Historial: 1 revisión'), 'guardada aparte');

    // Retomar.
    await press('Nueva entrada'); await until(`!!document.querySelector('#entry-title')`); await fill('#entry-project', 'Pagos'); await fill('#entry-kind', 'tarea'); await fill('#entry-title', 'Migrar los importes antiguos'); await fill('#entry-status', 'en-curso');
    check('una tarea dice en qué quedó', await ev(`!!document.querySelector('#entry-progress').offsetParent && !document.querySelector('#entry-certainty').offsetParent`));
    await fill('#entry-progress', 'Hecho 2024.\nSigue 2025.'); await press('Guardar'); await until(says('Guardado.'), 'tarea guardada');
    await tool('actualizar-contexto', { proyecto: 'Pagos', tipo: 'tarea', estado: 'en-curso', titulo: 'Probar la carga nocturna', quedo: 'Falla en el lote 3: revisar el tiempo de espera.', agente: 'Codex' });
    await memory(); await until(`!!document.querySelector('#resume-own')`, 'para retomar');
    check('al volver se ve lo propio, lo de los demás y lo que cambió', await ev(`document.querySelector('#resume-own').innerText.includes('Migrar los importes antiguos') && document.querySelector('#resume-own').innerText.includes('Sigue 2025.') && document.querySelector('#resume-others').innerText.includes('Falla en el lote 3') && document.querySelector('#resume-changes').innerText.includes('Nueva: Probar la carga nocturna') && document.querySelectorAll('#resume-changes li').length === 1`));
    await shot('12-retomar');
    const greeted = await (await fetch(origin + '/mcp', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18' } }) })).json();
    check('un agente que se conecta sabe que hay algo que retomar', greeted.result.instructions.includes('Ahora hay 2 tareas en curso.') && (await tool('consultar-contexto', { retomar: true, agente: 'Codex' })).content[0].text.includes('Quedó: Falla en el lote 3'));
    await propose('actualizar-contexto', { id: trips.id, revision: 5, cuerpo: 'Contabilidad los rechaza sin factura, y la factura tiene que estar a nombre de la empresa.', agente: 'Codex' });
    await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true });
    await memory(); await until(says('1 propuesta por decidir'), 'propuesta en el teléfono'); await until(`!!document.querySelector('#resume-own')`, 'retomar en el teléfono');
    check('las propuestas caben en un teléfono', await ev('document.documentElement.scrollWidth <= 390')); await ev(`document.querySelector('.memory-proposals').scrollIntoView()`); await shot('13-telefono-propuestas');
    await press('Los importes'); await until(says('Historial'), 'detalle'); await wait(200);
    check('cabe en un teléfono', await ev('document.documentElement.scrollWidth <= 390'), await ev('document.documentElement.scrollWidth + " de " + innerWidth'));
    await shot('8-telefono');
    await ask('¿En cuántos días se reportan los viáticos?'); await until(says('Lo que el equipo ya anotó'), 'notas en el teléfono'); check('las notas caben en un teléfono', await ev('document.documentElement.scrollWidth <= 390')); await shot('9-telefono-notas');
    check('sin errores de JavaScript', errors.length === 0, errors.join(' | '));
    console.log(`PASS ${checks} comprobaciones`);
  } catch (e) { console.error(e.message); try { await shot('fallo'); } catch { } process.exitCode = 1; }
  finally { if (ws) { try { await cdp('Browser.close'); } catch { } ws.close(); } await wait(300); await stop(browser); await stop(web); provider.close(); provider.closeAllConnections(); }
})();
