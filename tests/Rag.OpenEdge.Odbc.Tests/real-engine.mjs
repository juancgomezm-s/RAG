// Opt-in local lab only. Requires the app already configured against a restricted real Sports2000 account.
// No credentials, arbitrary SQL, external service, npm dependency or fixture provider.
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { spawn } from 'node:child_process';
const [base, evidence] = process.argv.slice(2);
if (!/^http:\/\/127\.0\.0\.1:\d+$/.test(base)) throw Error('Loopback app URL required');
const checks = [];
function check(name, ok) { checks.push({ name, passed: !!ok }); if (!ok) throw Error(name); }
async function api(route, body, method = 'POST') {
  const response = await fetch(base + '/api/remote-database' + route,
    body === undefined ? {} : { method, headers: { 'Content-Type': 'application/json', Origin: base }, body: JSON.stringify(body) });
  return { status: response.status, body: await response.json() };
}
const id = 'native-' + crypto.randomBytes(4).toString('hex');
const draft = { id, name: 'Sports2000 real: cuenta SELECT', providerId: 'openedge-lab', host: '127.0.0.1', port: 51237,
  database: 'sports2000', tlsServerName: 'localhost', dataCatalogId: 'openedge-lab.DataRead',
  schemaRead: { enabled: false }, dataRead: { enabled: true, maxRows: 10, maxBytes: 4096, timeoutSeconds: 15, maxConcurrency: 1 },
  credentialReferenceMode: 'Replace', credentialReference: { id: 'secret-ref:openedge-host' } };
