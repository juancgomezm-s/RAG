'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,phase]=process.argv.slice(2);const before=phase==='before';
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

 const button=text=>`[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(text)})`;
 const labels={objectives:'Guardar objetivos',incidents:'Registrar incidente'};
 const input=label=>`[...document.querySelectorAll('label')].find(l=>l.textContent.trim().startsWith(${JSON.stringify(label)})).querySelector('input,textarea,select')`;
 const fill=async(label,value)=>ev(`(()=>{const i=${input(label)};i.value=${JSON.stringify(value)};i.dispatchEvent(new Event('input',{bubbles:true}));return true})()`);
 const press=async key=>{await ev(`${button(labels[key]??key)}.focus();true`);await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',unmodifiedText:'\r',windowsVirtualKeyCode:13,nativeVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});};
 const load=async()=>{await cdp('Page.navigate',{url:origin+'/pilot.html'});await until(`!!${button('Guardar objetivos')}&&!!${button('Registrar incidente')}&&!!${button('Registrar recorrido')}`);};
 const setup=async()=>{
  await fill('RPO máximo','0');await fill('Responsable de operación','Responsable ficticio');await fill('Usuarios del piloto','Lectores ficticios');await fill('Acordado por','Revisor ficticio');await fill('Qué se observó','');
  await ev(`(()=>{window.__fetch=window.fetch;window.__held={};window.__announcements=[];window.__delivery=[];new MutationObserver(records=>{for(const record of records){const e=(record.target.nodeType===3?record.target.parentElement:record.target)?.closest('[role="status"]');if(e?.textContent)window.__announcements.push(e.textContent);}}).observe(document.querySelector('#pilot-root'),{childList:true,characterData:true,subtree:true});window.fetch=async(...args)=>{const response=await window.__fetch(...args);const route=String(args[0]);const key=route==='/api/admin/pilot/objectives'?'objectives':route==='/api/admin/pilot/incidents'?'incidents':null;if(key&&args[1]?.method==='POST'&&!window.__held[key]){const body=await response.text();window.__held[key]={status:response.status};await new Promise(resolve=>window.__held[key].release=resolve);window.__delivery.push(key);return new Response(body,{status:response.status,headers:response.headers});}return response;};return true})()`);
 };
 const hold=async key=>{await press(key);await until(`!!window.__held.${key}?.release`);};
 const release=async key=>{await ev(`window.__held.${key}.release();true`);await until(`!${button(labels[key])}.disabled`);};
 const focusDraft=async()=>{await ev(`window.__focus=${input('Responsable de operación')};window.__focus.focus();true`);await cdp('Input.insertText',{text:' borrador'});};
 for(const [first,second] of [['objectives','incidents'],['incidents','objectives']]){
  await load();await setup();await hold(first);await hold(second);await focusDraft();
  check('actual-two-validation-failures-'+first,await ev('window.__held.objectives.status===400&&window.__held.incidents.status===400'));
  await release(second);
  check((before?'reproduced-focus-stolen-':'focus-preserved-')+second,await ev(before?`document.activeElement===${button(labels[second])}`:'document.activeElement===window.__focus'));
  await focusDraft();await release(first);
  check((before?'reproduced-late-error-uses-last-action-':'late-error-keeps-user-focus-')+first,await ev(before?`document.activeElement===${button(labels[second])}`:'document.activeElement===window.__focus'));
  check('inverted-real-response-order-'+first,await ev(`window.__delivery.join(',')===${JSON.stringify(second+','+first)}`));
  if(!before){
   check('independent-announcements-'+first,await ev("document.querySelector('[aria-label=\"Estado de objetivos\"]').textContent.includes('Objetivos:')&&document.querySelector('[aria-label=\"Estado de incidentes\"]').textContent.includes('Incidentes:')&&window.__announcements.some(x=>x.startsWith('Objetivos:'))&&window.__announcements.some(x=>x.startsWith('Incidentes:'))"));
   check('forms-remain-correctable-'+first,await ev(`!${button(labels.objectives)}.disabled&&!${button(labels.incidents)}.disabled`));
  }
 }
 await load();await setup();await hold('objectives');await fill('Qué se observó','Incidente sintético confirmado');await hold('incidents');
 check('actual-success-and-validation-pair',await ev('window.__held.objectives.status===400&&window.__held.incidents.status===200'));
 await ev(`window.__save=${button(labels.objectives)};window.__report=${button(labels.incidents)};window.__owner=${input('Responsable de operación')};window.__description=${input('Qué se observó')};true`);
 await fill('Responsable de operación','BORRADOR objetivos posterior');await fill('Qué se observó','BORRADOR incidente siguiente');await fill('Notas','BORRADOR recorrido pendiente');await ev(`window.__description.focus();true`);
 await release('incidents');await until("document.querySelector('#pilot-root').innerText.includes('Incidente sintético confirmado')");
 if(before){
  check('reproduced-refresh-rebuilds-pending-buttons',await ev('!window.__save.isConnected&&!window.__report.isConnected'));
  check('reproduced-refresh-erases-pending-drafts',await ev(`(${input('Responsable de operación')}).value!=='BORRADOR objetivos posterior'&&(${input('Qué se observó')}).value!=='BORRADOR incidente siguiente'`));
 }else{
  check('refresh-preserves-origin-controls-and-pending-state',await ev('window.__save.isConnected&&window.__report.isConnected&&window.__save.disabled&&!window.__report.disabled'));
  check('refresh-preserves-all-pending-drafts',await ev(`window.__owner.value==='BORRADOR objetivos posterior'&&window.__description.value==='BORRADOR incidente siguiente'&&(${input('Notas')}).value==='BORRADOR recorrido pendiente'`));
  check('success-does-not-steal-moved-focus',await ev('document.activeElement===window.__description'));
 }
 await ev(`window.__focus=${input('Qué se observó')};window.__focus.focus();true`);await release('objectives');
 if(!before)check('late-failure-after-refresh-preserves-focus',await ev('document.activeElement===window.__focus&&window.__save.isConnected&&!window.__save.disabled'));
 await shot(before?'reproduced-draft-loss':'concurrent-drafts-preserved');
 if(!before){
  // Own error can return focus to its origin when no subsequent user focus movement occurred.
  await press('objectives');await until(`!${button(labels.objectives)}.disabled`);
  check('own-validation-error-restores-own-control',await ev(`document.activeElement===${button(labels.objectives)}`));
  await fill('RPO máximo','15');await press('objectives');await until("document.querySelector('[aria-label=\"Estado de objetivos\"]').textContent.includes('Objetivos registrados')");
  await until(`!${button(labels.objectives)}.disabled`);
  const saved=await(await fetch(origin+'/api/admin/pilot/objectives')).json();check('valid-objectives-actually-persisted',saved.objectives.rpoMinutes===15&&saved.objectives.owner==='BORRADOR objetivos posterior');
  check('objective-success-keeps-other-form-drafts',await ev(`(${input('Qué se observó')}).value==='BORRADOR incidente siguiente'&&(${input('Notas')}).value==='BORRADOR recorrido pendiente'`));
  await fill('Qué se observó','');await press('incidents');await until(`!${button(labels.incidents)}.disabled`);
  check('own-incident-validation-restores-origin',await ev(`document.activeElement===${button(labels.incidents)}`));
  await fill('Qué se observó','Segundo incidente sintético');await press('incidents');await until("document.querySelector('#pilot-root').innerText.includes('Segundo incidente sintético')");
  check('successful-incident-clears-only-submitted-draft',await ev(`(${input('Qué se observó')}).value===''&&(${input('Responsable de operación')}).value==='BORRADOR objetivos posterior'&&(${input('Notas')}).value==='BORRADOR recorrido pendiente'`));
  const incidents=await(await fetch(origin+'/api/admin/pilot/incidents')).json();check('incident-regression-no-duplicate-submit',incidents.items.length===2&&incidents.items.filter(i=>i.description==='Segundo incidente sintético').length===1);

  // A success for a submitted snapshot cannot silently mark later edits as saved.
  await press('Cerrar.');await fill('Resolución y cómo se verificó','Resolución pendiente');
  await ev(`window.__resolution=${input('Resolución y cómo se verificó')};delete window.__held.objectives;true`);
  await fill('Responsable de operación','Snapshot confirmado');await hold('objectives');
  check('real-objective-success-held',await ev('window.__held.objectives.status===200'));
  await fill('Responsable de operación','BORRADOR objetivo siguiente');await ev('window.__resolution.focus();true');await release('objectives');
  await until("document.querySelector('[aria-label=\"Estado de objetivos\"]').textContent.includes('Hay cambios posteriores sin guardar')");
  check('later-objective-draft-stays-explicitly-unsaved',await ev(`(${input('Responsable de operación')}).value==='BORRADOR objetivo siguiente'`));
  const snapshot=await(await fetch(origin+'/api/admin/pilot/objectives')).json();check('only-submitted-objective-snapshot-persisted',snapshot.objectives.owner==='Snapshot confirmado');
  check('refresh-preserves-resolution-editor-and-focus',await ev("window.__resolution.isConnected&&window.__resolution.value==='Resolución pendiente'&&document.activeElement===window.__resolution"));
  await press('Cancelar');check('resolution-cancel-restores-origin',await ev(`![...document.querySelectorAll('label')].some(l=>l.textContent.trim().startsWith('Resolución y cómo se verificó'))&&document.activeElement===${button('Cerrar.')}`));
  await press('Cerrar.');await fill('Resolución y cómo se verificó','Resolución sintética contrastada');await press('Cerrar con esta resolución');
  await until("document.querySelector('[aria-label=\"Estado de incidentes\"]').textContent.includes('Incidente cerrado')");
  const closed=await(await fetch(origin+'/api/admin/pilot/incidents')).json();check('incident-close-regression-persists-resolution',closed.items.some(i=>i.state==='cerrado'&&i.resolution==='Resolución sintética contrastada'));
  await fill('Página','/pilot.html');await fill('Notas','Control sintético; no acredita recorrido humano');await press('Registrar recorrido');
  await until("document.querySelector('[aria-label=\"Estado de recorridos\"]').textContent.includes('Recorrido registrado')");
  const walks=await(await fetch(origin+'/api/admin/pilot/walkthroughs')).json();check('walkthrough-regression-and-other-draft-preserved',walks.items.length===1&&await ev(`(${input('Notas')}).value===''&&(${input('Responsable de operación')}).value==='BORRADOR objetivo siguiente'`));
  check('live-regions-labeled-and-atomic',await ev("[...document.querySelectorAll('[aria-label^=\"Estado de\"]')].every(e=>e.getAttribute('role')==='status'&&e.getAttribute('aria-atomic')==='true')"));await shot('success-and-keyboard-feedback');
 }
 check('no-script-errors',errors.length===0);write('network-paths.json',requests);write('result.json',{passed:checks.length,before,browser:await cdp('Browser.getVersion'),entry:'Actual /pilot.html, keyboard Enter, real F6 POSTs; only response delivery reordered by deterministic promise barriers',syntheticOnly:true,viewport:'1440x1000',physicalAssistiveTechnology:false});console.log(JSON.stringify({passed:checks.length,before}));
}catch(e){try{await shot('failure');write('failure-state.json',{text:await ev('document.body.innerText'),active:await ev('document.activeElement?.outerHTML'),held:await ev('window.__held?Object.keys(window.__held):[]')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
