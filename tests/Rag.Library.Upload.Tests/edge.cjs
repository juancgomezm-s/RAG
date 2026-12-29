'use strict';
// Cargas reanudables en Edge contra la aplicación publicada: node edge.cjs <salida nueva> <aplicación publicada bajo artifacts>
const fs = require('node:fs'), path = require('node:path'), cp = require('node:child_process'), net = require('node:net'), http = require('node:http'), crypto = require('node:crypto');
const [directory, application] = process.argv.slice(2), repo = path.resolve(__dirname, '../..'), out = path.resolve(directory || '.'), app = path.resolve(application || '.');
if (!directory || fs.existsSync(out) || !path.relative(path.join(repo, 'artifacts'), app).match(/^[^.]/) || !fs.existsSync(path.join(app, 'Rag.Web.exe'))) throw Error('Usa una salida nueva y una aplicación publicada bajo artifacts');
fs.mkdirSync(out, { recursive: true });
const source = path.join(out, 'fuente'), state = path.join(out, 'estado'), fixture = path.join(out, 'Proyecto');
fs.mkdirSync(source);
const wait = (ms) => new Promise((r) => setTimeout(r, ms)), sha = (file) => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const began = Date.now();
let calls = 0, texts = 0, checks = 0, web, browser, ws, id = 0, chooser = null, dialogs = 0;
const check = (name, pass, detail) => { if (!pass) throw Error('FAIL ' + name + (detail ? ' · ' + detail : '')); checks++; console.log('PASS ' + ((Date.now() - began) / 1000).toFixed(1).padStart(5) + ' s ' + name + (detail ? ' · ' + detail : '')); };
const put = (name, content) => { const file = path.join(fixture, name); fs.mkdirSync(path.dirname(file), { recursive: true }); fs.writeFileSync(file, content); };

// Vectores sintéticos en este mismo proceso.
const vector = (text) => { const v = Array(32).fill(0.01); for (const t of text.toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? []) { let h = 7; for (const c of t) h = (h * 31 + c.charCodeAt(0)) >>> 0; v[h % 32] += 1; } const n = Math.hypot(...v); return v.map((x) => x / n); };
const provider = http.createServer((q, s) => { let body = ''; q.on('data', (d) => body += d); q.on('end', () => { const input = [JSON.parse(body).input].flat(); calls++; texts += input.length; s.setHeader('Content-Type', 'application/json'); s.end(JSON.stringify({ object: 'list', model: 'sintetico', data: input.map((t, index) => ({ object: 'embedding', index, embedding: vector(t) })), usage: { prompt_tokens: 1, total_tokens: 1 } })); }); });

const pending = new Map();
const cdp = (method, params = {}) => new Promise((resolve, reject) => { const n = ++id, t = setTimeout(() => reject(Error(method + ' sin respuesta')), 30000); pending.set(n, { resolve: (v) => { clearTimeout(t); resolve(v); }, reject: (e) => { clearTimeout(t); reject(e); } }); ws.send(JSON.stringify({ id: n, method, params })); });
const ev = async (expression) => { const r = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: true }); if (r.exceptionDetails) throw Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text); return r.result.value; };
const until = async (expression, name = expression, seconds = 40) => { for (const end = Date.now() + seconds * 1000; Date.now() < end; await wait(60)) if (await ev(expression).catch(() => false)) return; throw Error('Tiempo agotado: ' + name + '\n' + (await ev('document.body.innerText').catch(() => '')).slice(0, 1500)); };
const button = (text) => `[...document.querySelectorAll('button')].find((e) => e.textContent.startsWith(${JSON.stringify(text)}) && !e.disabled)`;
const press = async (text) => { await until(`!!${button(text)}`, 'botón ' + text); await ev(`${button(text)}.click()`); };
const says = (text) => `document.body.innerText.includes(${JSON.stringify(text)})`;
const shot = async (name) => fs.writeFileSync(path.join(out, name + '.png'), Buffer.from((await cdp('Page.captureScreenshot', { format: 'png' })).data, 'base64'));
const open = async (page) => { await cdp('Page.navigate', { url: origin + page }); };
const choose = async (selector, files) => { const { root } = await cdp('DOM.getDocument'), { nodeId } = await cdp('DOM.querySelector', { nodeId: root.nodeId, selector }); await cdp('DOM.setFileInputFiles', { nodeId, files }); };
let origin, port;

