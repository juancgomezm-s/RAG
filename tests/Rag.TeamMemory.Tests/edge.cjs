'use strict';
// Memoria del equipo en Edge contra la aplicación publicada: node edge.cjs <salida nueva> <aplicación publicada bajo artifacts>
const fs = require('node:fs'), path = require('node:path'), cp = require('node:child_process'), net = require('node:net');
const [directory, application] = process.argv.slice(2), repo = path.resolve(__dirname, '../..'), out = path.resolve(directory || '.'), app = path.resolve(application || '.');
if (!directory || fs.existsSync(out) || !path.relative(path.join(repo, 'artifacts'), app).match(/^[^.]/) || !fs.existsSync(path.join(app, 'Rag.Web.exe'))) throw Error('Usa una salida nueva y una aplicación publicada bajo artifacts.');
fs.mkdirSync(path.join(out, 'fuente'), { recursive: true });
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
const tool = async (name, args) => { const r = await fetch(origin + '/mcp', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ jsonrpc: '2.0', id: ++call, method: 'tools/call', params: { name, arguments: args } }) }); return (await r.json()).result; };

(async () => {
  try {
    const s = net.createServer(); await new Promise((r) => s.listen(0, '127.0.0.1', r)); const port = s.address().port; await new Promise((r) => s.close(r));
    origin = 'http://127.0.0.1:' + port;
    fs.writeFileSync(path.join(out, 'vectores.json'), JSON.stringify({ provider: 'openai-compatible', endpoint: 'http://127.0.0.1:9/', model: 'sintetico', modelRevision: 'sintetico-pruebas-v1', dimensions: 32, batchSize: 8, timeoutSeconds: 5, remote: false }));
    const log = fs.openSync(path.join(out, 'web.log'), 'a');
    web = cp.spawn(path.join(app, 'Rag.Web.exe'), ['--state', path.join(out, 'estado'), '--source', path.join(out, 'fuente'), '--library', 'equipo', '--manage-library', 'true', '--provider', path.join(out, 'vectores.json'), '--port', String(port), '--ui', 'product'], { cwd: app, windowsHide: true, stdio: ['ignore', log, log] });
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

    await cdp('Page.navigate', { url: origin + '/memory.html' }); await until(says('2 entradas.'), 'listado');
    await shot('3-listado');
    await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true });
    await press('Los importes'); await until(says('Historial'), 'detalle'); await wait(200);
    check('cabe en un teléfono', await ev('document.documentElement.scrollWidth <= innerWidth'), await ev('document.documentElement.scrollWidth + " de " + innerWidth'));
    await shot('4-telefono');
    check('sin errores de JavaScript', errors.length === 0, errors.join(' | '));
    console.log(`PASS ${checks} comprobaciones`);
  } catch (e) { console.error(e.message); try { await shot('fallo'); } catch { } process.exitCode = 1; }
  finally { if (ws) { try { await cdp('Browser.close'); } catch { } ws.close(); } await wait(300); await stop(browser); await stop(web); }
})();
