'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,mode]=process.argv.slice(2);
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
 const edge=path.join(process.env['ProgramFiles(x86)']||process.env.ProgramFiles,'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});

 const state=()=>ev("document.querySelector('[data-readiness]').dataset.readiness");
 const text=()=>ev("document.querySelector('#points-source-readiness').innerText");
 const count=async()=> mode.startsWith('program-')?0:(await(await fetch(origin+'/qa/count')).json()).count;
 const scenario=async name=>{if(!(await fetch(origin+'/qa/'+name,{method:'POST'})).ok)throw Error('QA scenario');};
 const press=async label=>{await ev(`(()=>{const b=[...document.querySelectorAll('#points-source-readiness button')].find(b=>b.textContent===${JSON.stringify(label)});if(!b||b.hidden||b.disabled)throw Error('Unavailable control');b.focus();return true})()`);await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',unmodifiedText:'\r',windowsVirtualKeyCode:13,nativeVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});};
 await cdp('Page.navigate',{url:origin+'/admin.html'});
 await until("!!document.querySelector('[data-readiness]')&&document.querySelector('[data-readiness]').dataset.readiness!=='Loading'");
 check('admin-entry-and-maintenance-navigation',await ev("!!document.querySelector('[data-maintenance=fidelizacion]')&&document.querySelector('[data-maintenance=fidelizacion]').getAttribute('href')==='#points-source-readiness'"));
 await ev("document.querySelector('[data-maintenance=fidelizacion]').focus();true");
 await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',unmodifiedText:'\r',windowsVirtualKeyCode:13,nativeVirtualKeyCode:13});
 await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});
 await until("location.hash==='#points-source-readiness'");
 check('keyboard-maintenance-navigation',await ev("document.querySelector('#points-source-readiness').getBoundingClientRect().top>=0&&document.querySelector('#points-source-readiness').getBoundingClientRect().top<innerHeight"));
 check('open-does-not-query-source',await count()===0);
 if(mode==='program-fixture'){
  check('program-loaded-before-explicit-probe',await state()==='Loaded');
  await press('Verificar control sintético');await until("document.querySelector('[data-readiness]').dataset.readiness==='Ready'");
  check('program-closed-fixture-cut-explicit',(await text()).includes('fixture cerrada')&&(await text()).includes('No acredita'));
  const answer=await(await fetch(origin+'/api/points-example?customer=E001')).json();
  check('points-regression-after-probe',answer.balance===1300&&answer.lastOrder?.id==='P102');await shot('program-fixture-ready');
 }else if(mode==='synthetic'){
  check('loaded-not-healthy-before-probe',await state()==='Loaded'&&(await text()).includes('No se ha ejecutado'));
  for(const [name,expected] of [['ready','Ready'],['down','Unavailable'],['denied','AccessDenied'],['partial','Partial'],['changed','Changed'],['empty','Partial'],['recovered','Ready']]){
   await scenario(name);await press('Verificar control sintético');await until(`document.querySelector('[data-readiness]').dataset.readiness===${JSON.stringify(expected)}`);
   check('render-'+name,await state()===expected);
   check('no-person-or-record-disclosure-'+name,!/E001|Juan Carlos|P102|1,?300|points.synthetic|http-points-synthetic/.test(await text()));
   check('keyboard-origin-and-announcement-'+name,await ev("document.activeElement.textContent==='Verificar control sintético'&&document.querySelector('[data-readiness]').getAttribute('role')==='status'"));
   if(name==='ready'||name==='changed'||name==='recovered')await shot(name);
  }
  const last=await count();await press('Revisar configuración');await until("document.querySelector('[data-readiness]').dataset.readiness==='Loaded'");
  check('refresh-clears-observation-without-reading-people',await count()===last&&!(await text()).includes('Comprobación puntual:'));
  const cross=await fetch(origin+'/api/admin/points-source/verify',{method:'POST',headers:{'Content-Type':'application/json'},body:'{}'});
  check('missing-origin-rejected',cross.status===403);
  const invalid=await fetch(origin+'/api/admin/points-source/verify',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:'{"customer":"E001"}'});
  check('person-input-rejected',invalid.status===400&&await count()===last);
  await scenario('service');
  const serviceGet=await fetch(origin+'/api/admin/points-source');
  const servicePost=await fetch(origin+'/api/admin/points-source/verify',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:'{}'});
  check('service-credential-cannot-read-or-probe',serviceGet.status===403&&servicePost.status===403&&await count()===last);
  await scenario('no-admin');await press('Revisar configuración');await until("document.querySelector('[data-readiness]').dataset.readiness==='Error'");
  check('admin-denial-is-explicit-and-clears-previous-ready', (await text()).includes('Sin permiso')&&!(await text()).includes('Lista para')&&await count()===last);
  const denied=await fetch(origin+'/api/admin/points-source/verify',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:'{}'});
  check('probe-permission-required',denied.status===403&&await count()===last);
  await scenario('ready');await press('Revisar configuración');await until("document.querySelector('[data-readiness]').dataset.readiness==='Loaded'");
  await press('Verificar control sintético');await until("document.querySelector('[data-readiness]').dataset.readiness==='Ready'");
  check('recover-after-admin-denial',await state()==='Ready');
 }else{
  check('safe-unprobed-state',await state()===(mode==='unknown'?'Loaded':'Disabled'));
  check('no-probe-offered',await ev("[...document.querySelectorAll('#points-source-readiness button')].find(b=>b.textContent==='Verificar control sintético').hidden"));
  const response=await fetch(origin+'/api/admin/points-source/verify',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:'{}'}),value=await response.json();
  check('no-read-even-explicit-post',response.status===200&&value.checkedUtc===null&&value.canVerify===false&&await count()===0);
  if(mode==='unknown')check('missing-safe-probe-requirement-visible',(await text()).includes('sondeo aprobado'));
  await shot(mode);
 }
 check('layout-fits-desktop',await ev('document.documentElement.scrollWidth<=innerWidth'));
 await cdp('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
 await ev("document.querySelector('#points-source-readiness').scrollIntoView();true");
 check('layout-fits-mobile-emulation',await ev('document.documentElement.scrollWidth<=innerWidth'));await shot('mobile-'+mode);
 check('no-script-errors',errors.length===0);check('only-own-origin',requests.every(x=>x.origin===origin));
 write('network-paths.json',requests);write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),entry:'/admin.html',mode,syntheticOnly:true,viewports:['1440x1000','390x844 emulation'],physicalPhone:false});console.log(JSON.stringify({mode,passed:checks.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{text:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
