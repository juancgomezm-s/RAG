'use strict';
// Own PDF contract fixture, simulated extraction/chat; real Preguntar Web route.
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
 host=cp.spawn('dotnet',[path.join(bin,'Rag.IntegrationTests.dll'),'pdf-context-host',root,String(port)],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 let healthy=false;for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/ask.html')).ok){healthy=true;break}}catch{}await wait(100)}check('isolated-loopback-HTTP200-before-Edge',healthy);
 const profile=path.join(out,'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<150&&!fs.existsSync(active);n++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});
 ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}if(m.method==='Network.requestWillBeSent'&&m.params.request.url.startsWith('http'))traffic.push(new URL(m.params.request.url).origin===origin)};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:900,deviceScaleFactor:1,mobile:false});await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&!document.querySelector('#ask-question').disabled");
 async function ask(name,text="¿Qué es Aurora?"){
  await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Nueva conversación').click();true");
  await until("!document.querySelector('.ask-turn')");
  await ev(`document.querySelector('#ask-question').value=${JSON.stringify(text)};document.querySelector('.ask-form').requestSubmit();true`);
  await until("!!document.querySelector('.ask-turn')&&!document.querySelector('#ask-question').disabled&&!document.querySelector('.ask-turn.ask-running')");
  const state=await ev("(async()=>{const list=await(await fetch('/api/sessions')).json();const s=await(await fetch('/api/sessions/'+list.items[0].id)).json();return {sessionId:s.id,turn:s.turns[0],text:document.querySelector('.ask-thread').innerText,answers:[...document.querySelectorAll('.ask-reply > .ask-answer')].map(x=>x.innerText)}})()");write(name+'.json',state);return state;
 }
 const positive=await ask('positive');
 check('one-answer-has-category-and-already-retrieved-second-page',positive.answers.length===1&&/bebida de cacao/i.test(positive.turn.answer)&&/en polvo/i.test(positive.turn.answer)&&/avena/i.test(positive.turn.answer));
 check('neighbor-facts-not-in-generated-answer',!/Nubelia|vainilla|frío/i.test(positive.turn.answer));
 const cites=positive.turn.citations;check('two-page-identities-one-original-version',cites.length===2&&cites.map(c=>c.page).sort().join(',')==='1,2'&&new Set(cites.map(c=>c.sourceSha256)).size===1&&new Set(cites.map(c=>c.contentVersionId)).size===1&&cites.every(c=>c.unitPath==='catalog.pdf'));
 fs.writeFileSync(path.join(out,'desktop.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await cdp('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});check('mobile-no-horizontal-overflow',await ev('document.documentElement.scrollWidth<=innerWidth'));fs.writeFileSync(path.join(out,'mobile.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await ev("document.querySelectorAll('.ask-sources button')[1].click();true");await until("[...document.querySelectorAll('.ask-source-detail:not([hidden]) .ask-passage')].some(p=>p.textContent==='Aurora contiene avena.')");check('second-page-literal-citation-opens',true);
 await ev("document.querySelectorAll('.ask-sources button')[0].click();true");await until("[...document.querySelectorAll('.ask-source-detail:not([hidden]) .ask-passage')].some(p=>p.textContent.includes('Nubelia'))");check('original-first-page-preserved-separate-from-answer',true);
 const absent=await ask('absent','¿Qué es ZZXQVP?');check('absent-no-invention-or-residual-answer',!absent.turn.answer&&absent.answers.length===0);
 const status=await ev("fetch('/test/revoke',{method:'POST'}).then(r=>r.status)");check('fixture-source-revoked',status===200);
 for(const cite of cites)check('revoked-direct-page-'+cite.page+'-denied',(await fetch(origin+'/api/evidence/'+encodeURIComponent(cite.resultId)+'/'+encodeURIComponent(cite.id))).status!==200);
 const denied=await ask('denied');check('revoked-source-no-generated-answer-or-citations',!denied.turn.answer&&denied.answers.length===0&&denied.turn.citations.length===0);
 await ev(`[...document.querySelectorAll('.ask-sessions li')].find(li=>li.dataset.sessionId===${JSON.stringify(positive.sessionId)}).querySelector('button').click();true`);await until("!!document.querySelector('.ask-withheld')");check('saved-answer-withheld-after-revocation',!await ev("!!document.querySelector('.ask-answer')"));
 check('browser-requests-only-fixture-origin',traffic.every(Boolean));write('result.json',{passed:checks.length,synthetic:true,simulatedExtraction:true,realModel:false,answer:positive.turn.answer,browser:await cdp('Browser.getVersion')});
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}finally{
 if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{browserClosed:!browser||browser.exitCode!==null||browser.signalCode!==null,hostClosed:!host||host.exitCode!==null||host.signalCode!==null});
 }
})();
