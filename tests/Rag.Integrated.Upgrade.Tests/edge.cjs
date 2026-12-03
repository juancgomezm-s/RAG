'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,phase,shared]=process.argv.slice(2);
const crypto=require("node:crypto");
if(!path.isAbsolute(shared)||!fs.existsSync(path.join(shared,"fixtures/manifest.json")))throw Error("Own synthetic upgrade root required");
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},120000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(marker.qaOnly!==true||marker.synthetic!==true)throw Error('Synthetic QA marker required');
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||process.env.ProgramFiles,'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 const savedFile=path.join(shared,'saved-document.json');
 const post=async(route,body)=>ev(`(async()=>{const r=await fetch(${JSON.stringify(route)},{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(${JSON.stringify(body)})});const value=await r.json();if(!r.ok)throw Error('HTTP '+r.status+' '+JSON.stringify(value));return value})()`);
 const go=async route=>{await cdp('Page.navigate',{url:origin+route});if(route.startsWith('/#'))await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");};
 const enter=async()=>{await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',unmodifiedText:'\r',windowsVirtualKeyCode:13,nativeVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});};
 const press=async text=>{await ev(`(()=>{const e=[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(text)});if(!e||e.disabled||e.hidden)throw Error('Unavailable '+${JSON.stringify(text)});e.focus();return true})()`);await enter();};
 const field=label=>`[...document.querySelectorAll('label')].find(l=>l.textContent.trim().startsWith(${JSON.stringify(label)})).querySelector('input,textarea,select')`;
 const fill=async(label,value)=>ev(`(()=>{const e=${field(label)};e.value=${JSON.stringify(value)};e.dispatchEvent(new Event('input',{bubbles:true}));return true})()`);
 const ask=async q=>{await ev(`document.querySelector('#mode').value='lexical';document.querySelector('#query').value=${JSON.stringify(q)};document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#submit').click();true`);};
 await go('/#consulta');
 if(phase==='before'){
  const sync=await post('/api/library/sync',{maxDocuments:1,prepareProductCards:true});check('baseline-real-PDF-ingestion',sync.outcome==='Published'&&sync.library.publishedDocuments===1);
  await ev("document.querySelector('#reload').click();true");await until("!document.querySelector('#reload').disabled");
 }
 if(phase==='revoked'){
  await ask('Prisma Control');await until("!document.querySelector('#submit').disabled&&document.querySelector('#query-status').innerText.startsWith('Sin resultados')");
  check('revoked-search-no-image',await ev("!document.querySelector('#results img')"));
  const saved=JSON.parse(fs.readFileSync(savedFile,'utf8'));const response=await fetch(origin+saved.image);check('revoked-direct-image-denied',response.status===409);
  await cdp('Page.navigate',{url:origin+saved.wrapper});await until("document.body.innerText.includes('Cita ajena')");check('revoked-saved-link-explicit-in-Edge',await ev("!document.querySelector('img,iframe,object,embed')"));await shot('revoked');
 }else{
  await ask('Prisma Control');await until("document.querySelector('#results img')?.complete&&document.querySelector('#results img').naturalWidth>0&&!document.querySelector('#submit').disabled");
  check('document-card-and-real-render',await ev("document.querySelector('#results').innerText.includes('ZX30')&&document.querySelector('#results').innerText.includes('página original 2')&&!document.querySelector('#results iframe,#results embed,#results object')"));
  const rgb=await ev("(()=>{const img=document.querySelector('#results img'),c=document.createElement('canvas');c.width=img.naturalWidth;c.height=img.naturalHeight;c.getContext('2d').drawImage(img,0,0);return [...c.getContext('2d').getImageData(30,30,1,1).data].slice(0,3)})()");
  check('correct-red-illustration-pixels',rgb.every((x,i)=>Math.abs(x-[210,30,40][i])<=2));
  const result=await post('/api/search',{query:'Prisma Control',mode:'lexical'}),citation=result.sourcePage.citation,route='/api/evidence/'+citation.resultId+'/'+citation.id;
  const info=await(await fetch(origin+route)).json(),image=result.sourcePage.figures[0].imageUrl,raw=Buffer.from(await(await fetch(origin+image)).arrayBuffer());
  const current={route,image,wrapper:'/evidence/'+citation.resultId+'/'+citation.id+'/pdf?query=Prisma%20Control',version:info.snapshotId,sourceSha256:info.sourceSha256,page:info.page,pngSha256:crypto.createHash('sha256').update(raw).digest('hex')};
  if(phase==='before')fs.writeFileSync(savedFile,JSON.stringify(current,null,2));else check('saved-citation-version-page-image-preserved',JSON.stringify(current)===JSON.stringify(JSON.parse(fs.readFileSync(savedFile,'utf8'))));
  await clickText('#results button','Ver cita de la página 2');await until("document.querySelector('#evidence-body').innerText.includes('ZX30')");check('document-citation-opens',await ev("document.querySelector('#evidence-body').innerText.includes('Página 2')"));await ev("document.querySelector('#results img').scrollIntoView();true");await shot('document-and-citation');
  await cdp('Page.navigate',{url:origin+current.wrapper});await until("document.querySelector('figure img')?.complete&&document.querySelector('figure img').naturalWidth>0");check('saved-original-page-opens-with-illustration',await ev("document.body.innerText.includes('página 2')"));await shot('saved-original-page');
  const generation=JSON.parse(fs.readFileSync(path.join(shared,'generation-profile.json'),'utf8'));
  if(phase==='before'){
   await go('/admin.html');await until("document.querySelector('#admin-directory')");
   const applied=await post('/api/inference/apply',{kind:'generation',profile:generation,expectedRevision:0});check('baseline-persisted-512-profile-through-supported-route',applied.revision===1);
  }
  const inference=await(await fetch(origin+'/api/inference')).json();
  check('active-local-settings-preserved',inference.generation.source==='interfaz'&&inference.generation.profile.maxOutputTokens===512&&inference.generation.profile.digest===generation.digest&&inference.generation.status.model===generation.model&&inference.warnings.length===0);
  write('inference-metadata.json',{revision:inference.revision,generation:inference.generation,embeddings:inference.embeddings,statusWarnings:inference.warnings});
  await go('/pilot.html');await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Guardar objetivos')");
  if(phase==='before'){
   await fill('RPO máximo','30');await fill('Responsable de operación','Operador sintético de actualización');await fill('Usuarios del piloto','Lectores ficticios');await fill('Acordado por','Revisor sintético; simulación');await press('Guardar objetivos');
   await until("[...document.querySelectorAll('button')].find(b=>b.textContent==='Guardar objetivos')?.disabled===false");
   await fill('Qué se observó','Incidente previo sintético');await press('Registrar incidente');await until("document.body.innerText.includes('Incidente previo sintético')");
  }
  check('F6-objectives-persisted',await ev(`(${field('Responsable de operación')}).value==='Operador sintético de actualización'`));check('F6-previous-incident-visible',await ev("document.body.innerText.includes('Incidente previo sintético')"));
  if(phase==='after'){
   await fill('RPO máximo','0');await fill('Qué se observó','');
   await ev("(()=>{window.__originalFetch=window.fetch;window.__held={};window.__delivered=[];window.fetch=async(...args)=>{const r=await window.__originalFetch(...args),key=String(args[0]).endsWith('/objectives')?'objectives':String(args[0]).endsWith('/incidents')?'incidents':null;if(key&&args[1]?.method==='POST'){const body=await r.text();window.__held[key]={status:r.status};await new Promise(resolve=>window.__held[key].release=resolve);window.__delivered.push(key);return new Response(body,{status:r.status,headers:r.headers});}return r;};return true})()");
   await press('Guardar objetivos');await until('!!window.__held.objectives?.release');await press('Registrar incidente');await until('!!window.__held.incidents?.release');
   await fill('Qué se observó','BORRADOR sintético preservado');await ev(`window.__focus=${field('Qué se observó')};window.__focus.focus();true`);
   await ev('window.__held.incidents.release();true');await until("![...document.querySelectorAll('button')].find(b=>b.textContent==='Registrar incidente').disabled");
   await ev('window.__held.objectives.release();true');await until("![...document.querySelectorAll('button')].find(b=>b.textContent==='Guardar objetivos').disabled");
   check('F6-inverted-real-errors',await ev("window.__held.objectives.status===400&&window.__held.incidents.status===400&&window.__delivered.join(',')==='incidents,objectives'"));
   check('F6-focus-and-pending-text-preserved',await ev("document.activeElement===window.__focus&&window.__focus.value==='BORRADOR sintético preservado'"));
   check('F6-independent-error-announcements',await ev("document.querySelector('[aria-label=\"Estado de objetivos\"]').innerText.startsWith('Objetivos:')&&document.querySelector('[aria-label=\"Estado de incidentes\"]').innerText.startsWith('Incidentes:')"));
   await shot('F6-concurrent-errors');await ev('window.fetch=window.__originalFetch;true');
   await fill('RPO máximo','30');await press('Guardar objetivos');await until("document.querySelector('[aria-label=\"Estado de objetivos\"]').innerText.includes('Objetivos registrados')");
   await fill('Qué se observó','Incidente integrado sintético');await press('Registrar incidente');await until("document.body.innerText.includes('Incidente integrado sintético')");check('F6-success-after-errors',await ev("document.body.innerText.includes('Incidente previo sintético')"));
   await go('/admin.html');await until("document.querySelector('[data-readiness]')?.dataset.readiness==='Loaded'");
   check('Admin-read-only-loaded-state',await ev("document.querySelector('#points-source-readiness').innerText.includes('No se ha ejecutado')"));await press('Verificar control sintético');await until("document.querySelector('[data-readiness]').dataset.readiness==='Ready'");
   check('Admin-safe-explicit-readiness',await ev("document.querySelector('#points-source-readiness').innerText.includes('fixture cerrada')&&!/Juan Carlos|E001|P102|1,300/.test(document.querySelector('#points-source-readiness').innerText)"));await shot('Administration');
   await go('/#consulta');
   for(const [q,status] of [['¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?','Available'],['¿Cuántos puntos tiene Juan Carlos?','Available'],['¿Cómo ganó sus puntos Juan Carlos?','Available'],['¿Cuántos puntos tiene Sin Movimientos?','Partial'],['¿Cuántos puntos tiene Alex Ríos?','NeedsClarification'],['¿Cuántos puntos tiene Persona Inexistente?','NotFound']]){
    await ask(q);await until(`document.querySelector('.points-answer')?.dataset.disposition===${JSON.stringify(status)}&&!document.querySelector('#submit').disabled`);
    if(q.includes('último pedido')){check('normal-Consulta-complete-business-facts',await ev("document.querySelector('.points-balance').innerText.includes('1,300')&&document.querySelector('#results').innerText.includes('P102')"));await clickText('#results button','Ver cita de saldo');check('business-citation-opens',await ev("document.querySelector('#evidence-body').innerText.includes('example.points')"));await shot('business');}
    if(status==='Partial')check('unknown-balance-never-zero-or-previous-value',await ev("document.querySelector('#results').innerText.includes('Saldo desconocido')&&!/P102|1,300|Saldo documentado: 0/.test(document.querySelector('#results').innerText)"));
    else if(status!=='Available')check('no-stale-facts-'+status,await ev("!document.querySelector('.points-balance,.points-citation')&&!document.querySelector('#results').innerText.includes('P102')"));
   }
   await ask('Prisma Control');await until("document.querySelector('#results img')?.complete&&document.querySelector('#results img').naturalWidth>0&&!document.querySelector('.points-answer')");check('document-query-after-business-still-works',await ev("document.querySelector('#results').innerText.includes('ZX30')"));
  }
 }
 check('no-script-errors',errors.length===0);write('network.json',requests);write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),phase,origin,viewport:'1440x1000',syntheticOnly:true});console.log(JSON.stringify({phase,passed:checks.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{body:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