async function launch() {
  web = cp.spawn(path.join(app, 'Rag.Web.exe'), ['--state', state, '--source', source, '--library', 'cargas', '--manage-library', 'true', '--provider', path.join(out, 'vectores.json'), '--port', String(port), '--ui', 'product'],
    { cwd: app, windowsHide: true, stdio: ['ignore', fs.openSync(path.join(out, 'web.log'), 'a'), fs.openSync(path.join(out, 'web.log'), 'a')] });
  for (let i = 0; i < 200; i++) { if (web.exitCode !== null) throw Error('La aplicación terminó sola'); try { if ((await fetch(origin + '/')).ok) return; } catch { } await wait(100); }
  throw Error('La aplicación no respondió');
}
async function stop(p) { if (p && p.exitCode === null && p.signalCode === null) { p.kill(); await new Promise((r) => p.once('exit', r)); } }
const uploads = async () => (await (await fetch(origin + '/api/documents/uploads')).json()).uploads;

(async () => {
  try {
    // ---- archivos ficticios
    const lines = (count, text) => Array.from({ length: count }, (_, i) => text + i).join('\n');
    put('Informes/anual.txt', lines(430000, 'Renglón ficticio del informe anual número ') + '\nCLAVEFINAL cierre del informe.');
    put('Informes/datos.csv', 'folio,concepto\n' + lines(9000, '1,Concepto ficticio de la fila '));
    for (let i = 0; i < 40; i++) put(`Notas/grupo ${i % 4}/nota-${i}.md`, `# Nota ficticia ${i}\n\nContenido propio de la nota ${i}.`);
    put('imagen.png', 'x'); put('~$temporal.docx', 'x'); put('node_modules/paquete/readme.md', 'x'); put('vacio.txt', ''); put('malo.docx', 'esto no es Word');
    await new Promise((r) => provider.listen(0, '127.0.0.1', r));
    fs.writeFileSync(path.join(out, 'vectores.json'), JSON.stringify({ provider: 'openai-compatible', endpoint: 'http://127.0.0.1:' + provider.address().port, model: 'sintetico', modelRevision: 'sintetico-pruebas-v1', dimensions: 32, batchSize: 64, timeoutSeconds: 30, verifyModel: false }));
    const s = net.createServer(); await new Promise((r) => s.listen(0, '127.0.0.1', r)); port = s.address().port; await new Promise((r) => s.close(r));
    origin = 'http://127.0.0.1:' + port;
    await launch();

    // ---- navegador
    const profile = path.join(out, 'perfil'), edge = path.join(process.env['ProgramFiles(x86)'] || process.env.ProgramFiles, 'Microsoft/Edge/Application/msedge.exe');
    browser = cp.spawn(edge, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--remote-debugging-address=127.0.0.1', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore', windowsHide: true });
    const active = path.join(profile, 'DevToolsActivePort'); for (let i = 0; i < 100 && !fs.existsSync(active); i++) await wait(100);
    const tabs = await (await fetch('http://127.0.0.1:' + fs.readFileSync(active, 'utf8').split('\n')[0] + '/json/list')).json();
    ws = new WebSocket(tabs.find((t) => t.type === 'page').webSocketDebuggerUrl); await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    ws.onmessage = (e) => { const m = JSON.parse(e.data), p = pending.get(m.id); if (p) { pending.delete(m.id); m.error ? p.reject(Error(m.error.message)) : p.resolve(m.result); } else if (m.method === 'Page.fileChooserOpened') chooser = m.params; else if (m.method === 'Page.javascriptDialogOpening') { dialogs++; cdp('Page.handleJavaScriptDialog', { accept: true }); } };
    for (const domain of ['Page', 'Runtime', 'DOM', 'Network']) await cdp(domain + '.enable');
    await cdp('Page.setInterceptFileChooserDialog', { enabled: true });
    await cdp('Emulation.setDeviceMetricsOverride', { width: 1440, height: 1000, deviceScaleFactor: 1, mobile: false });
    await cdp('Page.addScriptToEvaluateOnNewDocument', { source: `(() => { window.puts = []; window.pickers = 0; const raw = window.fetch.bind(window); window.fetch = (...a) => { if (a[1]?.method === 'PUT') window.puts.push(a[0]); return raw(...a); };
      window.showDirectoryPicker = async () => { window.pickers++; if (!localStorage.recordada) throw new TypeError('sin selector'); return (await navigator.storage.getDirectory()).getDirectoryHandle('Recordada'); }; })()` });
    const slow = (bytes) => cdp('Network.emulateNetworkConditions', { offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: bytes });

    // ---- 1. carpeta completa, con el servidor caído a la mitad
    await open('/documents.html');
    await until(says('continúa donde iba'), 'pantalla lista');
    check('se anuncia el máximo de cada formato', await ev(says('.md y .txt 192 MiB') + '&&' + says('.csv 256 MiB') + '&&' + says('50000 documentos')), await ev(`document.querySelector('.doc-drop .muted').textContent`));
    await choose('#doc-folder', [fixture]);
    await until(says('listos para subir'), 'carpeta leída');
    check('la carpeta se lee completa y se explica lo que se omite', await ev(says('43 archivos listos')) && await ev(says('2 archivos de otros formatos y 1 archivo de carpetas de programas')) && await ev(says('1 archivo no se puede cargar')), await ev(`document.querySelector('#doc-upload-status').textContent`));
    await shot('1-elegida');
    await slow(5 * 1048576);
    await press('Subir archivos');
    await until(`document.querySelector('#doc-upload-progress')?.value > 4300000`, 'primer fragmento');
    await shot('2-subiendo');
    web.kill(); await new Promise((r) => web.once('exit', r));
    await until(says('Reintentando'), 'aviso de reintento');
    check('al caer el servidor la pantalla reintenta sola', true);
    await slow(2 * 1048576);
    await launch();
    const afterCrash = (await uploads())[0].received;
    check('lo recibido sobrevive al reinicio del servidor', afterCrash >= 4194304, afterCrash + ' bytes');
    await until(`(async () => (await (await fetch('/api/documents/uploads')).json()).uploads[0].received > ${afterCrash})()`, 'continúa sola');
    check('y la carga continúa sin tocar nada', true);

    // ---- 2. recargar la página a media carga
    await open('/documents.html');
    await until(says('Carga sin terminar'), 'carga pendiente tras recargar');
    const kept = (await uploads())[0];
    check('tras recargar se ofrece continuar', dialogs === 1 && kept.states.Waiting > 0, `faltan ${kept.states.Waiting} archivos, ${kept.received} bytes recibidos`);
    await shot('3-pendiente');
    await slow(-1);
    await press('Reanudar');
    for (let i = 0; i < 100 && !chooser; i++) await wait(50);
    check('pide la misma carpeta', !!chooser && await ev(says('Elige otra vez la misma carpeta')));
    await cdp('DOM.setFileInputFiles', { backendNodeId: chooser.backendNodeId, files: [fixture] });
    await until(says('Subidos'), 'carga terminada');
    const offsets = await ev('window.puts.map((u) => Number(new URL(u, location.href).searchParams.get("offset")))');
    check('solo se envía lo que faltaba', Math.max(...offsets) >= 4194304 && offsets.filter((o) => o === 0).length === kept.states.Waiting - 1 || offsets.length <= kept.states.Waiting + 2, `${offsets.length} fragmentos`);
    const files = ['Informes/anual.txt', 'Informes/datos.csv', ...Array.from({ length: 40 }, (_, i) => `Notas/grupo ${i % 4}/nota-${i}.md`)];
    check('todo llega idéntico y con sus carpetas', files.every((f) => sha(path.join(source, 'Proyecto', f)) === sha(path.join(fixture, f))));
    check('el resumen explica lo que no se cargó', await ev(says('Subidos 42 archivos')) && await ev(`document.querySelector('.doc-reasons').textContent.includes('malo.docx') && document.querySelector('.doc-reasons').textContent.includes('vacio.txt')`), await ev(`document.querySelector('#doc-upload-status').textContent`));
    check('no queda nada pendiente', (await uploads()).length === 0 && !await ev(says('Carga sin terminar')));

    // ---- 3. publicar, con un archivo ilegible puesto a mano en la carpeta
    fs.writeFileSync(path.join(source, 'roto.docx'), 'PK\u0003\u0004 no es un paquete');
    await open('/documents.html');
    await press('Publicar');
    await until(`document.querySelectorAll('.doc-table tbody tr').length === 43 && !${says('Publicando')}`, 'publicación', 60);
    check('la publicación termina aunque un archivo no se pueda leer', await ev(says('Sin contenido consultable: El archivo está dañado')), `${texts} vectores en ${calls} peticiones`);
    await press('Ver el que no se pudo leer');
    await until(`document.querySelectorAll('.doc-table tbody tr').length === 1`, 'filtro de ilegibles');
    check('se pueden listar solo los ilegibles', await ev(`document.querySelector('.doc-table tbody').innerText.includes('roto.docx')`));
    await shot('4-ilegible');
    await open('/ask.html');
    await until("!!document.querySelector('#ask-question')");
    await ev(`(() => { const q = document.querySelector('#ask-question'); q.value = 'CLAVEFINAL'; q.dispatchEvent(new Event('input', { bubbles: true })); })()`);
    await press('Preguntar');
    await until("document.querySelector('.ask-sources')?.innerText.includes('anual.txt')", 'cita del archivo grande');
    await press('Ver el pasaje completo');
    await until("document.querySelector('.ask-source-detail')?.innerText.includes('CLAVEFINAL')", 'pasaje completo');
    check('se encuentra y se cita la última línea del archivo grande', true);

    // ---- 4. la misma carpeta con cambios: repetidos y conflicto
    put('Notas/grupo 1/nota-1.md', '# Nota ficticia 1\n\nVersión corregida.');
    put('Notas/nueva.md', '# Nota nueva');
    await open('/documents.html');
    await until(says('continúa donde iba'));
    await choose('#doc-folder', [fixture]);
    await press('Subir archivos');
    await until(says('ya tiene otra versión en la carpeta'), 'conflicto');
    check('lo repetido no se duplica y lo distinto espera decisión', await ev(says('Subido 1 archivo. 41 archivos ya estaban en la carpeta')), await ev(`document.querySelector('#doc-upload-status').textContent`));
    await shot('5-conflicto');
    await press('Reemplazar');
    await until(`!${says('ya tiene otra versión en la carpeta')}`, 'conflicto resuelto');
    check('reemplazar guarda la nueva y conserva aparte la anterior', fs.readFileSync(path.join(source, 'Proyecto/Notas/grupo 1/nota-1.md'), 'utf8').includes('corregida')
      && fs.readdirSync(path.join(source, '.rag-state/replaced')).length === 1);

    // ---- 5. carpeta recordada: tras recargar continúa sin volver a elegirla
    await ev(`(async () => { localStorage.recordada = '1'; const dir = await (await navigator.storage.getDirectory()).getDirectoryHandle('Recordada', { create: true }); const sub = await dir.getDirectoryHandle('sub', { create: true });
      for (const [parent, name, text] of [[dir, 'largo.txt', Array.from({ length: 260000 }, (_, i) => 'Renglón recordado ' + i).join('\\n')], [sub, 'corto.txt', 'Texto corto recordado.']]) { const w = await (await parent.getFileHandle(name, { create: true })).createWritable(); await w.write(text); await w.close(); } })()`);
    await slow(3 * 1048576);
    await press('Elegir una carpeta');
    await until(says('2 archivos listos'), 'carpeta recordada');
    await press('Subir archivos');
    await until(`(async () => (await (await fetch('/api/documents/uploads')).json()).uploads[0]?.received > 4000000)()`, 'primer fragmento de la recordada');
    await press('Pausar');
    await until(says('Carga en pausa'), 'pausa');
    await until(`!!${button('Reanudar')}`, 'reanudar tras la pausa');
    check('se puede pausar', true);
    await open('/documents.html');
    await until(says('Carga sin terminar'));
    await slow(-1);
    await press('Reanudar');
    await until(says('Subidos') + '||' + says('Subido 1'), 'termina la recordada');
    check('continúa sin volver a elegir la carpeta', await ev('window.pickers') === 0 && fs.existsSync(path.join(source, 'Recordada/sub/corto.txt')) && fs.statSync(path.join(source, 'Recordada/largo.txt')).size > 5000000);

    // La carpeta cambia con la vista previa en pantalla y el servidor está ocupado cuando se pide la nueva.
    await until(`!!${button('Publicar')}`, 'vista previa');
    fs.writeFileSync(path.join(source, 'tardio.txt'), 'Documento que llegó después de la vista previa.');
    await ev(`(() => { const raw = window.fetch; let first = true; window.fetch = async (...a) => { if (first && String(a[0]).endsWith('/documents/plan')) { first = false;
      return new Response(JSON.stringify({ error: 'Hay otra operación en curso.' }), { status: 429, headers: { 'Content-Type': 'application/json' } }); } return raw(...a); }; return true; })()`);
    await press('Publicar');
    await until(says('cambió desde la vista previa') + '&&' + says('tardio.txt') + `&&!!${button('Publicar')}`, 'vista previa nueva');
    check('una vista previa vieja se sustituye sin recargar', await ev("document.querySelectorAll('#doc-list-title').length === 1 && document.querySelectorAll('.doc-plan').length === 1"));

    // ---- 6. arrastrar una carpeta y descartar
    put('../Arrastrada/a/uno.txt', 'Documento arrastrado uno.'); put('../Arrastrada/dos.txt', lines(120000, 'Documento arrastrado, renglón '));
    const box = await ev(`(() => { const d = document.querySelector('.doc-drop'); d.scrollIntoView({ block: 'center' }); const r = d.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + 20 }; })()`), data = { items: [], files: [path.join(out, 'Arrastrada')], dragOperationsMask: 1 };
    for (const type of ['dragEnter', 'dragOver', 'drop']) await cdp('Input.dispatchDragEvent', { type, ...box, data });
    await until(says('2 archivos listos'), 'carpeta arrastrada');
    check('se puede arrastrar una carpeta', true);
    await slow(1048576);
    await press('Subir archivos');
    await until(`(async () => (await (await fetch('/api/documents/uploads')).json()).uploads[0]?.states.Waiting > 0)()`, 'declarada');
    await press('Pausar');
    await press('Descartar lo que falta');
    await press('Confirmar: borrar');
    await until(says('Carga descartada'), 'descartada');
    check('descartar pide confirmación y no deja restos', (await uploads()).length === 0 && !fs.existsSync(path.join(source, 'Arrastrada')));

    await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true });
    await wait(200);
    check('cabe en un teléfono', await ev('document.documentElement.scrollWidth <= innerWidth'), await ev('document.documentElement.scrollWidth + " de " + innerWidth'));
    await shot('6-telefono');
    console.log(`PASS ${checks} comprobaciones`);
  } catch (e) { console.error(e.message); try { await shot('fallo'); } catch { } process.exitCode = 1; }
  finally { if (ws) { try { await cdp('Browser.close'); } catch { } ws.close(); } await wait(300); await stop(browser); await stop(web); provider.close(); provider.closeAllConnections?.(); }
})();
