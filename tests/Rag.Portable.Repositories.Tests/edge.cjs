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
 host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll'),'--state',cfg.state,'--source',docs,'--manage-library','true','--library','qa','--provider',provider,'--port',String(port),'--repository-catalog',cfg.config,'--identity','windows','--access-policy',auth.policy],{cwd:repo,windowsHide:true,stdio:['ignore',fs.openSync(path.join(out,'host.stdout'),'w'),fs.openSync(path.join(out,'host.stderr'),'w')]});owned.push(host.pid);
 let ready=false;for(let i=0;i<200;i++){if(host.exitCode!==null)throw Error('Host exited '+host.exitCode);try{if((await fetch(origin+'/api/product')).status===401){ready=true;break}}catch{}await wait(100)}check('full-Web-anonymous-rejected',ready);
 const row=cfg.rows.find(r=>r.id==='alpha');
 const prefix=r=>'/api/repository-code/'+r.id+'/snapshots/'+r.repositoryId+'/code';
 const base=prefix(row)+'/revisions/'+row.snapshotId+'/lineage';
 async function get(url,token=auth.allowed){const r=await fetch(origin+url,{headers:token?{Authorization:'Bearer '+token}:{}});return{status:r.status,text:await r.text()}};
 const query=base+'?generation=1&sourceRevision=1&profileRevision=1';
 const citation=prefix(row)+'/evidence/'+row.snapshotId+'/'+row.evidence+'?sourceRevision=1&profileRevision=1';
 check('restored-lineage-readonly',JSON.parse((await get(query)).text).readOnly);
 check('anonymous-rejected',(await get(query,'')).status===401);check('other-space-rejected',(await get(query,auth.denied)).status===403);
 check('direct-citation-other-space-rejected',(await get(citation,auth.denied)).status===403);
 const exe=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe'),profile=path.join(out,'profile');browser=cp.spawn(exe,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});owned.push(browser.pid);
 const active=path.join(profile,'DevToolsActivePort');for(let i=0;i<150&&!fs.existsSync(active);i++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();ws=new WebSocket(tabs.find(p=>p.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
 const select=label=>`[...document.querySelectorAll('label')].find(l=>l.firstChild?.textContent===${JSON.stringify(label)}&&l.querySelector('select')).querySelector('select')`;
 for(const r of cfg.rows){
  const code=origin+'/index.html#codigo?'+new URLSearchParams({source:'repo:'+r.id+':'+r.repositoryId,revision:r.snapshotId,sourceRevision:'1',profileRevision:'1',lineage:'1'});
  await cdp('Page.navigate',{url:'about:blank'});await until("location.href==='about:blank'");await cdp('Page.navigate',{url:code});
  await until("[...document.querySelectorAll('label')].some(l=>l.firstChild?.textContent==='Resultado'&&(l.querySelector('select')?.options.length??0)>1)");
  await ev(`(()=>{const s=${select('Resultado')};s.value=${JSON.stringify(r.resultId)};s.dispatchEvent(new Event('change'));return true})()`);
  await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Buscar nodos'&&!b.disabled)");await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Buscar nodos').click();true");
  await until(`document.querySelector('#code-body').innerText.includes(${JSON.stringify(r.table)})`);
  check(r.id+'-visible-lineage-link-and-disabled-writes',await ev("[...document.querySelectorAll('a')].some(a=>a.textContent==='Explorar linaje de datos')&&[...document.querySelectorAll('button')].find(b=>b.textContent==='Ejecutar plan seleccionado')?.disabled===true"));
  check(r.id+'-own-table-and-no-homonym-mix',await ev(`!document.querySelector('#code-body').innerText.includes(${JSON.stringify(r.id==='alpha'?'LedgerBeta':'LedgerAlpha')})`));
  await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver cita original').click();true");await until(`document.querySelector('#code-evidence-body')?.innerText.includes(${JSON.stringify(r.table)})`);check(r.id+'-citation-opens-verified-original',true);
  fs.writeFileSync(path.join(out,r.id+'-lineage.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
 await stop(host);
 host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll'),'--state',cfg.state,'--source',docs,'--manage-library','true','--library','qa','--provider',provider,'--port',String(port),'--repository-catalog',cfg.config,'--identity','windows','--access-policy',auth.policy],{cwd:repo,windowsHide:true,stdio:'ignore'});owned.push(host.pid);
 for(let i=0;i<150;i++){try{if((await fetch(origin+'/api/product')).status===401)break}catch{}await wait(100)}
 check('fresh-process-saved-citation',(await get(citation)).status===200);
 check('repository-lineage-has-no-write-route',(await fetch(origin+base+'/prepare?sourceRevision=1&profileRevision=1',{method:'POST',headers:{Authorization:'Bearer '+auth.allowed,'Content-Type':'application/json'},body:'{}'})).status!==200);
 const helper=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Portable.Repositories.Tests/Release/net10.0/Rag.IntegrationTests.dll'),'retire',root],{cwd:repo,windowsHide:true,stdio:['ignore',fs.openSync(path.join(out,'retire.log'),'w'),'ignore']});await new Promise(r=>helper.once('exit',r));check('fixture-source-revocation-applied',helper.exitCode===0);
 const revoked=await get(citation);check('retired-source-saved-citation-closed',revoked.status!==200&&!revoked.text.includes('LedgerAlpha'));

 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.denied}});await cdp('Page.navigate',{url:origin+'/index.html#codigo?'+new URLSearchParams({source:'repo:'+row.id+':'+row.repositoryId,revision:row.snapshotId,sourceRevision:'1',profileRevision:'1',lineage:'1'})});await until("document.readyState==='complete'&&document.querySelector('#code-body')");await wait(500);check('denied-reader-no-table-text',await ev("!document.querySelector('#code-body').innerText.includes('LedgerAlpha')"));
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),viewport:'1440x1100',origin,fullProductWeb:true,portableRepositoryReadOnly:true,syntheticFixtures:true,inferenceUsed:false,newAvmExecution:false,owned});
 }catch(e){write('failure.json',{error:String(e.stack)});if(ws)try{write('failure-dom.json',await ev('({url:location.href,text:document.body.innerText})'))}catch{}console.error(String(e));process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{owned,closed:true})}
})();
