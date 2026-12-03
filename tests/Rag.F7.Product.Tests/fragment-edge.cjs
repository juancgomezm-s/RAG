'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,phase]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];let paused=null;const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);/* collect both viewports before asserting */};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},120000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 let input='';for await(const chunk of process.stdin)input+=chunk;const tokens=JSON.parse(input);
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--auth-server-allowlist=127.0.0.1','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Fetch.requestPaused'){paused=m.params.requestId;}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});


 await cdp('Network.setCacheDisabled',{cacheDisabled:true});
 const tab=async()=>{await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Tab',code:'Tab',windowsVirtualKeyCode:9});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Tab',code:'Tab',windowsVirtualKeyCode:9});};
 const metrics=()=>ev("(()=>{const h=document.querySelector('#points-source-readiness h2'),r=h?.getBoundingClientRect();return {heading:r?{top:r.top,bottom:r.bottom,visible:r.top>=0&&r.bottom<=innerHeight}:null,active:document.activeElement?.id||document.activeElement?.tagName,scrollY,innerHeight,open:document.querySelector('#administration-maintenance')?.open}})()");
 const navigate=async(hash,moved=false)=>{
  paused=null;await cdp('Page.navigate',{url:'about:blank'});
  await cdp('Fetch.enable',{patterns:[{urlPattern:origin+'/api/product',requestStage:'Request'}]});
  await cdp('Page.navigate',{url:origin+'/admin.html'+hash});
  for(let i=0;i<200&&!paused;i++)await wait(50);if(!paused)throw Error('Product barrier not reached');
  await until("document.readyState==='complete'&&!document.querySelector('#points-source-readiness')");
  if(moved){await tab();await ev("document.querySelector('main a').focus();window.expectedFocus=document.activeElement;true");}
  await cdp('Fetch.continueRequest',{requestId:paused});paused=null;await cdp('Fetch.disable');
  await until("!!document.querySelector('#points-source-readiness')&&document.querySelector('#administration-maintenance').open");
  // Drain layout frames; the network delay itself is an explicit held-request barrier, not a sleep.
  await ev("new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)))");
 };
 for(const mobile of [false,true]){
  const label=mobile?'mobile':'desktop';await cdp('Emulation.setDeviceMetricsOverride',{width:mobile?390:1440,height:mobile?844:1000,deviceScaleFactor:1,mobile});
  await cdp('Network.setExtraHTTPHeaders',{headers:{}});
  await navigate('#points-source-readiness');let m=await metrics();write(label+'-cold.json',m);await shot(label+'-cold');
  check(label+'-cold-heading-visible',m.heading?.visible);
  await tab();let next=await ev("(()=>{const n=document.activeElement;return {inside:!!n.closest('#points-source-readiness'),label:n.textContent,id:n.id}})()");write(label+'-cold-next-tab.json',next);check(label+'-cold-keyboard-in-section',next.inside);
  // Explicit later navigation to the same saved fragment, after the full asynchronous render.
  await ev("location.hash='';document.querySelector('#administration-maintenance').open=false;scrollTo(0,0);true");
  await ev("(()=>{const a=document.createElement('a');a.href='#points-source-readiness';a.textContent='Enlace guardado';a.id='saved-link-qa';document.querySelector('main').prepend(a);a.focus();a.click();return true})()");
  await until("document.querySelector('#administration-maintenance').open");await ev("new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)))");m=await metrics();write(label+'-later.json',m);await shot(label+'-later');check(label+'-later-heading-visible',m.heading?.visible);await tab();check(label+'-later-keyboard-in-section',await ev("!!document.activeElement.closest('#points-source-readiness')"));
  await navigate('#points-source-readiness',true);check(label+'-moved-focus-preserved',await ev("document.activeElement===window.expectedFocus"));
  // Reader is really authenticated; there is no target to focus or reveal.
  await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+tokens.reader}});
  await cdp('Page.navigate',{url:'about:blank'});await cdp('Page.navigate',{url:origin+'/admin.html#points-source-readiness'});await until("document.querySelector('#administration-options')?.children.length>0");
  check(label+'-reader-no-target',await ev("!document.querySelector('#points-source-readiness')&&document.querySelector('#administration-maintenance').hidden"));
  check(label+'-reader-server-denial',await ev("fetch('/api/settings').then(r=>r.status===403)"));
 }
 const failures=checks.filter(x=>!x.pass);write('result.json',{phase,passed:checks.length-failures.length,failed:failures.length,checks:checks.length,browser:await cdp('Browser.getVersion'),cold:'cache disabled; product response released only after DOM complete and target absent',physicalMobile:false});
 if(phase==='before'){if(!failures.some(x=>/heading-visible|keyboard-in-section/.test(x.name)))throw Error('Expected issue not reproduced; do not change product');}
 else if(failures.length)throw Error('Fragment regression failed: '+failures.map(x=>x.name).join(', '));
 console.log(JSON.stringify({phase,passed:checks.length-failures.length,failed:failures.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{body:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
