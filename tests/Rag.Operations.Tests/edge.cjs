'use strict';
// Uso y mantenimiento en Edge contra la aplicación publicada: node edge.cjs <salida nueva> <aplicación publicada bajo artifacts>
const fs = require('node:fs'), path = require('node:path'), cp = require('node:child_process'), net = require('node:net'), http = require('node:http');
const [directory, application] = process.argv.slice(2), repo = path.resolve(__dirname, '../..'), out = path.resolve(directory || '.'), app = path.resolve(application || '.');
if (!directory || fs.existsSync(out) || !path.relative(path.join(repo, 'artifacts'), app).match(/^[^.]/) || !fs.existsSync(path.join(app, 'Rag.Web.exe'))) throw Error('Usa una salida nueva y una aplicación publicada bajo artifacts');
const source = path.join(out, 'fuente'), state = path.join(out, 'estado'); fs.mkdirSync(source, { recursive: true });
const wait = (ms) => new Promise((r) => setTimeout(r, ms)), began = Date.now(), pending = new Map(), errors = [];
let checks = 0, calls = 0, texts = 0, web, browser, ws, id = 0, origin, port;
const check = (name, pass, detail) => { if (!pass) throw Error('FAIL ' + name + (detail ? ' · ' + detail : '')); checks++; console.log('PASS ' + ((Date.now() - began) / 1000).toFixed(1).padStart(5) + ' s ' + name + (detail ? ' · ' + detail : '')); };
const vector = (text) => { const v = Array(32).fill(0.01); for (const t of text.toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? []) { let h = 7; for (const c of t) h = (h * 31 + c.charCodeAt(0)) >>> 0; v[h % 32] += 1; } const n = Math.hypot(...v); return v.map((x) => x / n); };
const provider = http.createServer((q, s) => { let body = ''; q.on('data', (d) => body += d); q.on('end', () => { const input = [JSON.parse(body).input].flat(); calls++; texts += input.length; s.setHeader('Content-Type', 'application/json'); s.end(JSON.stringify({ object: 'list', model: 'sintetico', data: input.map((t, index) => ({ object: 'embedding', index, embedding: vector(t) })), usage: { prompt_tokens: 1, total_tokens: 1 } })); }); });
const cdp = (method, params = {}) => new Promise((resolve, reject) => { const n = ++id, t = setTimeout(() => reject(Error(method + ' sin respuesta')), 30000); pending.set(n, { resolve: (v) => { clearTimeout(t); resolve(v); }, reject: (e) => { clearTimeout(t); reject(e); } }); ws.send(JSON.stringify({ id: n, method, params })); });
const ev = async (expression) => { const r = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: true }); if (r.exceptionDetails) throw Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text); return r.result.value; };
const until = async (expression, name = expression, seconds = 40) => { for (const end = Date.now() + seconds * 1000; Date.now() < end; await wait(60)) if (await ev(expression).catch(() => false)) return; throw Error('Tiempo agotado: ' + name + '\n' + (await ev('document.body.innerText').catch(() => '')).slice(0, 1500)); };
const button = (text) => `[...document.querySelectorAll('button')].find((e) => e.textContent.startsWith(${JSON.stringify(text)}) && !e.disabled)`;
const press = async (text) => { await until(`!!${button(text)}`, 'botón ' + text); await ev(`${button(text)}.click()`); };
const says = (text) => `document.body.innerText.includes(${JSON.stringify(text)})`;
const shot = async (name) => fs.writeFileSync(path.join(out, name + '.png'), Buffer.from((await cdp('Page.captureScreenshot', { format: 'png' })).data, 'base64'));
const open = async (page) => { await cdp('Page.navigate', { url: origin + page }); };
const fill = (selector, value) => ev(`(() => { const e = document.querySelector(${JSON.stringify(selector)}); e.value = ${JSON.stringify(value)}; e.dispatchEvent(new Event('input', { bubbles: true })); })()`);
const post = async (route, body) => { const r = await fetch(origin + route, { method: 'POST', headers: { 'Content-Type': 'application/json', Origin: origin }, body: JSON.stringify(body ?? {}) }); const value = await r.json(); if (!r.ok) throw Error(route + ' ' + r.status + ' ' + JSON.stringify(value)); return value; };
// innerWidth crece con lo que se sale de la pantalla del teléfono: se compara con el ancho pedido.
const fits = (width) => ev(`document.documentElement.scrollWidth <= ${width}`);
async function launch() {
  web = cp.spawn(path.join(app, 'Rag.Web.exe'), ['--state', state, '--source', source, '--library', 'cargas', '--manage-library', 'true', '--provider', path.join(out, 'vectores.json'), '--port', String(port), '--ui', 'product'],
    { cwd: app, windowsHide: true, stdio: ['ignore', fs.openSync(path.join(out, 'web.log'), 'a'), fs.openSync(path.join(out, 'web.log'), 'a')] });
  for (let i = 0; i < 200; i++) { if (web.exitCode !== null) throw Error('La aplicación terminó sola'); try { if ((await fetch(origin + '/')).ok) return; } catch { } await wait(100); }
  throw Error('La aplicación no respondió');
}
async function stop(p) { if (p && p.exitCode === null && p.signalCode === null) { p.kill(); await new Promise((r) => p.once('exit', r)); } }
(async () => {
  try {
    for (let i = 0; i < 30; i++) fs.writeFileSync(path.join(source, `nota-${String(i).padStart(2, '0')}.md`), `# Nota ficticia ${i}\n\nContenido propio de la nota ${i}.\n`);
    await new Promise((r) => provider.listen(0, '127.0.0.1', r));
    fs.writeFileSync(path.join(out, 'vectores.json'), JSON.stringify({ provider: 'openai-compatible', endpoint: 'http://127.0.0.1:' + provider.address().port, model: 'sintetico', modelRevision: 'sintetico-pruebas-v1', dimensions: 32, batchSize: 64, timeoutSeconds: 30, verifyModel: false }));
    const s = net.createServer(); await new Promise((r) => s.listen(0, '127.0.0.1', r)); port = s.address().port; await new Promise((r) => s.close(r)); origin = 'http://127.0.0.1:' + port;
    await launch();
    const plan = await post('/api/documents/plan'); await post('/api/documents/publish', { planId: plan.planId, visible: true });
    for (let i = 0; ; i++) { const { publishing } = await (await fetch(origin + '/api/documents/publish/status')).json(); if (publishing?.state === 'Done') break; if (i > 300 || publishing?.state === 'Failed') throw Error('No se publicó: ' + JSON.stringify(publishing)); await wait(100); }

    const profile = path.join(out, 'perfil'), edge = path.join(process.env['ProgramFiles(x86)'] || process.env.ProgramFiles, 'Microsoft/Edge/Application/msedge.exe');
    browser = cp.spawn(edge, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--remote-debugging-address=127.0.0.1', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore', windowsHide: true });
    const active = path.join(profile, 'DevToolsActivePort'); for (let i = 0; i < 200 && !fs.existsSync(active); i++) await wait(100);
    const tabs = await (await fetch('http://127.0.0.1:' + fs.readFileSync(active, 'utf8').split('\n')[0] + '/json/list')).json();
    ws = new WebSocket(tabs.find((t) => t.type === 'page').webSocketDebuggerUrl); await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    ws.onmessage = (e) => { const m = JSON.parse(e.data), p = pending.get(m.id); if (p) { pending.delete(m.id); m.error ? p.reject(Error(m.error.message)) : p.resolve(m.result); } else if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.text); };
    for (const domain of ['Page', 'Runtime', 'DOM']) await cdp(domain + '.enable');
    await cdp('Emulation.setDeviceMetricsOverride', { width: 1440, height: 1300, deviceScaleFactor: 1, mobile: false });

    await open('/admin.html'); await until(`!!document.querySelector('#administration-options a[href="/upkeep.html"]')`, 'enlace en Administración');
    await ev(`document.querySelector('#administration-options a[href="/upkeep.html"]').click()`);
    await until(says('Medido:'), 'medida automática');
    check('mide-solo-al-entrar', await ev(says('Copia de los documentos publicados')) && await ev(says('libres de')) && await ev(`document.querySelector('nav [aria-current=page]').textContent === 'Administración'`));
    check('cuenta-los-documentos', await ev(`[...document.querySelectorAll('#upkeep-space tr')].some((r) => r.cells[0].textContent === 'Documentos' && r.cells[2].textContent === '30')`));
    check('memoria-y-limite', await ev(says('de un máximo de 256 MiB')) && await ev(says('No hay publicaciones ni cargas pendientes.')));
    check('orden-de-respaldo-lista-para-copiar', await ev(`document.querySelector('#upkeep-backup pre').textContent.includes(${JSON.stringify("--state '" + state + "'")})`));
    await press('Comprobar ahora'); await until(says('Todo lo comprobado está bien.'), 'comprobación');
    check('comprueba-la-biblioteca', await ev(`document.querySelectorAll('#upkeep-check li').length === 5`) && await ev(says('(30 documentos)')) && await fits(1440));
    await shot('1-uso');

    // Falta la copia de un documento publicado: se dice cuál y qué hacer.
    const originals = path.join(state, 'document-library', 'originals'), lost = fs.readdirSync(originals).map((d) => path.join(originals, d, 'nota-07.md')).find((f) => fs.existsSync(f)); fs.renameSync(lost, lost + '.aparte');
    await press('Comprobar ahora'); await until(says('Una parte tiene un problema.'), 'problema');
    check('dice-que-documento-falta', await ev(says('1 de 30 copias faltan o no coinciden con lo publicado: nota-07.md')) && await ev(says('No publiques ni borres nada hasta revisarlo')));
    await shot('2-problema'); fs.renameSync(lost + '.aparte', lost);
    await press('Reconstruir'); await until(says('Copia de vectores reconstruida.'), 'reconstrucción'); check('reconstruye-la-copia', await ev(`!document.querySelector('#upkeep-reconstruir-vectores').disabled`));

    // El máximo de memoria se cambia en la configuración y se aplica al reiniciar.
    await open('/settings.html'); await until(`!!document.querySelector('#vector-memory')`, 'ajuste');
    await fill('#vector-memory', 'mucho'); await press('Revisar cambios'); await until(says('debe estar entre 0 y'), 'valor imposible'); check('rechaza-un-valor-imposible', true);
    await fill('#vector-memory', '64'); await press('Revisar cambios'); await until(says('Memoria para vectores: 256 MiB → 64 MiB'), 'vista previa'); await press('Guardar'); await until(says('Reinicia RAG'), 'guardado');
    await stop(web); await launch(); await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true });
    await open('/upkeep.html'); await until(says('de un máximo de 64 MiB'), 'límite aplicado'); await until(says('Medido:'), 'medida en el teléfono');
    check('el-limite-se-aplica-al-reiniciar', JSON.parse(fs.readFileSync(path.join(state, 'rag-settings.json'), 'utf8')).resources.vectorMemoryMiB === 64);
    check('cabe-en-el-telefono', await fits(390)); await shot('3-telefono');
    // «Operaciones de negocio» es otra pantalla, con su propia dirección.
    await open('/operations.html'); await until(says('Operaciones de negocio (solo lectura)'), 'operaciones de negocio'); check('operaciones-de-negocio-sigue-en-su-sitio', await ev(says('Las operaciones no están habilitadas en este servidor.')));
    check('sin-errores-de-script', errors.length === 0, errors.join(' · ') || undefined);
    console.log('PASS ' + checks + ' comprobaciones');
  } catch (e) { try { await shot('fallo'); } catch { } console.error(String(e.stack || e)); process.exitCode = 1; }
  finally { if (ws) { try { await cdp('Browser.close'); } catch { } ws.close(); } await stop(browser); await stop(web); provider.close(); }
})();
