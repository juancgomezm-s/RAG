'use strict';
// Banco de preguntas y revisión de documentos en Edge contra la aplicación publicada, con un modelo ficticio: node edge.cjs <salida nueva> <aplicación publicada bajo artifacts>
const fs = require('node:fs'), path = require('node:path'), cp = require('node:child_process'), net = require('node:net'), http = require('node:http');
const [directory, application] = process.argv.slice(2), repo = path.resolve(__dirname, '../..'), out = path.resolve(directory || '.'), app = path.resolve(application || '.');
if (!directory || fs.existsSync(out) || !path.relative(path.join(repo, 'artifacts'), app).match(/^[^.]/) || !fs.existsSync(path.join(app, 'Rag.Web.exe'))) throw Error('Usa una salida nueva y una aplicación publicada bajo artifacts');
const source = path.join(out, 'fuente'), state = path.join(out, 'estado'); fs.mkdirSync(source, { recursive: true });
const wait = (ms) => new Promise((r) => setTimeout(r, ms)), began = Date.now(), pending = new Map(), errors = [];
let checks = 0, chats = 0, slow = 0, web, browser, ws, id = 0, origin, port;
const check = (name, pass, detail) => { if (!pass) throw Error('FAIL ' + name + (detail ? ' · ' + detail : '')); checks++; console.log('PASS ' + ((Date.now() - began) / 1000).toFixed(1).padStart(5) + ' s ' + name + (detail ? ' · ' + detail : '')); };
const vector = (text) => { const v = Array(32).fill(0.01); for (const t of text.toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? []) { let h = 7; for (const c of t) h = (h * 31 + c.charCodeAt(0)) >>> 0; v[h % 32] += 1; } const n = Math.hypot(...v); return v.map((x) => x / n); };
const words = (text) => (text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? []).filter((w) => w.length > 3);
// El modelo ficticio copia el pasaje que más se parece a la pregunta.
const reply = (schema, input) => {
  if (schema.claims) { const asked = new Set(words(JSON.stringify({ ...input, passages: undefined }))), [citation, text] = Object.entries(input.passages).sort((a, b) => words(b[1]).filter((w) => asked.has(w)).length - words(a[1]).filter((w) => asked.has(w)).length)[0]; return { state: 'answered', claims: [{ text: text.replace(/^[# ]+/, '').slice(0, 300), citation }] }; }
  if (schema.relevant) { const ids = input.claims.map((_, i) => i + 1); return { supported: ids, relevant: ids, complete: true }; }
  if (schema.supported) return { supported: input.claims.map((c, i) => schema.supported.items.type === 'object' ? { id: i + 1, evidence: c.whole ? '' : c.quote.slice(0, 200).trim() } : i + 1), coverage: 'complete' };
  return { state: 'answered', citations: [input.fragments[0].id] };
};
const provider = http.createServer((q, s) => { let body = ''; q.on('data', (d) => body += d); q.on('end', async () => {
  const request = JSON.parse(body); s.setHeader('Content-Type', 'application/json');
  if (q.url.endsWith('/embeddings')) { const input = [request.input].flat(); s.end(JSON.stringify({ object: 'list', model: 'sintetico', data: input.map((t, index) => ({ object: 'embedding', index, embedding: vector(t) })), usage: { prompt_tokens: 1, total_tokens: 1 } })); return; }
  chats++; if (slow) await wait(slow);
  s.end(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'redactor', choices: [{ index: 0, message: { role: 'assistant', content: JSON.stringify(reply(request.response_format.json_schema.schema.properties, JSON.parse(request.messages[1].content))) }, finish_reason: 'stop' }], usage: { prompt_tokens: 1, completion_tokens: 1, total_tokens: 2 } }));
}); });
const cdp = (method, params = {}) => new Promise((resolve, reject) => { const n = ++id, t = setTimeout(() => reject(Error(method + ' sin respuesta')), 30000); pending.set(n, { resolve: (v) => { clearTimeout(t); resolve(v); }, reject: (e) => { clearTimeout(t); reject(e); } }); ws.send(JSON.stringify({ id: n, method, params })); });
const ev = async (expression) => { const r = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: true }); if (r.exceptionDetails) throw Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text); return r.result.value; };
const until = async (expression, name = expression, seconds = 15) => { for (const end = Date.now() + seconds * 1000; Date.now() < end; await wait(60)) if (await ev(expression).catch(() => false)) return; throw Error('Tiempo agotado: ' + name + '\n' + (await ev('document.body.innerText').catch(() => '')).slice(0, 1500)); };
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
  web = cp.spawn(path.join(app, 'Rag.Web.exe'), ['--state', state, '--source', source, '--library', 'cargas', '--manage-library', 'true', '--provider', path.join(out, 'vectores.json'), '--generator', path.join(out, 'redactor.json'), '--port', String(port), '--ui', 'product'],
    { cwd: app, windowsHide: true, stdio: ['ignore', fs.openSync(path.join(out, 'web.log'), 'a'), fs.openSync(path.join(out, 'web.log'), 'a')] });
  for (let i = 0; i < 200; i++) { if (web.exitCode !== null) throw Error('La aplicación terminó sola'); try { if ((await fetch(origin + '/')).ok) return; } catch { } await wait(100); }
  throw Error('La aplicación no respondió');
}
async function stop(p) { if (p && p.exitCode === null && p.signalCode === null) { p.kill(); await new Promise((r) => p.once('exit', r)); } }
(async () => {
  try {
    const long = Array.from({ length: 220 }, (_, i) => `detalle${i % 97} norma${i}`).join(' ');
    const write = (name, text) => fs.writeFileSync(path.join(source, name), text);
    write('viaticos-2024.md', `# Viáticos\n\nLos viáticos se reportan en 15 días.\n\nVigente hasta el 31 de diciembre de 2024.\n\n${long}\n`);
    write('viaticos-2025.md', `# Viáticos\n\nLos viáticos se reportan en 30 días.\n\n${long}\n`);
    write('garantia.md', '# Garantía\n\nLa garantía de la licuadora cubre doce meses.\n'); write('envios.md', '# Envíos\n\nLos envíos a la costa tardan cinco jornadas.\n');
    await new Promise((r) => provider.listen(0, '127.0.0.1', r)); const endpoint = 'http://127.0.0.1:' + provider.address().port;
    fs.writeFileSync(path.join(out, 'vectores.json'), JSON.stringify({ provider: 'openai-compatible', endpoint, model: 'sintetico', modelRevision: 'sintetico-pruebas-v1', dimensions: 32, batchSize: 64, timeoutSeconds: 30, verifyModel: false }));
    fs.writeFileSync(path.join(out, 'redactor.json'), JSON.stringify({ provider: 'openai-compatible', endpoint, model: 'redactor', modelRevision: 'sintetico-pruebas-v1', timeoutSeconds: 30, maxOutputTokens: 384, maxPromptUtf8Bytes: 12288, verifyModel: false }));
    const s = net.createServer(); await new Promise((r) => s.listen(0, '127.0.0.1', r)); port = s.address().port; await new Promise((r) => s.close(r)); origin = 'http://127.0.0.1:' + port;
    await launch();
    const publish = async () => {
      const plan = await post('/api/documents/plan'); await post('/api/documents/publish', { planId: plan.planId, visible: true });
      for (let i = 0; ; i++) { const { publishing } = await (await fetch(origin + '/api/documents/publish/status')).json(); if (publishing?.state === 'Done') break; if (i > 300 || publishing?.state === 'Failed') throw Error('No se publicó: ' + JSON.stringify(publishing)); await wait(100); }
    };
    await publish();

    const profile = path.join(out, 'perfil'), edge = path.join(process.env['ProgramFiles(x86)'] || process.env.ProgramFiles, 'Microsoft/Edge/Application/msedge.exe');
    browser = cp.spawn(edge, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--remote-debugging-address=127.0.0.1', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore', windowsHide: true });
    const active = path.join(profile, 'DevToolsActivePort'); for (let i = 0; i < 200 && !fs.existsSync(active); i++) await wait(100);
    const tabs = await (await fetch('http://127.0.0.1:' + fs.readFileSync(active, 'utf8').split('\n')[0] + '/json/list')).json();
    ws = new WebSocket(tabs.find((t) => t.type === 'page').webSocketDebuggerUrl); await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
    ws.onmessage = (e) => { const m = JSON.parse(e.data), p = pending.get(m.id); if (p) { pending.delete(m.id); m.error ? p.reject(Error(m.error.message)) : p.resolve(m.result); } else if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.text); };
    for (const domain of ['Page', 'Runtime', 'DOM']) await cdp(domain + '.enable');
    await cdp('Emulation.setDeviceMetricsOverride', { width: 1440, height: 1300, deviceScaleFactor: 1, mobile: false });

    const idle = `document.querySelector('#quality-stop').hidden && !document.querySelector('#quality-review').disabled`;
    const measure = async (text, title) => { await press(text); await until(`${idle} && [...document.querySelectorAll('.quality-measure h3')].some((h) => h.textContent === ${JSON.stringify(title)})`, 'medición'); };
    const count = `document.querySelector('#product-rail [data-page="/admin.html"] .rail-count')?.firstChild.textContent ?? '0'`;

    // De una respuesta al banco, sin escribir la pregunta otra vez.
    await open('/ask.html'); await until(`!!document.querySelector('#ask-question')`, 'pantalla de preguntas');
    await fill('#ask-question', '¿Cuánto cubre la garantía de la licuadora?'); await press('Preguntar'); await until(`!!${button('Guardar en el banco de preguntas')}`, 'respuesta');
    await press('Guardar en el banco de preguntas'); await until(`location.pathname === '/quality.html' && !!document.querySelector('.quality-form')`, 'formulario');
    check('guarda-desde-la-respuesta', await ev(`document.querySelector('#quality-text').value === '¿Cuánto cubre la garantía de la licuadora?' && document.querySelector('.quality-picked').textContent.includes('garantia.md') && !location.search && !sessionStorage.getItem('rag.quality.draft')`));
    await ev(`[...document.querySelectorAll('.quality-picked li')].filter((l) => !l.textContent.startsWith('garantia.md')).forEach((l) => l.querySelector('button').click())`);
    await fill('#quality-texts', 'doce meses | 12 meses'); await ev(`document.querySelector('#quality-save').click()`); await until(says('Pregunta guardada.'), 'guardada');
    check('explica-lo-que-espera', await ev(says('Debe salir de garantia.md y debe decir «doce meses | 12 meses».')) && await ev(`document.activeElement.id === 'quality-add'`));

    // Otra a mano, buscando el documento, y una que no tiene respuesta.
    await press('Añadir una pregunta');
    await fill('#quality-text', '¿Cuánto tardan los envíos a la costa?'); await ev(`document.querySelector('#quality-save').click()`); await until(says('qué documento la responde'), 'falta el documento');
    await fill('#quality-finder', 'envi'); await until(`!!document.querySelector('#quality-options option[value="envios.md"]')`, 'sugerencias'); await fill('#quality-finder', 'envios.md');
    check('busca-el-documento-por-su-nombre', await ev(`document.querySelector('.quality-picked').textContent.includes('envios.md') && document.querySelector('#quality-finder').value === ''`)); await shot('1-formulario');
    await ev(`document.querySelector('#quality-save').click()`); await until(`document.querySelectorAll('[data-question]').length === 2`, 'segunda');
    await press('Añadir una pregunta'); await fill('#quality-text', '¿Quién ganó el torneo de ajedrez?'); await ev(`(() => { const e = document.querySelector('#quality-answerable'); e.value = 'no'; e.dispatchEvent(new Event('change', { bubbles: true })); })()`);
    check('sin-respuesta-no-pide-documentos', await ev(`!document.querySelector('#quality-finder').checkVisibility()`)); await ev(`document.querySelector('#quality-save').click()`); await until(`document.querySelectorAll('[data-question]').length === 3`, 'tercera');

    await measure('Medir la búsqueda', 'Búsqueda'); check('mide-la-busqueda', await ev(says('2 de 2 preguntas bien (1 sin medir)')) && await ev(says('Salen bien (2)')));
    slow = 1500; await press('Medir la respuesta completa'); await until(says('Midiendo la respuesta completa: pregunta 1 de 3.'), 'avance'); await press('Detener'); await until(idle, 'detenida'); slow = 0;
    check('se-puede-detener', await ev(says('Último intento'))); await measure('Medir la respuesta completa', 'Respuesta completa');
    check('mide-la-respuesta', await ev(says('2 de 3 preguntas bien')) && await ev(says('Respondió, y los documentos no tienen la respuesta.')) && !await ev(says('Último intento')));

    // Un cambio en los documentos rompe una respuesta: lo dice y lo pone arriba.
    write('envios.md', '# Envíos\n\nTexto retirado.\n'); write('costa.md', '# Costa\n\nLos envíos a la costa tardan nueve jornadas.\n'); await publish(); await measure('Medir la búsqueda', 'Búsqueda'); await until(says('empeora'), 'comparación');
    check('dice-que-empeora-y-por-que', await ev(says('Antes, 2 de 2: 1 empeora. Entre las dos cambiaron los documentos publicados.')) && await ev(`document.querySelector('[data-question]').textContent.includes('Empeora') && document.querySelector('[data-question]').textContent.includes('costa.md')`));
    check('avisa-de-la-medicion-que-ya-no-vale', await ev(`[...document.querySelectorAll('.quality-measure')].map((m) => m.textContent.includes('Vuelve a medir')).join() === 'false,true'`));
    await shot('2-empeora');

    // Documentos por revisar.
    write('nuevo.md', '# Nuevo\n\nSin publicar.\n'); await press('Revisar ahora'); await until(`${idle} && document.querySelectorAll('[data-finding]').length > 0`, 'avisos');
    check('avisa-de-lo-que-hay-que-mirar', await ev(`[...document.querySelectorAll('.quality-group h3')].map((h) => h.textContent).join() === 'Cambios sin publicar (1),Vencidos o por vencer (1),Documentos casi iguales (1)'`) && await ev(says('Dice que vale hasta el 31 de diciembre de 2024')) && await ev(count) === '3');
    await ev(`document.querySelector('[data-finding=vigencia]').scrollIntoView({ block: 'center' })`); await shot('3-avisos'); await ev(`[...document.querySelectorAll('[data-finding=vigencia] button')].find((b) => b.textContent === 'Está bien así').click()`); await until(says('Dados por buenos (1)'), 'dado por bueno');
    check('el-menu-descuenta', await ev(count) === '2'); await open('/admin.html'); await until(`!!document.querySelector('#administration-options a[href="/quality.html"] .rail-count')`, 'tarjeta de Calidad'); check('la-tarjeta-de-administracion-cuenta', await ev(`document.querySelector('#administration-options a[href="/quality.html"] .rail-count').firstChild.textContent === '2'`));
    await open('/quality.html'); await until(`!!document.querySelector('#weekly-on') && document.querySelectorAll('[data-finding]').length > 0`, 'vuelta'); await press('Borrar'); await press('Sí, borrar la pregunta'); await until(`document.querySelectorAll('[data-question]').length === 2`, 'borrada'); check('borra-tras-confirmar', true);

    // Cada semana.
    await ev(`(() => { document.querySelector('#weekly-on').checked = true; document.querySelector('#weekly-day').value = '3'; document.querySelector('#weekly-hour').value = '6'; document.querySelector('#quality-weekly button').click(); })()`); await until(says('Próxima: '), 'semana guardada');
    const { schedule } = await (await fetch(origin + '/api/quality')).json(); check('guarda-la-semana', schedule.enabled && schedule.day === 3 && schedule.hour === 6 && new Date(schedule.next).getDay() === 3 && new Date(schedule.next).getHours() === 6); check('cabe-en-el-escritorio', await fits(1440));
    await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 1, mobile: true }); await open('/quality.html'); await until(`!!document.querySelector('#weekly-on')`, 'teléfono'); await press('Añadir una pregunta'); check('cabe-en-el-telefono', await fits(390)); await shot('4-telefono');
    check('sin-errores-de-script', errors.length === 0, errors.join(' · ') || undefined);
    console.log('PASS ' + checks + ' comprobaciones');
  } catch (e) { try { await shot('fallo'); } catch { } console.error(String(e.stack || e)); process.exitCode = 1; }
  finally { if (ws) { try { await cdp('Browser.close'); } catch { } ws.close(); } await stop(browser); await stop(web); provider.close(); }
})();
