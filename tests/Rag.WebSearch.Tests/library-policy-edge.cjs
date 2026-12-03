'use strict';
// Real installed Edge, own profile, synthetic in-process QA host. No external provider or user profile.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,phase]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5078','5079','5197'].includes(new URL(origin).port)||fs.existsSync(out))throw Error('Fresh isolated loopback QA required');
fs.mkdirSync(out,{recursive:true});const checks=[],pending=new Map();let browser,ws,seq=0;
const write=(name,v)=>fs.writeFileSync(path.join(out,name),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error(method+' timeout'))},15000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value};
const until=async expression=>{for(let n=0;n<150;n++){if(await ev(expression))return;await wait(100)}throw Error('UI wait: '+expression)};
const shot=async name=>fs.writeFileSync(path.join(out,name+'.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
const button=text=>`[...document.querySelectorAll('button')].find(e=>e.textContent===${JSON.stringify(text)})`;
const enter=async()=>{await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',windowsVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13})};
const press=async text=>{await ev(`${button(text)}.focus();true`);await enter()};
const go=async route=>cdp('Page.navigate',{url:origin+route});
(async()=>{try{
 const marker=await(await fetch(origin+'/qa-marker')).json();if(marker.synthetic!==true||marker.kind!=='web-library-policy')throw Error('Synthetic QA marker required');
 const profile=path.join(path.resolve(out),'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)']||process.env.ProgramFiles,'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{stdio:'ignore',windowsHide:true});
 const active=path.join(profile,'DevToolsActivePort');for(let i=0;i<100&&!fs.existsSync(active);i++)await wait(100);
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});
 ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1365,height:900,deviceScaleFactor:1,mobile:false});
 await go('/ask.html');await until("!!document.querySelector('#ask-question')");
 const ask=async q=>{await ev(`(()=>{const e=document.querySelector('#ask-question');e.value=${JSON.stringify(q)};e.dispatchEvent(new Event('input',{bubbles:true}));e.focus();return true})()`);await enter();await until("!document.querySelector('#ask-question').disabled&&document.querySelectorAll('.ask-turn').length>0")};
 await ask('ZZQXNOEXISTE QWZJX');
 if(phase==='blocked'){
  check('Pregunta-blocked-reason-visible',await ev("document.querySelector('.ask-thread').innerText.includes('no está permitida para esta biblioteca')"));
  check('no-web-results-or-retry-button',await ev(`!document.querySelector('.ask-web-results a')&&!${button('Buscar también en la web')}`));
  check('blocked-is-not-presented-as-a-web-source',await ev("document.querySelector('.ask-web h3').innerText==='Búsqueda web no realizada'"));
  await ev("document.querySelector('.ask-web').scrollIntoView({block:'center'});true");await shot('Pregunta-sin-salida-web');
  check('no-horizontal-overflow',await ev("document.documentElement.scrollWidth<=innerWidth"));
  await ask('TEMA');await until("document.querySelector('.ask-sources')?.innerText.includes('regla.md')");
  check('local-document-citations-still-visible',await ev("document.querySelector('.ask-sources').innerText.includes('revision')"));await shot('Preguntar-biblioteca-excluida');
  await go('/settings.html');await until("!!document.querySelector('#web-restrict-libraries')");
  check('saved-scope-and-current-library-visible',await ev("document.querySelector('#web-restrict-libraries').checked&&document.querySelector('#web-libraries').value==='other'&&document.body.innerText.includes('Biblioteca actual: synthetic')"));
  await ev("document.querySelector('#web-libraries').value='synthetic';document.querySelector('#web-libraries').dispatchEvent(new Event('input',{bubbles:true}));true");
  await press('Revisar cambios');await until(`!${button('Guardar')}.hidden`);
  check('preview-names-new-library-scope',await ev("document.querySelector('.settings-changes').innerText.includes('bibliotecas: synthetic')"));
  await press('Guardar');await until("document.body.innerText.includes('Configuración guardada')");await shot('Configuracion-biblioteca-autorizada');
  check('restart-requirement-visible',await ev("document.body.innerText.includes('Reinicia RAG')"));
 }else{
  await until("document.querySelector('.ask-web-results a')");
  check('authorized-after-restart-web-results-render',await ev("document.querySelector('.ask-web-results a').href==='https://bueno.example/normas'"));
  check('web-links-separated-from-document-citations',await ev("!!document.querySelector('.ask-web')&&!document.querySelector('.ask-sources .ask-web-results')"));
  await shot('Preguntar-biblioteca-autorizada');
 }
 write('result.json',{passed:checks.length,phase,browser:await cdp('Browser.getVersion'),synthetic:true,origin});
 }catch(e){try{await shot('failure');write('failure-body.json',await ev('document.body.innerText'))}catch{}write('failure.json',{error:String(e.stack)});process.exitCode=1;console.error(String(e));}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}if(browser&&browser.exitCode===null){browser.kill();await new Promise(r=>browser.once('exit',r))}write('closed.json',{browserClosed:true})}
})();
