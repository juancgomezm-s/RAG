'use strict';
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net');
const repo=path.resolve(__dirname,'../..'),root=path.resolve(process.argv[2]),cfg=JSON.parse(fs.readFileSync(path.join(root,'launch.json'))),out=path.join(root,'edge');
if(fs.existsSync(out))throw Error('Fresh Edge output required');fs.mkdirSync(out);let host,browser,ws,id=0;
const pending=new Map(),checks=[],owned=[],wait=ms=>new Promise(r=>setTimeout(r,ms)),write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},20000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value};
const until=async expression=>{for(let i=0;i<250;i++){if(await ev(expression))return;await wait(100)}throw Error('UI timeout: '+expression)};
async function stop(p){if(p&&p.exitCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
(async()=>{let input='';for await(const c of process.stdin)input+=c;const auth=JSON.parse(input);input='';try{
 const listener=net.createServer();await new Promise(r=>listener.listen(0,'127.0.0.1',r));const port=listener.address().port;await new Promise(r=>listener.close(r));if([5078,5079,5197].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 const docs=path.join(root,'documents');fs.mkdirSync(docs);const provider=path.join(out,'provider.json');fs.writeFileSync(provider,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:1',model:'unused-synthetic',modelRevision:'fixture-1',dimensions:2,verifyModel:false}));
 host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll'),'--state',cfg.state,'--source',docs,'--manage-library','true','--library','qa','--provider',provider,'--port',String(port),'--managed-code-root',cfg.scope,'--code-analysis-source','sports','--code-analysis-state-copy',cfg.analysis,'--identity','windows','--access-policy',auth.policy],{cwd:repo,windowsHide:true,stdio:['ignore',fs.openSync(path.join(out,'host.stdout'),'w'),fs.openSync(path.join(out,'host.stderr'),'w')]});owned.push(host.pid);
 let ready=false;for(let i=0;i<200;i++){if(host.exitCode!==null)throw Error('Host exited '+host.exitCode);try{if((await fetch(origin+'/api/product')).status===401){ready=true;break}}catch{}await wait(100)}check('full-Web-anonymous-rejected',ready);
 const base='/api/managed-code/sports/revisions/'+cfg.snapshotId+'/dynamic-calls';
 async function get(url,token=auth.allowed){const r=await fetch(origin+url,{headers:token?{Authorization:'Bearer '+token}:{}});return{status:r.status,text:await r.text()}};
 const catalog=JSON.parse((await get(base+'?generation='+cfg.generation)).text),map=catalog.includeMaps[0];
 const query=base+'/include-origins?'+new URLSearchParams({generation:cfg.generation,includeMapId:map.id,rootPath:'main.p'});
 const report=JSON.parse((await get(query)).text);const evidence=report.calls[0].candidates[0].origins[0].evidenceId;
 const citation='/api/managed-code/sports/evidence/'+cfg.snapshotId+'/'+evidence;
 check('authorized-static-report-retains-unknown',report.calls[0].state==='Unknown'&&report.calls[0].candidates.length===2&&!report.runtimeVerified);
 check('wrong-source-reader-denied',(await get(query,auth.denied)).status===403);check('anonymous-report-denied',(await get(query,'')).status===401);
 check('wrong-source-citation-denied',(await get(citation,auth.denied)).status===403);
 check('foreign-map-rejected',(await get(query.replace(map.id,'0'.repeat(64)))).status!==200);
 check('wrong-generation-rejected',(await get(query.replace('generation='+cfg.generation,'generation='+(cfg.generation+1)))).status!==200);
 const exe=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe'),profile=path.join(out,'profile');browser=cp.spawn(exe,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});owned.push(browser.pid);
 const active=path.join(profile,'DevToolsActivePort');for(let i=0;i<150&&!fs.existsSync(active);i++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();ws=new WebSocket(tabs.find(p=>p.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
 const code=origin+'/index.html#codigo?'+new URLSearchParams({source:'sports',revision:cfg.snapshotId,configuration:'1',lineage:'1'});
 await cdp('Page.navigate',{url:code});await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Consultar llamadas dinámicas')");
 const select=label=>`[...document.querySelectorAll('label')].find(l=>l.firstChild?.textContent===${JSON.stringify(label)}).querySelector('select')`;
 await ev(`(()=>{const s=${select('Mapa dinámico')};s.value=s.options[1].value;s.dispatchEvent(new Event('change'));[...document.querySelectorAll('button')].find(b=>b.textContent==='Consultar llamadas dinámicas').click();return true})()`);
 await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Ver orígenes en includes')");check('existing-dynamic-graph-Unknown-still-visible',await ev("document.querySelector('#code-body').innerText.includes('Unknown')"));
 await ev(`(()=>{const s=${select('Mapa de includes del perfil')};s.value=s.options[1].value;s.dispatchEvent(new Event('change'));[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver orígenes en includes').click();return true})()`);
 await until("document.querySelector('#code-body').innerText.includes('Nombres estáticos desde includes')&&document.querySelector('#code-body').innerText.includes('alpha.p → alpha.p')");
 check('two-names-not-observed-selection',await ev("document.querySelector('#code-body').innerText.includes('beta.p → beta.p')&&document.querySelector('#code-body').innerText.includes('no seleccionado ni observado')&&document.querySelector('#code-body').innerText.includes('SESSION:PARAMETER')"));
 check('physical-include-source-line-displayed',await ev("document.querySelector('#code-body').innerText.includes('inc/selection.i · línea original 1')"));
 await ev("[...document.querySelectorAll('section.code-card')].find(c=>c.firstElementChild?.textContent==='alpha.p → alpha.p').querySelector('button').click();true");await until("document.querySelector('#code-evidence-body')?.innerText.includes('cTarget')&&document.querySelector('#code-evidence-body')?.innerText.includes('alpha.p')");check('include-original-citation-opens',true);
 await ev("[...document.querySelectorAll('h3')].find(h=>h.textContent.includes('Nombres estáticos desde includes')).scrollIntoView({block:'start'});true");fs.writeFileSync(path.join(out,'include-origins.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.denied}});await freshPage();check('denied-reader-new-page-hides-origins',await ev("!document.querySelector('#code-body').innerText.includes('alpha.p → alpha.p')"));
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});await helper('change-profile');
 check('profile-change-blocks-stale-report',(await get(query)).status!==200);await freshPage();check('changed-profile-UI-has-no-old-candidates',await ev("!document.querySelector('#code-body').innerText.includes('alpha.p → alpha.p')"));
 await helper('revoke-source');check('withdrawn-source-report-denied',(await get(query)).status!==200);const withdrawn=await get(citation);check('withdrawn-source-saved-citation-denied',withdrawn.status!==200&&!withdrawn.text.includes('alpha.p'));
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),viewport:'1440x1100',origin,fullProductWeb:true,syntheticFixtures:true,inferenceUsed:false,newAvmExecution:false,owned});
 async function freshPage(){await cdp('Page.navigate',{url:'about:blank'});await until("location.href==='about:blank'");await cdp('Page.navigate',{url:code});await until("document.readyState==='complete'&&document.querySelector('#code-body')");}
 async function helper(mode){const p=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Include.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll'),mode,root],{cwd:repo,windowsHide:true,stdio:'ignore'});await new Promise(r=>p.once('exit',r));if(p.exitCode!==0)throw Error(mode+' fixture failed');}
 }catch(e){write('failure.json',{error:String(e.stack)});if(ws)try{write('failure-dom.json',await ev('({url:location.href,text:document.body.innerText})'))}catch{}console.error(String(e));process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{owned,closed:true})}
})();