let catalog, review;
async function reviewed(queryId, parameters) {
  const response = await api(`/profiles/${id}/review`, { expectedRevision: 1, operation: 'DataRead', queryId, parameters,
    catalogVersion: catalog.catalogVersion, catalogRevision: catalog.catalogRevision });
  if (response.status !== 200) throw Error('Review failed: ' + response.status);
  return { expectedRevision: 1, operation: 'DataRead', queryId, parameters, catalogVersion: response.body.catalogVersion,
    catalogRevision: response.body.catalogRevision, reviewToken: response.body.reviewToken };
}
let edge, browserControl;
try {
  check('Web registers real provider, not a fixture', (await api('/execution/status')).body.providers.some(p => p.providerId === 'openedge-lab' && p.fixture === null));
  const saved = await api('/profiles', draft); check('Profile created through normal API', saved.status === 200);
  const cat = await api(`/profiles/${id}/queries?operation=DataRead&expectedRevision=1`); catalog = cat.body;
  check('Approved catalog available', cat.status === 200 && catalog.queries.length === 3);
  review = await reviewed('customer-range', { minimum: 1, maximum: 3 });
  let result = await api(`/profiles/${id}/execute`, review);
  fs.writeFileSync(path.join(evidence,'first-read.json'),JSON.stringify(result,null,2));
  const values = result.body.rows?.map(r => Object.fromEntries(Object.entries(r.values).map(([k,v]) => [k.toLowerCase(), v])));
  check('x64 app -> x86 helper -> real SQL returns customers 1,2,3', result.status === 200 && result.body.rowCount === 3 && values.map(r => r.custnum).join(',') === '1,2,3');
  const hash = crypto.createHash('sha256').update(JSON.stringify(result.body.rows)).digest('hex');
  result = await api(`/profiles/${id}/execute`, await reviewed('customer-range', { minimum: 3, maximum: 1 }));
  check('Positional parameters reversed return real empty result', result.status === 200 && result.body.rowCount === 0);
  result = await api(`/profiles/${id}/execute`, await reviewed('excluded-order', {}));
  check('Engine denies SELECT on excluded table', result.status === 403 && !result.body.rows);
  result = await api(`/profiles/${id}/execute`, await reviewed('customer-budget', { minimum: 1, maximum: 3 }));
  check('Row budget rejects without partial rows', result.status === 422 && !result.body.rows);
  result = await api(`/profiles/${id}/execute`, { ...review, reviewToken: undefined });
  check('Missing review rejected', result.status === 409);
  result = await api(`/profiles/${id}/execute`, { ...review, expectedRevision: 2 });
  check('Stale profile rejected', result.status === 409);
  const { reviewToken: unused, ...reviewRequest } = review;
  result = await api(`/profiles/${id}/review`, { ...reviewRequest, queryId: 'UPDATE PUB.Customer SET Name=Name' });
  check('Request cannot introduce SQL or a query ID', result.status === 400);
  result = await api(`/profiles/${id}/review`, { ...reviewRequest, parameters: { minimum: '1 OR 1=1', maximum: 3 } });
  check('Invalid parameter type rejected', result.status === 400);
  const after = await api(`/profiles/${id}/execute`, await reviewed('customer-range', { minimum: 1, maximum: 3 }));
  check('Subsequent reference rows unchanged', after.status === 200 && crypto.createHash('sha256').update(JSON.stringify(after.body.rows)).digest('hex') === hash);

  // Isolated Edge profile; no user profile, no policy/security flags or modified request headers.
  const exe = path.join(process.env['ProgramFiles(x86)'], 'Microsoft/Edge/Application/msedge.exe');
  if (!fs.existsSync(exe) || typeof WebSocket === 'undefined') throw Error('Installed Edge / Node WebSocket unavailable');
  const debugPort = 53286;
  edge = spawn(exe, ['--headless=new', '--no-first-run', '--no-default-browser-check', '--remote-debugging-address=127.0.0.1',
    '--remote-debugging-port=' + debugPort, '--user-data-dir=' + path.join(evidence, 'edge-profile-' + id), 'about:blank'],
    { windowsHide: true, stdio: 'ignore' });
  let pages;
  for (let i=0; i<80; i++) { try { pages = await (await fetch(`http://127.0.0.1:${debugPort}/json/list`)).json(); if (pages.some(p=>p.type==='page')) break; } catch {} await new Promise(r=>setTimeout(r,100)); }
  const ws = new WebSocket(pages.find(p=>p.type==='page').webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{ws.onopen=resolve;ws.onerror=reject;});
  const pending = new Map(); let seq=0;
  ws.onmessage=event=>{const data=JSON.parse(event.data);if(data.id){const p=pending.get(data.id);pending.delete(data.id);data.error?p.reject(Error(data.error.message)):p.resolve(data.result);}};
  const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++seq;const timer=setTimeout(()=>{pending.delete(n);reject(Error('CDP timeout: '+method));},15000);pending.set(n,{resolve:v=>{clearTimeout(timer);resolve(v);},reject:e=>{clearTimeout(timer);reject(e);}});ws.send(JSON.stringify({id:n,method,params}));});
  browserControl=cdp;
  const evaluate=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.text);return r.result.value;};
  const until=async expression=>{for(let i=0;i<200;i++){if(await evaluate(expression))return;await new Promise(r=>setTimeout(r,100));}
    fs.writeFileSync(path.join(evidence,'edge-last-state.txt'),String(await evaluate(`document.querySelector('.remote-db-read')?.innerText ?? document.body.innerText`)));
    const picture=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:true});fs.writeFileSync(path.join(evidence,'edge-failure.png'),Buffer.from(picture.data,'base64'));
    throw Error('DOM condition timed out: '+expression);};
  const click=async text=>evaluate(`(()=>{const b=[...document.querySelectorAll('#remote-database-maintenance button')].find(x=>x.textContent===${JSON.stringify(text)});if(!b||b.disabled)throw Error('Button unavailable');b.click();return true})()`);
  await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
  await cdp('Page.navigate',{url:base});
  // Wait for the ordinary shell's initial refresh, then use its visible navigation.
  await until(`document.querySelector('#workspace-status')?.textContent.includes('Espacio local') && document.querySelector('#reload')?.disabled===false`);
  await evaluate(`document.querySelector('a[data-nav="mantenimientos"]').click()`);
  await until(`document.querySelector('#mantenimientos')?.hidden===false`);
  await evaluate(`document.querySelector('a[data-maintenance-nav="bases-remotas"]').click()`);
  await until(`!!document.querySelector('#remote-database-maintenance input[name="id"]')`);
  await click(draft.name);
  await click('Ver consultas autorizadas');
  await until(`!!document.querySelector('#remote-db-parameters input[name="minimum"]')`);
  await evaluate(`(()=>{const e=[...document.querySelectorAll('.remote-db-read select')].find(x=>[...x.options].some(o=>o.value==='customer-range'));e.value='customer-range';e.dispatchEvent(new Event('change',{bubbles:true}));return true})()`);
  async function fill(min,max) { await evaluate(`(()=>{for(const [n,v] of [['minimum',${min}],['maximum',${max}]]){const e=document.querySelector('#remote-db-parameters input[name="'+n+'"]');e.value=String(v);e.dispatchEvent(new Event('input',{bubbles:true}));}return true})()`); }
  async function runUi() { await click('Revisar consulta');await until(`!document.querySelector('#remote-db-execute').disabled`);await click('Ejecutar lectura');await until(`!document.querySelector('.remote-db-read').getAttribute('aria-busy') || document.querySelector('.remote-db-read').getAttribute('aria-busy')==='false'`); }
  await fill(1,3);await runUi();
  await until(`document.querySelectorAll('.remote-db-read-result tbody tr').length===3`);
  check('Edge normal Bases UI renders 3 real rows', await evaluate(`document.querySelectorAll('.remote-db-read-result tbody tr').length===3`));
  const screenshot = await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:true});
  fs.writeFileSync(path.join(evidence,'edge-real-read.png'),Buffer.from(screenshot.data,'base64'));
  await fill(3,1);await runUi();
  await until(`document.querySelector('.remote-db-read-result').textContent.includes('0 filas')`);
  check('Edge empty read removes earlier rows', await evaluate(`document.querySelectorAll('.remote-db-read-result tbody tr').length===0`));
  await evaluate(`(()=>{const e=[...document.querySelectorAll('.remote-db-read select')].find(x=>[...x.options].some(o=>o.value==='excluded-order'));e.value='excluded-order';e.dispatchEvent(new Event('change',{bubbles:true}));return true})()`);
  await runUi();
  await until(`document.querySelector('.remote-db-read').textContent.includes('Esta operación no está autorizada')`);
  check('Edge shows actual engine denial with no old data', await evaluate(`!document.querySelector('.remote-db-read-result tbody tr')`));
  const denied = await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:true});
  fs.writeFileSync(path.join(evidence,'edge-denied-read.png'),Buffer.from(denied.data,'base64'));
  await cdp('Browser.close');ws.close();
} finally {
  if(browserControl && edge?.exitCode===null) { try { await browserControl('Browser.close'); } catch {} }
  if (edge && edge.exitCode === null) edge.kill();
  fs.writeFileSync(path.join(evidence,'app-engine-results.json'),JSON.stringify({checks,passed:checks.filter(x=>x.passed).length,failed:checks.filter(x=>!x.passed).length,profile:id,edgePid:edge?.pid,viewport:{width:1440,height:1000},at:new Date().toISOString()},null,2));
  console.log(JSON.stringify({passed:checks.filter(x=>x.passed).length,failed:checks.filter(x=>!x.passed).length}));
}
