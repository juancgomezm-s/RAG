'use strict';
// Own synthetic data and simulated chat; exercises the real Preguntar Web route.
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net');
const out=path.resolve(process.argv[2]),repo=path.resolve(__dirname,'../..');
if(fs.existsSync(out))throw Error('Fresh output required');fs.mkdirSync(out,{recursive:true});
const checks=[],pending=new Map(),wait=ms=>new Promise(r=>setTimeout(r,ms));
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
let host,browser,ws,id=0;const traffic=[];
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},20000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error('Browser expression failed');return r.result.value};
const until=async expression=>{for(let n=0;n<300;n++){if(await ev(expression))return;await wait(100)}throw Error('Browser condition timeout: '+expression)};
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){const ended=new Promise(r=>p.once('exit',r));p.kill();await ended}}
(async()=>{try{
 const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const port=s.address().port;await new Promise(r=>s.close(r));
 if([5078,5079,5197,11434].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 const bin=path.join(repo,'artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0');fs.cpSync(path.join(repo,'src/Rag.Web/wwwroot'),path.join(bin,'wwwroot'),{recursive:true});
 const root=path.join(out,'synthetic'),fd=fs.openSync(path.join(out,'host.log'),'w');
 host=cp.spawn('dotnet',[path.join(bin,'Rag.IntegrationTests.dll'),'definition-budget-host',root,String(port)],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 let healthy=false;for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/ask.html')).ok){healthy=true;break}}catch{}await wait(100)}check('isolated-loopback-HTTP200-before-Edge',healthy);
 const profile=path.join(out,'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<150&&!fs.existsSync(active);n++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});
 ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}if(m.method==='Network.requestWillBeSent'&&m.params.request.url.startsWith('http'))traffic.push(new URL(m.params.request.url).origin===origin)};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:900,deviceScaleFactor:1,mobile:false});await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&!document.querySelector('#ask-question').disabled");
 async function ask(name){
  await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Nueva conversación').click();true");
  await until("!document.querySelector('.ask-turn')");
  await ev("document.querySelector('#ask-question').value='¿Qué es Aurora?';document.querySelector('.ask-form').requestSubmit();true");
  await until("!!document.querySelector('.ask-turn')&&!document.querySelector('#ask-question').disabled&&!document.querySelector('.ask-turn.ask-running')");
  const state=await ev("(async()=>{const list=await(await fetch('/api/sessions')).json();const s=await(await fetch('/api/sessions/'+list.items[0].id)).json();return {turn:s.turns[0],text:document.querySelector('.ask-thread').innerText,answers:[...document.querySelectorAll('.ask-reply > .ask-answer')].map(x=>x.innerText)}})()");write(name+'.json',state);return state;
 }
 const positive=await ask('partial');check('category-is-visible-as-one-generated-answer',positive.answers.length===1&&positive.turn.answer==='Aurora es un recubrimiento de ensayo.');
 check('partial-state-with-single-citation',positive.turn.status==='Partial'&&positive.turn.citations.length===1);
 check('no-unreviewed-details-in-answer',!positive.answers[0].includes('pigmento')&&!positive.answers[0].includes('fibra')&&!positive.answers[0].includes('acuosa'));
 await ev("document.querySelector('.ask-sources button').click();true");await until("document.querySelector('.ask-source-detail:not([hidden])')?.innerText.includes('Contexto de ensayo.')");
 const full=await ev("document.querySelector('.ask-passage').textContent");
 check('literal-original-opens-intact-with-source-details',full===fs.readFileSync(path.join(root,'input/guide.md'),'utf8')&&full.length===1020);
 fs.writeFileSync(path.join(out,'partial.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await ev("fetch('/test/mode/refusal',{method:'POST'}).then(r=>r.status)");const refused=await ask('rejected');check('fresh-category-rejection-abstains-without-prior-answer',!refused.turn.answer&&refused.answers.length===0&&!refused.text.includes('proveedor local no responde'));
 await ev("fetch('/test/mode/working',{method:'POST'}).then(r=>r.status)");await cdp('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});const recovered=await ask('recovered');
 check('subsequent-category-success-without-error-residue',recovered.turn.answer===positive.turn.answer&&recovered.answers.length===1&&!recovered.text.includes('No se pudo redactar'));
 check('mobile-no-horizontal-overflow',await ev('document.documentElement.scrollWidth<=innerWidth'));fs.writeFileSync(path.join(out,'mobile.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 const calls=fs.readdirSync(root).filter(n=>/^calls-.*\.json$/.test(n)).map(n=>JSON.parse(fs.readFileSync(path.join(root,n),'utf8')));write('calls.json',calls);
 check('each-turn-reviews-category-once-within-budget',calls.length===3&&calls.every(c=>c.length===5&&c.filter(x=>x.kind==='grounding').length===1&&c.at(-1).items===1&&c.every(x=>x.bytes<=6500)));
 check('browser-requests-only-fixture-origin',traffic.every(Boolean));write('result.json',{passed:checks.length,synthetic:true,realModel:false,browser:await cdp('Browser.getVersion')});
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}finally{
 if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{browserClosed:!browser||browser.exitCode!==null||browser.signalCode!==null,hostClosed:!host||host.exitCode!==null||host.signalCode!==null});
 }
})();
