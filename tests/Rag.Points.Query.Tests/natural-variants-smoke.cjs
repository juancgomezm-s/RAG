'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},15000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(marker.qaOnly!==true||marker.synthetic!==true)throw Error('Synthetic QA marker required');
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await cdp('Page.navigate',{url:origin+'/#consulta'});
 await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");
 const contracts=await(await fetch(origin+'/qa/intents')).json();
 for(let i=0;i<contracts.length;i++)check('intent-contract-parity-'+i,await ev(`window.pointsQuery.matches(${JSON.stringify(contracts[i].question)})`)===contracts[i].accepts);

 const submit=async q=>ev(`document.querySelector('#query').value=${JSON.stringify(q)};document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#submit').click();true`);
 const disposition=expected=>until(`document.querySelector('.points-answer')?.dataset.disposition===${JSON.stringify(expected)}&&!document.querySelector('#submit').disabled`);
 const scenario=async mode=>{if(!(await fetch(origin+'/qa/scenario/'+mode,{method:'POST',headers:{Origin:origin}})).ok)throw Error('QA setup');};
 const text=()=>ev("document.querySelector('#results').innerText");
 await scenario('down-orders');
 await submit('¿Cuántos puntos tiene Juan Carlos?');await disposition('Available');
 check('short-balance-only-order-outage-independent',await ev("document.querySelector('.points-balance').innerText.includes('1,300')&&!document.querySelector('#results').innerText.includes('Movimientos documentados')&&!document.querySelector('#results').innerText.includes('Ultimo pedido')"));
 await clickText('#results button','Ver cita de saldo');
 check('short-opens-own-citation',await ev("document.querySelector('#evidence-body').innerText.includes('example.points')&&!document.querySelector('#evidence-body').innerText.includes('example.last-order')"));await shot('balance-only');
 for(const verb of ['ganó','consiguió']){
  await submit(`¿Cómo ${verb} sus puntos Juan Carlos?`);await disposition('Available');
  check('movements-only-'+verb,await ev("!document.querySelector('.points-balance')&&document.querySelector('#results').innerText.includes('Movimientos documentados')&&document.querySelector('#results').innerText.includes('Canje C10')&&!document.querySelector('#results').innerText.includes('Ultimo pedido')&&!document.querySelector('#evidence-body').innerText.includes('example.last-order')"));
  await clickText('#results button','Ver cita de movimiento');
  check('movement-citation-'+verb,await ev("document.querySelector('#evidence-body').innerText.includes('example.points')"));
 }await shot('movements-only');
 await scenario('ready');await submit('¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?');await disposition('Available');
 check('full-question-retains-all-facts',await ev("!!document.querySelector('.points-balance')&&document.querySelector('#results').innerText.includes('P102')&&document.querySelector('#results').innerText.includes('Canje C10')"));
 write('full-question.json',{question:'¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?',entry:origin+'/#consulta',text:await text(),synthetic:true,realBusinessData:false});await shot('full-question');
 await submit('¿Cuántos puntos tiene Cero Documentado?');await disposition('Available');
 check('zero-proven-without-unrequested-missing-order', (await text()).includes('Saldo documentado: 0 puntos.'));
 await submit('¿Cuántos puntos tiene Sin Movimientos?');await disposition('Partial');
 check('unknown-not-zero',(await text()).includes('Saldo desconocido')&&!(await text()).includes('Saldo documentado: 0'));
 await submit('¿Cómo ganó sus puntos Alex Ríos?');await disposition('NeedsClarification');
 check('ambiguous-name-no-figures',await ev("document.querySelectorAll('.points-choice').length===2&&!document.querySelector('.points-citation,.points-balance')"));
 await scenario('restricted');await submit('¿Cómo ganó sus puntos Alex Ríos?');await disposition('Partial');
 check('unauthorized-homonym-not-exposed',!(await text()).includes('Cuenta Sur')&&!await ev("!!document.querySelector('.points-choice')"));
 await submit('¿Cuántos puntos tiene Persona Inexistente?');await disposition('NotFound');
 check('notfound-no-stale-facts',!await ev("!!document.querySelector('.points-citation,.points-balance')"));
 for(const [mode,status] of [['down','SourceUnavailable'],['down-points','SourceUnavailable'],['incomplete-record','IncompleteSource'],['changed-identity','SourceChanged']]){
  await scenario(mode);await submit('¿Cómo ganó sus puntos Juan Carlos?');await disposition(status);
  check('safe-'+mode,!await ev("!!document.querySelector('.points-citation,.points-balance')")&&!/P102|1,300/.test(await text()));
  check('explains-'+mode,(await text()).length>30&&(await ev("document.querySelector('#evidence-body').innerText")).includes('No hay citas'));
 }
 await scenario('ready');await submit('¿Cuántos puntos tiene Juan Carlos según el manual?');await disposition('NeedsQuestionClarification');
 check('mixed-personal-context-no-documentary-substitute',!await ev("!!document.querySelector('.points-balance,.points-citation')"));
 await submit('¿Cuántos puntos tiene Juan Carlos?');await disposition('Available');
 check('later-success-clears-error',await ev("!!document.querySelector('.points-balance')&&!document.querySelector('#results').innerText.includes('No se pueden determinar')"));
 for(const q of ['¿Cuántos puntos tiene un polígono?','¿Cómo ganó sus puntos el cliente según el manual?','¿Cuántos puntos tiene customer.points?','¿Qué criterios de puntos explica el manual?']){
  check('documentary-client-not-intercepted-'+q,await ev(`!window.pointsQuery.matches(${JSON.stringify(q)})`));
 }
 check('no-name-sent-to-search-or-inference',requests.every(r=>r.origin===origin&&r.path!=='/api/search'&&!['/api/answer','/api/chat','/v1/chat/completions','/api/embed'].includes(r.path)));
 check('no-script-errors',errors.length===0);write('network-paths.json',requests);
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),origin,entry:'normal Consulta, real reader and UI; in-memory synthetic HTTP source',physicalPhone:false});console.log(JSON.stringify({passed:checks.length}));
}catch(e){write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
