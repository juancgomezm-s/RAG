'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,phase]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const crypto=require('node:crypto');const requests=[];const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);/* collect reproduced cases */};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},120000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(!marker.qaOnly||!marker.synthetic)throw Error('Synthetic host required');
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--auth-server-allowlist=127.0.0.1','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});


 const post=async(route,body)=>{const r=await fetch(origin+route,{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify(body)});if(!r.ok)throw Error('Fixture API '+r.status);return r.json();};
 const A=await post('/api/sessions',{title:'Sesión ALFA'}),B=await post('/api/sessions',{title:'Sesión BETA'});
 for(const s of [A,B])await post('/api/sessions/'+s.id+'/ask',{requestId:crypto.randomUUID(),question:s===A?'ALFA inicial':'BETA inicial',mode:'lexical'});
 const instrument=()=>{window.__calls=[];window.__gates={};window.__options={};window.__pending=0;window.__seenAsk=false;const original=window.fetch;
  const hold=kind=>new Promise(resolve=>(window.__gates[kind]??=[]).push(resolve));window.__release=kind=>{for(const release of (window.__gates[kind]||[]).splice(0))release();};
  window.fetch=async(path,init={})=>{const url=new URL(path,location.origin),method=init.method||'GET',options=window.__options;const create=method==='POST'&&url.pathname==='/api/sessions',ask=method==='POST'&&/^\/api\/sessions\/[^/]+\/ask$/.test(url.pathname);window.__calls.push({path:url.pathname,method,body:init.body?JSON.parse(init.body):null});window.__pending++;
   try{
    if(create&&options.failCreate){options.failCreate=false;return new Response(JSON.stringify({error:'Fallo sintético de creación.'}),{status:503,headers:{'Content-Type':'application/json'}});}
    if(create&&options.holdCreate)await hold('create');
    const response=await original(path,init);
    if(ask){window.__seenAsk=true;if(options.holdAsk)await hold('ask');if(options.loseAsk)throw new TypeError('Synthetic response channel loss');if(init.signal?.aborted)throw new DOMException('Synthetic abort','AbortError');}
    if(method==='GET'&&url.pathname==='/api/sessions/'+options.openId){options.openId=null;await hold('open');}
    if(method==='GET'&&window.__seenAsk&&url.pathname==='/api/sessions/'+options.reloadId)await hold('reload');
    return response;
   }finally{window.__pending--;}
  };
 };
 const go=async()=>{await cdp('Page.navigate',{url:'about:blank'});await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&[...document.querySelectorAll('.ask-sessions button')].some(b=>b.textContent==='Sesión BETA')");await ev('('+instrument.toString()+')();true');};
 const enter=async()=>{await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',unmodifiedText:'\r',windowsVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});};
 const type=async text=>ev(`document.querySelector('#ask-question').value=${JSON.stringify(text)};document.querySelector('#ask-question').focus();true`);
 const pump=()=>ev('new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)))');
 const calls=()=>ev('window.__calls');
 const release=kind=>ev('window.__release('+JSON.stringify(kind)+');true');
 const idle=async()=>{await until("window.__pending===0&&!document.querySelector('.ask-form button[type=submit]').disabled");await pump();};
 const select=async title=>{await clickText('.ask-sessions button',title);await until("document.querySelector('.ask-thread').innerText.includes("+JSON.stringify(title==='Sesión ALFA'?'ALFA inicial':'BETA inicial')+")");};
 const record=async name=>{write(name+'.json',{calls:await calls(),draft:await ev("document.querySelector('#ask-question').value"),thread:await ev("document.querySelector('.ask-thread').innerText"),active:await ev("document.activeElement?.getAttribute('href')||document.activeElement?.id||document.activeElement?.textContent")});await shot(name);};
 // Double Enter while the first create has not even reached the server.
 await go();await ev('window.__options.holdCreate=true;true');await type('ALFA doble envío');await enter();await until('window.__gates.create?.length>0');await enter();await pump();
 let c=await calls();check('single-create-reserved-before-await',c.filter(x=>x.method==='POST'&&x.path==='/api/sessions').length===1);await release('create');await idle();c=await calls();check('single-question-after-double-Enter',c.filter(x=>x.path.endsWith('/ask')).length===1);await record('double-enter');
 // B starts opening, then a question is sent to A. Deliver B while the question is held.
 for(const outcome of ['complete','uncertain','cancel']){
  await go();await select('Sesión ALFA');await ev('window.__options='+JSON.stringify({openId:B.id,holdAsk:true,loseAsk:outcome==='uncertain'})+';true');
  await clickText('.ask-sessions button','Sesión BETA');await until('window.__gates.open?.length>0');await type('ALFA '+outcome);await enter();await until('window.__gates.ask?.length>0');
  await release('open');await pump();check(outcome+'-late-B-does-not-replace-A',await ev("!document.querySelector('.ask-thread').innerText.includes('BETA inicial')"));
  if(outcome==='cancel')await clickText('.ask-form button','Detener');await ev("document.querySelector('#product-rail a').focus();window.__focus=document.activeElement;true");await release('ask');await idle();c=await calls();
  check(outcome+'-response-does-not-steal-focus',await ev('document.activeElement===window.__focus'));
  check(outcome+'-question-target-A',c.filter(x=>x.path.endsWith('/ask')).every(x=>x.path==='/api/sessions/'+A.id+'/ask'));
  check(outcome+'-reload-target-A',c.filter(x=>x.method==='GET'&&/^\/api\/sessions\/[^/]+$/.test(x.path)).slice(-1)[0]?.path==='/api/sessions/'+A.id);
  if(outcome!=='complete')check(outcome+'-probe-target-A',c.filter(x=>x.path.includes('/turns/')).length===1&&c.filter(x=>x.path.includes('/turns/')).every(x=>x.path.startsWith('/api/sessions/'+A.id+'/turns/')));
  check(outcome+'-A-remains-rendered',await ev("document.querySelector('.ask-thread').innerText.includes('ALFA "+outcome+"')&&!document.querySelector('.ask-thread').innerText.includes('BETA inicial')"));await record(outcome);
 }
 // Rapid navigation: newer selection and a fresh conversation invalidate an old opening.
 for(const fresh of [false,true]){
  await go();await select('Sesión ALFA');await ev('window.__options.openId='+JSON.stringify(B.id)+';true');await clickText('.ask-sessions button','Sesión BETA');await until('window.__gates.open?.length>0');
  if(fresh)await clickText('button','Nueva conversación');else await select('Sesión ALFA');await type('BORRADOR conservado');await ev("document.querySelector('#product-rail a').focus();window.__focus=document.activeElement;true");await release('open');await idle();
  check('navigation-stale-open-discarded-'+fresh,await ev(fresh?"document.querySelector('.ask-thread').children.length===0":"!document.querySelector('.ask-thread').innerText.includes('BETA inicial')"));check('navigation-draft-preserved-'+fresh,await ev("document.querySelector('#ask-question').value==='BORRADOR conservado'"));check('navigation-focus-not-stolen-'+fresh,await ev('document.activeElement===window.__focus'));await record('navigation-'+fresh);
 }
 // Confirmed create failure and explicit retry; the draft is not cleared.
 await go();await ev('window.__options.failCreate=true;true');await type('ALFA reintento');await enter();await idle();check('create-failure-preserves-draft',await ev("document.querySelector('#ask-question').value==='ALFA reintento'&&!document.querySelector('.ask-form button[type=submit]').disabled"));await enter();await idle();c=await calls();check('create-retry-one-question',c.filter(x=>x.path.endsWith('/ask')).length===1);await record('create-retry');
 // Stop during create: creation may finish, but no question is sent and the draft stays available.
 await go();await ev('window.__options.holdCreate=true;true');await type('ALFA cancelar creación');await enter();await until('window.__gates.create?.length>0');const canStop=await ev("![...document.querySelectorAll('.ask-form button')].find(b=>b.textContent==='Detener').disabled");check('stop-available-during-create',canStop);if(canStop)await clickText('.ask-form button','Detener');await release('create');await idle();c=await calls();check('cancel-create-never-sends-question',c.filter(x=>x.path.endsWith('/ask')).length===0);check('cancel-create-preserves-draft',await ev("document.querySelector('#ask-question').value==='ALFA cancelar creación'"));await record('cancel-create');
 await type('ALFA cancelar creación');await enter();await idle();c=await calls();check('cancel-create-retry-reuses-acknowledged-session',c.filter(x=>x.method==='POST'&&x.path==='/api/sessions').length===1);check('cancel-create-retry-sends-one-question',c.filter(x=>x.path.endsWith('/ask')).length===1);
 // Existing Puntos path remains independent, including an opening already in flight.
 await go();await select('Sesión ALFA');await ev('window.__options.openId='+JSON.stringify(B.id)+';true');await clickText('.ask-sessions button','Sesión BETA');await until('window.__gates.open?.length>0');await type('¿Cuántos puntos tiene Juan Carlos?');await enter();await until("document.querySelector('.points-answer')?.dataset.disposition==='Available'");await release('open');await idle();c=await calls();check('points-route-does-not-create-document-turn',!c.some(x=>x.method==='POST'&&x.path.startsWith('/api/sessions')));check('points-not-replaced-by-pending-document-navigation',await ev("!!document.querySelector('.points-answer')&&document.querySelector('.points-answer').innerText.includes('1,300')"));await record('points');
 const failed=checks.filter(x=>!x.pass);write('result.json',{phase,passed:checks.length-failed.length,failed:failed.length,total:checks.length,browser:await cdp('Browser.getVersion'),realProgram:true,syntheticOnly:true,barriers:'fetch promises, all actual successful requests use isolated Core/session endpoints; one synthetic create-503 and response-channel-loss fault',scriptErrors:errors});
 if(phase==='before'){if(!failed.length)throw Error('No issue reproduced; do not change product');}else if(failed.length||errors.length)throw Error('Race regression failed: '+failed.map(x=>x.name).join(','));console.log(JSON.stringify({phase,passed:checks.length-failed.length,failed:failed.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{body:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
