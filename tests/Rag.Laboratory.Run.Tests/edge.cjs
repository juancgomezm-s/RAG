'use strict';
// Real product Web, own Edge profile, ephemeral credentials received only on stdin.
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net');
const label=process.argv[3]||'edge';if(!/^[a-zA-Z0-9-]+$/.test(label))throw Error('Invalid output name');
const repo=path.resolve(__dirname,'../..'),root=path.resolve(process.argv[2]),config=JSON.parse(fs.readFileSync(path.join(root,'launch.json'))),out=path.join(root,label);
if(fs.existsSync(out))throw Error('Fresh Edge output required');fs.mkdirSync(out);
let host,browser,ws,n=0;const pending=new Map(),checks=[],owned=[],wait=ms=>new Promise(r=>setTimeout(r,ms));
const write=(name,v)=>fs.writeFileSync(path.join(out,name),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++n,t=setTimeout(()=>{pending.delete(id);reject(Error(method+' timed out'))},20000);pending.set(id,{resolve:r=>{clearTimeout(t);resolve(r)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value};
const until=async expression=>{for(let i=0;i<250;i++){if(await ev(expression))return;await wait(100)}throw Error('UI timeout '+expression)};
async function stop(p){if(p&&p.exitCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
(async()=>{let secrets='';for await(const chunk of process.stdin)secrets+=chunk;const auth=JSON.parse(secrets);secrets='';
try{
 const server=net.createServer();await new Promise(r=>server.listen(0,'127.0.0.1',r));const port=server.address().port;await new Promise(r=>server.close(r));if([5078,5079,5197].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 const profile=path.join(out,'embedding-profile.json');fs.writeFileSync(profile,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:1',model:'synthetic-unused',modelRevision:'fixture-1',dimensions:2,verifyModel:false}));
 const documents=path.join(root,'documents');fs.mkdirSync(documents,{recursive:true});
 host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll'),'--state',config.state,'--source',documents,'--manage-library','true','--library','qa','--provider',profile,'--port',String(port),'--managed-code-root',config.scope,'--code-analysis-source','sports','--code-analysis-state-copy',config.analysis,'--code-runtime-observations',config.packet,'--identity','windows','--access-policy',auth.policy],{cwd:repo,windowsHide:true,stdio:['ignore',fs.openSync(path.join(out,'host.stdout'),'w'),fs.openSync(path.join(out,'host.stderr'),'w')]});owned.push(host.pid);
 let ready=false;for(let i=0;i<250;i++){if(host.exitCode!==null)throw Error('Host exited '+host.exitCode);try{const r=await fetch(origin+'/api/product');if(r.status===401){ready=true;break}}catch{}await wait(100)}check('full-Web-running-anonymous-denied',ready);
 const route='/api/managed-code/sports/revisions/'+config.snapshotId+'/runtime-observations?generation='+config.generation;
 const api=async(suffix='',token=auth.allowed)=>{const r=await fetch(origin+route+suffix,{headers:token?{Authorization:'Bearer '+token}:{}});return{status:r.status,text:await r.text()}};
 check('reader-without-source-grant-denied',(await api('&runId=lines',auth.denied)).status===403);
 check('anonymous-runtime-denied',(await api('&runId=lines','')).status===401);
 const admitted=await api('&runId=lines');check('authorized-runtime-HTTP200',admitted.status===200);
 const sourceEvidence=JSON.parse(admitted.text).runs[0].calls.find(c=>c.staticCallEvidenceId)?.staticCallEvidenceId;
 if(!sourceEvidence)throw Error('No original caller citation');
 const citationPath='/api/managed-code/sports/evidence/'+config.snapshotId+'/'+sourceEvidence;
 check('source-citation-direct-without-grant-denied',(await fetch(origin+citationPath,{headers:{Authorization:'Bearer '+auth.denied}})).status===403);
 const executable=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe'),browserProfile=path.join(out,'profile');
 browser=cp.spawn(executable,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+browserProfile,'about:blank'],{windowsHide:true,stdio:'ignore'});owned.push(browser.pid);
 const active=path.join(browserProfile,'DevToolsActivePort');for(let i=0;i<150&&!fs.existsSync(active);i++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],pages=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();
 ws=new WebSocket(pages.find(p=>p.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
 const codeUrl=origin+'/index.html#codigo?'+new URLSearchParams({source:'sports',revision:config.snapshotId,configuration:'1',lineage:'1'});
 await cdp('Page.navigate',{url:codeUrl});await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Ver ejecuciones observadas')");
 await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver ejecuciones observadas').click();true");await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Mostrar sesión')");
 check('Code-Linaje-laboratory-selector',await ev("document.querySelector('#code-body').innerText.includes('Sesión de laboratorio')&&document.querySelector('#code-body').innerText.includes('Recibo de laboratorio SHA256')"));
 const select="[...document.querySelectorAll('label')].find(l=>l.textContent.includes('Sesión de laboratorio')).querySelector('select')";
 async function show(id){await ev(`(()=>{const s=${select};s.value=${JSON.stringify(id)};s.dispatchEvent(new Event('change'));[...document.querySelectorAll('button')].find(b=>b.textContent==='Mostrar sesión').click();return true})()`);await until(`document.querySelector('#code-body').innerText.includes('Observación ${id} ·')&&document.querySelector('#code-body').innerText.includes('Destino observado en esta sesión')`);}
 await show('lines');
 check('lines-shows-only-lines-and-returns',await ev("document.querySelector('#code-body').innerText.includes('main.p → dynamic-lines.p')&&!document.querySelector('#code-body').innerText.includes('main.p → dynamic-empty.p')&&document.querySelector('#code-body').innerText.includes('Retorno nativo observado')"));
 check('expanded-and-original-lines-labelled',await ev("document.querySelector('#code-body').innerText.includes('línea nativa expandida')&&document.querySelector('#code-body').innerText.includes('línea original acreditada')"));
 await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver llamada en fuente').click();true");await until("document.querySelector('#code-evidence-body')?.innerText.includes('RUN static-orders.p')");check('original-caller-citation-opens',true);
 await ev("[...document.querySelectorAll('#code-body li')].find(li=>li.querySelector('strong')?.textContent==='main.p → dynamic-lines.p').querySelector('button').click();true");await until("document.querySelector('#code-evidence-body')?.innerText.includes('RUN VALUE(cTarget)')");check('dynamic-call-original-citation-opens',true);
 const evidenceLinks=await ev("[...document.querySelectorAll('#code-body li details')].map(d=>{d.open=true;return d.innerText})");check('trace-and-return-hashes-render',evidenceLinks.some(t=>t.includes('Retorno: línea de traza')&&t.includes('SHA256 de rango')));
 await ev("[...document.querySelectorAll('#code-body strong')].find(s=>s.textContent==='main.p → dynamic-lines.p').closest('li').scrollIntoView({block:'center'});true");fs.writeFileSync(path.join(out,'lines.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await show('empty');check('session-switch-removes-lines-branch',await ev("document.querySelector('#code-body').innerText.includes('main.p → dynamic-empty.p')&&!document.querySelector('#code-body').innerText.includes('main.p → dynamic-lines.p')"));
 await ev("[...document.querySelectorAll('#code-body strong')].find(s=>s.textContent==='main.p → dynamic-empty.p').closest('li').scrollIntoView({block:'center'});true");fs.writeFileSync(path.join(out,'empty.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 const packet=fs.readFileSync(config.packet),p=JSON.parse(packet);
 p.sessions[0].executionId=p.sessions[1].executionId;fs.writeFileSync(config.packet,JSON.stringify(p));await showFailure();
 check('crossed-capture-visible-safe-rejection',await ev("document.querySelector('#code-body').innerText.includes('no disponible')&&!document.querySelector('#code-body').innerText.includes('main.p → dynamic-empty.p')"));fs.writeFileSync(config.packet,packet);
 for(const s of p.sessions)s.anchors=[];p.sessions[0].executionId=JSON.parse(packet).sessions[0].executionId;fs.writeFileSync(config.packet,JSON.stringify(p));
 await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Mostrar sesión').click();true");await until("document.querySelector('#code-body').innerText.includes('línea original no acreditada')");check('missing-anchor-has-no-source-button',await ev("![...document.querySelectorAll('#code-body button')].some(b=>b.textContent==='Ver llamada en fuente')&&document.querySelector('#code-body').innerText.includes('Retorno nativo observado')"));fs.writeFileSync(config.packet,packet);
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.denied}});await freshPage();
 check('denied-reader-UI-hides-observations',await ev("!document.querySelector('#code-body').innerText.includes('main.p →')&&!document.querySelector('#code-body').innerText.includes('Recibo de laboratorio SHA256')"));
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});
 const helper=path.join(repo,'artifacts/bin/Rag.Laboratory.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll');
 const revoke=cp.spawn('dotnet',[helper,'revoke-source',root],{cwd:repo,windowsHide:true,stdio:'ignore'});await new Promise(r=>revoke.once('exit',r));if(revoke.exitCode!==0)throw Error('Synthetic source revocation failed');
 const after=await api('&runId=lines');check('withdrawn-source-direct-runtime-blocked',after.status!==200&&!after.text.includes('dynamic-lines.p'));
 const withdrawnCitation=await fetch(origin+citationPath,{headers:{Authorization:'Bearer '+auth.allowed}});check('withdrawn-source-saved-citation-blocked',withdrawnCitation.status!==200&&!(await withdrawnCitation.text()).includes('RUN static-orders.p'));
 await freshPage();check('withdrawn-source-UI-does-not-reveal-calls',await ev("!document.querySelector('#code-body').innerText.includes('main.p →')"));
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),viewport:'1440x1100',origin,productionHost:true,authentication:'real service reader grants on isolated host, tokens stdin only and revoked by parent',nativeCalls:true,newAvmExecution:false,owned});
 async function showFailure(){await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Mostrar sesión').click();true");await until("document.querySelector('#code-body').innerText.includes('Evidencia de ejecución no disponible')");}
 async function freshPage(){await cdp('Page.navigate',{url:'about:blank'});await until("location.href==='about:blank'");await cdp('Page.navigate',{url:codeUrl});await until("document.readyState==='complete'&&document.querySelector('#code-body')");}
}catch(e){write('failure.json',{error:String(e.stack)});if(ws)try{write('failure-dom.json',await ev('({url:location.href,text:document.body.innerText})'))}catch{}console.error(String(e));process.exitCode=1}
finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{owned,closed:true})}
})();
