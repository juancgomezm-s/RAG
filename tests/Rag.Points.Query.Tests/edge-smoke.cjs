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
 const question=name=>`¿Cuántos puntos tiene ${name}, cómo los consiguió y cuál fue su último pedido?`;
 const text=()=>ev("document.querySelector('#results').innerText");
 const submit=async name=>{
  await ev(`(()=>{const q=document.querySelector('#query');q.value=${JSON.stringify(question(name))};q.dispatchEvent(new Event('input',{bubbles:true}));if(document.querySelector('#submit').disabled)throw Error('Normal query is disabled');document.querySelector('#submit').click();return true})()`);
 };
 const disposition=async expected=>until(`document.querySelector('.points-answer')?.dataset.disposition===${JSON.stringify(expected)}&&!document.querySelector('#submit').disabled`);
 const scenario=async name=>{const r=await fetch(origin+'/qa/scenario/'+name,{method:'POST',headers:{Origin:origin}});if(!r.ok)throw Error('QA scenario failed');};
 await submit('Juan Carlos');await disposition('Available');
 check('exact-question-through-normal-Consulta',await ev("document.querySelector('#query').value==='¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?'&&!!document.querySelector('.points-balance')"));
 check('balance-and-independent-order',/1[,.]300 puntos/.test(await text())&&(await text()).includes('P102')&&(await text()).includes('Pedido P100')&&(await text()).includes('Canje C10'));
 check('synthetic-label-and-same-cut', (await text()).includes('Ejemplo ficticio')&&(await text()).includes('http-points-synthetic · r1'));
 for(const label of ['identidad','saldo','movimiento','último pedido']){
  if(label==='identidad')await ev("document.querySelector('.points-answer details').open=true");
  await clickText('#results button','Ver cita de '+label);
  check('visible-citation-'+label,await ev("document.querySelector('#evidence-body').innerText.includes('versión/corte r1')&&document.querySelector('#evidence-body').innerText.includes('Consulta example.')"));
 }
 await shot('complete-with-order-citation');
 await ev("document.querySelector('.points-answer').scrollIntoView()");await shot('complete-answer');
 await submit('Cero Documentado');await disposition('Partial');
 check('proven-zero-with-citation',(await text()).includes('Saldo documentado: 0 puntos.')&&!(await text()).includes('P102'));await shot('zero');
 await submit('Sin Movimientos');await disposition('Partial');
 check('unknown-not-zero', (await text()).includes('Saldo desconocido.')&&!(await text()).includes('Saldo documentado: 0'));
 await submit('Persona Inexistente');await disposition('NotFound');
 check('missing-person-no-stale-facts',!await ev("!!document.querySelector('.points-balance,.points-citation')")&&!/P102|1,300/.test(await text()));
 await submit('Alex Ríos');await disposition('NeedsClarification');
 check('homonym-no-balance',await ev("document.querySelectorAll('.points-choice').length===2&&!document.querySelector('.points-balance,.points-citation')"));await shot('clarification');
 await ev("document.querySelector('.points-choice').click()");await disposition('Partial');
 check('choice-resolved-through-reader',(await text()).includes('Alex Ríos'));
 await scenario('restricted');await submit('Alex Ríos');await disposition('Partial');
 check('unauthorized-homonym-not-exposed',!(await text()).includes('Cuenta Sur')&&!await ev("!!document.querySelector('.points-choice')"));
 for(const [mode,status] of [['down','SourceUnavailable'],['forbidden','PermissionDenied'],['changed-identity','SourceChanged'],['changed-data','SourceChanged']]){
  await scenario(mode);await submit('Juan Carlos');await disposition(status);
  check(mode+'-no-facts-or-citations',!await ev("!!document.querySelector('.points-balance,.points-citation')")&&!/P102|1,300/.test(await text()));
 }
 await shot('changed-cut');
 await scenario('partial');await submit('Juan Carlos');await disposition('Partial');
 check('partial-never-summed',!await ev("!!document.querySelector('.points-balance')")&&(await text()).includes('Lista parcial'));
 await scenario('updated');await submit('Juan Carlos');await disposition('Available');
 check('fresh-source-version',/1[,.]550 puntos/.test(await text())&&(await text()).includes('P103')&&(await text()).includes('http-points-synthetic · r2'));
 await scenario('ready');
 // Force the first real server response to reach the application after the second, even if abort is ignored.
 // Both bodies come from the actual reader. Only delivery order is controlled; no fabricated answers.
 await ev(`(()=>{window.__pointsFetch=window.fetch;window.__lateReady=false;window.__lateReleased=false;let first=true;
 window.fetch=async function(...args){const reply=await window.__pointsFetch.apply(this,args);if(first&&String(args[0]).includes('/api/points-example/by-name?')){first=false;const body=await reply.text();const delayed=new Response(body,{status:reply.status,headers:reply.headers});window.__lateReady=true;await new Promise(r=>window.__releasePoints=r);window.__lateReleased=true;return delayed;}return reply;};return true})()`);
 await submit('Juan Carlos');await until('window.__lateReady===true');
 await submit('Sin Movimientos');await disposition('Partial');
 check('new-response-before-old-delivery',(await text()).includes('Sin Movimientos')&&!/P102|1,300/.test(await text()));
 await ev('window.__releasePoints();true');await until('window.__lateReleased===true');
 // CDP round trip after the promise chain, then inspect the rendered state and evidence.
 await ev('new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve(true))))');
 check('late-first-response-cannot-replace-second',await ev("document.querySelector('#results').innerText.includes('Sin Movimientos')&&!document.querySelector('#results').innerText.includes('Juan Carlos')&&!document.querySelector('#results').innerText.includes('P102')&&!document.querySelector('#evidence-body').innerText.includes('P102')"));
 await ev('window.fetch=window.__pointsFetch;true');await shot('late-response-discarded');
 await ev("document.querySelector('#query').value='cualquier documento';document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}))");
 check('document-query-retained-without-invented-index',await ev("!document.querySelector('#results').childNodes.length&&document.querySelector('#submit').disabled"));
 await cdp('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
 await submit('Juan Carlos');await disposition('Available');
 check('mobile-emulation-no-horizontal-overflow',await ev('document.documentElement.scrollWidth<=innerWidth+1'));await shot('mobile-complete');
 check('no-external-browser-identity-requests',requests.every(r=>r.origin===origin));
 check('points-intent-never-sent-to-document-search',requests.every(r=>r.path!=='/api/search'));
 write('network-paths.json',requests);
 check('no-script-exceptions',errors.length===0);
 write('result.json',{passed:checks.length,failed:0,browser:await cdp('Browser.getVersion'),viewport:{desktop:'1440x1000',mobileEmulation:'390x844'},physicalPhone:false,origin,source:'existing synthetic HTTP reader; in-memory transport, no enterprise connection',entry:'normal #query and #submit'});console.log(JSON.stringify({passed:checks.length,failed:0}));
}catch(e){write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
