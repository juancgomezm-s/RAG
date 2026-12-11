'use strict';
// Explicit opt-in own PDF, real Docling and local generation; deterministic fixture vectors.
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net');
const [output,profileFile,pdf,python,worker,expectationFile]=process.argv.slice(2);const expectation=expectationFile?JSON.parse(fs.readFileSync(expectationFile,'utf8')):null;if(!worker)throw Error('NEW_OUTPUT LOCAL_PROFILE OWN_PDF PYTHON WORKER required');const out=path.resolve(output),repo=path.resolve(__dirname,'../..');
if(fs.existsSync(out))throw Error('Fresh output required');fs.mkdirSync(out,{recursive:true});
const checks=[],pending=new Map(),wait=ms=>new Promise(r=>setTimeout(r,ms));
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
let host,browser,ws,id=0;const traffic=[];
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},20000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error('Browser expression failed');return r.result.value};
const until=async expression=>{for(let n=0;n<1800;n++){if(await ev(expression))return;await wait(100)}throw Error('Browser condition timeout: '+expression)};
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){const ended=new Promise(r=>p.once('exit',r));p.kill();await ended}}
(async()=>{try{
 const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const port=s.address().port;await new Promise(r=>s.close(r));
 if([5078,5079,5197,11434].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 const bin=path.join(repo,'artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0');fs.cpSync(path.join(repo,'src/Rag.Web/wwwroot'),path.join(bin,'wwwroot'),{recursive:true});
 const root=path.join(out,'synthetic'),fd=fs.openSync(path.join(out,'host.log'),'w');
 host=cp.spawn('dotnet',[path.join(bin,'Rag.IntegrationTests.dll'),'native-pdf-host',root,path.resolve(profileFile),path.resolve(pdf),path.resolve(python),path.resolve(worker),String(port)],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 let healthy=false;for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/ask.html')).ok){healthy=true;break}}catch{}await wait(100)}check('isolated-loopback-HTTP200-before-Edge',healthy);
 const profile=path.join(out,'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<150&&!fs.existsSync(active);n++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});
 ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}if(m.method==='Network.requestWillBeSent'&&m.params.request.url.startsWith('http'))traffic.push(new URL(m.params.request.url).origin===origin)};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:900,deviceScaleFactor:1,mobile:false});await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&!document.querySelector('#ask-question').disabled");
 async function ask(name,text=expectation?.question||"¿Qué es Aurora?"){
  const started=Date.now();
  await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Nueva conversación').click();true");
  await until("!document.querySelector('.ask-turn')");
  await ev(`document.querySelector('#ask-question').value=${JSON.stringify(text)};document.querySelector('.ask-form').requestSubmit();true`);
  await until("!!document.querySelector('.ask-turn')&&!document.querySelector('#ask-question').disabled&&!document.querySelector('.ask-turn.ask-running')");
  const state=await ev("(async()=>{const list=await(await fetch('/api/sessions')).json();const s=await(await fetch('/api/sessions/'+list.items[0].id)).json();return {sessionId:s.id,turn:s.turns[0],text:document.querySelector('.ask-thread').innerText,answers:[...document.querySelectorAll('.ask-reply > .ask-answer')].map(x=>x.innerText)}})()");state.elapsedMs=Date.now()-started;write(name+'.json',state);return state;
 }
 const positive=await ask('positive');
 if(expectation){
  for(const value of expectation.required||[])check('required-supported-text-'+value,positive.turn.answer?.toLocaleLowerCase('es').includes(value.toLocaleLowerCase('es')));
  for(const value of expectation.forbidden||[])check('forbidden-unsupported-text-'+value,!positive.turn.answer?.toLocaleLowerCase('es').includes(value.toLocaleLowerCase('es')));
  if(expectation.page)check('required-original-page',positive.turn.citations.some(c=>c.page===expectation.page));
 }else{
 check('real-answer-supported-category-and-continuation',positive.answers.length===1&&/bebida de cacao/i.test(positive.turn.answer)&&/envase azul/i.test(positive.turn.answer));
 check('literal-page-two-attribute-survives-review',/contiene avena/i.test(positive.turn.answer)&&positive.turn.citations.some(c=>c.page===2));
 check('neighbor-facts-not-in-generated-answer',!/Nubelia|vainilla|frío/i.test(positive.turn.answer));
 }
 const cites=positive.turn.citations;check('selected-citations-retain-real-page-version',cites.length>=1&&cites.every(c=>[1,2].includes(c.page)&&c.unitPath==='catalog.pdf')&&new Set(cites.map(c=>c.sourceSha256)).size===1);
 if(!expectation){
 const inputs=fs.readdirSync(root).filter(n=>n.endsWith('-request.private.json')).map(n=>JSON.parse(fs.readFileSync(path.join(root,n),'utf8'))).map(r=>JSON.parse(r.messages.at(-1).content));const first=inputs.find(r=>r.passages&&!r.definition);const vals=Object.values(first.passages);write('prepared-input.json',first);check('real-native-context-keeps-page-two-and-excludes-neighbor',vals.some(v=>v.includes('envase azul')&&!v.includes('nubelia')&&!v.includes('vainilla'))&&vals.some(v=>v.includes('avena')));
 const extracted=JSON.parse(fs.readFileSync(path.join(root,'extracted.json'),'utf8'));check('native-extraction-retains-neighbor-and-own-continuation',extracted.pages[0].text.includes('nubelia')&&extracted.pages[0].text.includes('con envase azul de demostración.'));
 }
 fs.writeFileSync(path.join(out,'desktop.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await cdp('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});check('mobile-no-horizontal-overflow',await ev('document.documentElement.scrollWidth<=innerWidth'));fs.writeFileSync(path.join(out,'mobile.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 if(!expectation){
 await ev("document.querySelector('.ask-sources button').click();true");await until("[...document.querySelectorAll('.ask-source-detail:not([hidden]) .ask-passage')].some(p=>p.textContent.includes('nubelia'))");check('original-first-page-is-intact-and-separate',true);
 }
 const absent=await ask('absent','¿Qué es ZZXQVP?');check('absent-no-invention-or-residual-answer',!absent.turn.answer&&absent.answers.length===0);
 const status=await ev("fetch('/test/revoke',{method:'POST'}).then(r=>r.status)");check('fixture-source-revoked',status===200);
 for(const cite of cites)check('revoked-direct-page-'+cite.page+'-denied',(await fetch(origin+'/api/evidence/'+encodeURIComponent(cite.resultId)+'/'+encodeURIComponent(cite.id))).status!==200);
 const denied=await ask('denied');check('revoked-source-no-generated-answer-or-citations',!denied.turn.answer&&denied.answers.length===0&&denied.turn.citations.length===0);
 await ev(`[...document.querySelectorAll('.ask-sessions li')].find(li=>li.dataset.sessionId===${JSON.stringify(positive.sessionId)}).querySelector('button').click();true`);await until("!!document.querySelector('.ask-withheld')");check('saved-answer-withheld-after-revocation',!await ev("!!document.querySelector('.ask-answer')"));
 check('browser-requests-only-fixture-origin',traffic.every(Boolean));write('result.json',{passed:checks.length,synthetic:true,realExtraction:true,realModel:true,deterministicVectors:true,answer:positive.turn.answer,elapsedMs:positive.elapsedMs,browser:await cdp('Browser.getVersion')});
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}finally{
 if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{browserClosed:!browser||browser.exitCode!==null||browser.signalCode!==null,hostClosed:!host||host.exitCode!==null||host.signalCode!==null});
 }
})();
