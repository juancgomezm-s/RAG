'use strict';
// Full product Web, synthetic source/catalog and service grants, own Edge profile.
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net');
const evidenceDirectory=process.argv[3]??'evidence';if(!/^evidence(?:-[a-z0-9-]+)?$/.test(evidenceDirectory))throw Error('Safe evidence child directory required');
const repo=process.cwd(),root=path.resolve(process.argv[2]),out=path.join(root,evidenceDirectory),config=JSON.parse(fs.readFileSync(path.join(root,'launch.json'))),aliasCase=!!config.aliasCase,explicitTempAlias=!!config.explicitTempAlias;
if(fs.existsSync(out))throw Error('Fresh evidence required');fs.mkdirSync(out);
let auth='',host,browser,ws,id=0;const pending=new Map(),checks=[],owned=[],wait=ms=>new Promise(r=>setTimeout(r,ms)),write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
process.stdin.setEncoding('utf8');process.stdin.on('data',s=>auth+=s);process.stdin.on('end',()=>run(JSON.parse(auth)));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},30000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value};
async function until(expression){for(let n=0;n<300;n++){if(await ev(expression))return;await wait(100)}throw Error('UI timeout '+expression)}
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
async function run(auth){try{
 const socket=net.createServer();await new Promise(r=>socket.listen(0,'127.0.0.1',r));const port=socket.address().port;await new Promise(r=>socket.close(r));if([5078,5079,5197,11434].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 const docs=path.join(root,'documents');if(!fs.existsSync(docs))fs.mkdirSync(docs);
 const profile=path.join(root,'embeddings.json'),profileText=JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:1',model:'synthetic-unused',modelRevision:'fixture',dimensions:2,verifyModel:false});
 if(fs.existsSync(profile)){if(fs.readFileSync(profile,'utf8')!==profileText)throw Error('Existing test profile changed');}else fs.writeFileSync(profile,profileText);
 const fd=fs.openSync(path.join(out,'web.log'),'w');host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll'),'--state',config.state,'--source',docs,'--manage-library','true','--library','qa','--provider',profile,'--port',String(port),'--managed-code-root',config.scope,'--code-analysis-source','probe','--code-analysis-state-copy',config.analysis,'--identity','windows','--access-policy',auth.policy],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push(host.pid);
 let ready=false;for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/api/product')).status===401){ready=true;break}}catch{}await wait(100)}check('HTTP-preflight-and-anonymous-rejection',ready);
 const base='/api/managed-code/probe/revisions/'+config.snapshotId+'/lineage',route=base+'?generation='+config.generation;
 async function get(p,token=auth.allowed){const r=await fetch(origin+p,{headers:token?{Authorization:'Bearer '+token}:{}});return {status:r.status,value:await r.json().catch(()=>null)}}
 check('no-source-grant-no-lineage',(await get(route,auth.denied)).status===403);const catalog=await get(route);check('current-authorized-result',catalog.status===200&&catalog.value.results.some(r=>r.id===config.lineageId));
 check('wrong-generation-not-consumed',(await get(base+'?generation='+(config.generation+1))).status!==200);
 const exe=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe'),profileDir=path.join(out,'edge-profile');browser=cp.spawn(exe,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profileDir,'about:blank'],{windowsHide:true,stdio:'ignore'});owned.push(browser.pid);const active=path.join(profileDir,'DevToolsActivePort');for(let n=0;n<200&&!fs.existsSync(active);n++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
 await cdp('Page.navigate',{url:origin+'/index.html#codigo?'+new URLSearchParams({source:'probe',revision:config.snapshotId,configuration:'1',lineage:'1'})});await until("document.querySelector('#code-body')?.innerText.includes('Linaje potencial de datos')");
 const panel="[...document.querySelectorAll('#code-body section')].find(s=>s.querySelector('h2')?.textContent==='Linaje potencial de datos')";
 await until(`(()=>{const p=${panel};return p&&[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Resultado')?.querySelector('select').options.length>1})()`);
 await ev(`(()=>{const p=${panel},s=[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Resultado').querySelector('select');s.value=${JSON.stringify(config.lineageId)};s.dispatchEvent(new Event('change'));[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Buscar nodo por nombre, ruta o tipo').querySelector('input').value=${JSON.stringify(aliasCase?'physical':'TemporaryFieldCandidate')};[...p.querySelectorAll('button')].find(b=>b.textContent==='Buscar nodos').click();return true})()`);
 await until(`(${panel}).querySelector('h4')`);check('Code-Linaje-displays-exact-candidate-set',await ev(`(()=>{const p=${panel},cards=[...p.querySelectorAll('.code-discovery-inputs')].filter(c=>c.querySelector('h4')?.innerText.includes(${JSON.stringify(aliasCase?'DataAccess':'TemporaryFieldCandidate')}));return cards.length===${config.expectedFields.length}&&${JSON.stringify(config.expectedFields.map(f=>f.label))}.every(label=>cards.some(c=>c.querySelector('h4').innerText.includes(label)))})()`));
 const node=config.expectedFields[0];if(!node)throw Error('Positive field fixture required');const card=`[...(${panel}).querySelectorAll('.code-discovery-inputs')].find(c=>c.innerText.includes(${JSON.stringify(node.id)}))`;
 if(node.evidence.length>5){await ev(`([...(${card}).querySelectorAll('button')].find(b=>b.textContent==='Mostrar más citas')).click();true`);check('remaining-field-provenance-accessible',await ev(`[...(${card}).querySelectorAll('button')].filter(b=>b.textContent==='Ver cita original').length===${node.evidence.length}`));}
 const opened=[];
 for(let i=0;i<node.evidence.length;i++){
  await ev(`document.querySelector('#code-evidence-body').replaceChildren();[...(${card}).querySelectorAll('button')].filter(b=>b.textContent==='Ver cita original')[${i}].click();true`);await until("document.querySelector('#code-evidence-body')?.innerText.length>30");opened.push(await ev("document.querySelector('#code-evidence-body').innerText"));
 }
 write('opened-provenance.json',opened);check('original-statement-and-declaration-citations',aliasCase?opened.some(t=>t.includes('FIND physical')||t.includes('FOR EACH physical'))&&opened.some(t=>t.includes('DEFINE BUFFER physical')):opened.some(t=>t.includes('BUFFER-COPY'))&&opened.some(t=>t.includes('ADD FIELD'))&&opened.some(t=>t.includes('FIELD '+node.label.split('.')[1].split(' ')[0]+' AS')));
 if(aliasCase)check('original-file-line-shown-not-preprocessed-guess',opened.some(t=>t.includes('Línea 3')&&t.includes('DEFINE BUFFER physical'))&&opened.some(t=>t.includes('Línea 6')||t.includes('Línea 9')));
 const sourceQuery=aliasCase?'Customer':node.label.split('.')[1].split(' ')[0];const all=await get(base+'/'+config.lineageId+'/nodes?generation='+config.generation+'&q='+encodeURIComponent(sourceQuery));const source=all.value.items.find(n=>aliasCase?n.kind==='SchemaTable'&&n.label==='sports2000.Customer':n.kind==='SchemaField'&&n.label.endsWith('.'+node.label.split('.')[1].split(' ')[0]));check('source-is-selected-schema-candidate',!!source);
 if(aliasCase){
  await ev(`(()=>{const p=${panel};[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Buscar nodo por nombre, ruta o tipo').querySelector('input').value='Customer';[...p.querySelectorAll('button')].find(b=>b.textContent==='Buscar nodos').click();return true})()`);
  await until(`(${panel}).innerText.includes(${JSON.stringify(source.id)})`);
  await ev(`document.querySelector('#code-evidence-body').replaceChildren();[...[...(${panel}).querySelectorAll('.code-discovery-inputs')].find(c=>c.innerText.includes(${JSON.stringify(source.id)})).querySelectorAll('button')].find(b=>b.textContent==='Ver cita original').click();true`);
  await until("document.querySelector('#code-evidence-body')?.innerText.includes('ADD TABLE')");check('selected-schema-original-citation-opened-in-Edge',true);
 }
 await ev(`(()=>{const p=${panel};[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Nodo origen').querySelector('input').value=${JSON.stringify(source.id)};[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Nodo destino (opcional)').querySelector('input').value=${JSON.stringify(node.id)};[...p.querySelectorAll('button')].find(b=>b.textContent==='Recorrer linaje').click();return true})()`);
 await until(`(${panel}).innerText.includes('Existe ruta candidata, no ejecución comprobada.')`);const edgeKind=aliasCase?'SchemaRecordReadCandidate':'BufferCopyFieldCandidate';await ev(`(()=>{const d=[...(${panel}).querySelectorAll('details')].find(d=>d.querySelector('summary')?.textContent.startsWith(${JSON.stringify(edgeKind)}));d.querySelector('summary').click();d.scrollIntoView({block:'center'});return true})()`);check('walk-visible-without-execution-claim',await ev(`(${panel}).innerText.includes(${JSON.stringify(edgeKind)})&&(${panel}).innerText.includes(${JSON.stringify(aliasCase?'RUNTIME_BUFFER_STATE_UNKNOWN':'NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF')})`));
 fs.writeFileSync(path.join(out,'field-walk.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 if(aliasCase){
  const unresolved=(await get(base+'/'+config.lineageId+'/nodes?generation='+config.generation+'&q=localRow')).value.items.filter(n=>n.kind===(explicitTempAlias?'TemporaryDataAccess':'DataAccess'));
  check(explicitTempAlias?'explicit-temp-alias-classified-without-physical-binding':'unsupported-temp-alias-has-unresolved-declaration',unresolved.length>0&&unresolved.every(n=>n.uncertainties.includes(explicitTempAlias?'EXPLICIT_TEMP_TABLE_BUFFER_ALIAS':'DECLARATION_AMBIGUOUS_OR_NOT_PRIOR')));
  await ev(`(()=>{const p=${panel};[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Buscar nodo por nombre, ruta o tipo').querySelector('input').value='localRow';[...p.querySelectorAll('button')].find(b=>b.textContent==='Buscar nodos').click();return true})()`);
  await until(`(${panel}).querySelector('h4')?.innerText.includes('localRow')`);
  check(explicitTempAlias?'temporary-alias-visible-in-Code':'unknown-temp-alias-visible-in-Code',await ev(`(${panel}).innerText.includes(${JSON.stringify(explicitTempAlias?'TemporaryDataAccess':'SCHEMA_CONTEXTUNKNOWN')})`));
  if(explicitTempAlias){
   const temp=unresolved.find(n=>n.label.startsWith('localRow ·')&&n.label.endsWith('ReadRecord'));if(!temp)throw Error('Explicit temporary FIND node required');const tempCard=`[...(${panel}).querySelectorAll('.code-discovery-inputs')].find(c=>c.innerText.includes(${JSON.stringify(temp.id)}))`,tempOpened=[];
   if(temp.evidenceIds.length>5)await ev(`([...(${tempCard}).querySelectorAll('button')].find(b=>b.textContent==='Mostrar más citas')).click();true`);
   for(let i=0;i<temp.evidenceIds.length;i++){
    await ev(`document.querySelector('#code-evidence-body').replaceChildren();[...(${tempCard}).querySelectorAll('button')].filter(b=>b.textContent==='Ver cita original')[${i}].click();true`);await until("document.querySelector('#code-evidence-body')?.innerText.length>30");tempOpened.push(await ev("document.querySelector('#code-evidence-body').innerText"));
   }
   write('opened-temp-provenance.json',tempOpened);check('temp-alias-table-and-original-read-citations-in-Edge',tempOpened.some(t=>t.includes('DEFINE BUFFER localRow FOR TEMP-TABLE Customer')&&t.includes('Línea 4'))&&tempOpened.some(t=>t.includes('DEFINE TEMP-TABLE Customer')&&t.includes('Línea 2'))&&tempOpened.some(t=>t.includes('FIND localRow')&&t.includes('Línea 14')));
   check('direct-temporary-citation-rejects-other-source-reader',(await get('/api/managed-code/probe/evidence/'+config.snapshotId+'/'+temp.evidenceIds[0],auth.denied)).status===403);
   fs.writeFileSync(path.join(out,'explicit-temp-alias.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
  }
  await ev(`(()=>{const p=${panel};[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Nodo origen').querySelector('input').value=${JSON.stringify(source.id)};[...p.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Nodo destino (opcional)').querySelector('input').value=${JSON.stringify(unresolved[0].id)};[...p.querySelectorAll('button')].find(b=>b.textContent==='Recorrer linaje').click();return true})()`);
  await until(`(${panel}).innerText.includes('No existe ruta en este grafo')`);
  check('no-fabricated-physical-route-to-unresolved-temp-alias',await ev(`(${panel}).innerText.includes('no prueba ausencia en runtime')`));
  fs.writeFileSync(path.join(out,'unresolved-alias.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
 const link='/api/managed-code/probe/evidence/'+config.snapshotId+'/'+node.evidence[0];check('direct-citation-rejects-other-source-reader',(await get(link,auth.denied)).status===403);
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.denied}});
 await cdp('Page.navigate',{url:'about:blank'});await until("location.href==='about:blank'");
 await cdp('Page.navigate',{url:origin+'/index.html#codigo?'+new URLSearchParams({source:'probe',revision:config.snapshotId,configuration:'1',lineage:'1'})});
 await until("document.querySelector('#code-status')?.innerText.length>0&&!document.querySelector('#code-status').innerText.includes('Cargando')");
 check('unauthorized-Edge-navigation-has-no-field-or-file-text',await ev("!document.querySelector('#code-body').innerText.includes('ttCard')&&!document.querySelector('#code-body').innerText.includes('probe.p')"));
 await new Promise((r,j)=>{const p=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll'),'revoke',root],{cwd:repo,windowsHide:true,stdio:'ignore'});p.on('exit',c=>c===0?r():j(Error('Revoke failed')))});check('source-withdrawal-closes-saved-citation',(await get(link)).status!==200);check('source-withdrawal-closes-lineage',(await get(route)).status!==200);
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});
 await cdp('Page.navigate',{url:'about:blank'});await until("location.href==='about:blank'");
 await cdp('Page.navigate',{url:origin+'/index.html#codigo?'+new URLSearchParams({source:'probe',revision:config.snapshotId,configuration:'1',lineage:'1'})});
 await until("document.querySelector('#code-status')?.innerText.length>0&&!document.querySelector('#code-status').innerText.includes('Cargando')");
 check('withdrawn-source-Edge-has-no-stale-field-text',await ev("!document.querySelector('#code-body').innerText.includes('ttCard')&&!document.querySelector('#code-body').innerText.includes('probe.p')"));
 write('result.json',{passed:checks.length,origin,browser:await cdp('Browser.getVersion'),viewport:'1440x1100',owned,source:'Own ABL fixture; native comparison, when supplied to Core, remains separate; no production business data',staticCandidates:true,nativeReferenceSeparate:true,noModels:true});
 }catch(e){write('failure.json',{error:String(e.stack)});if(ws)try{write('failure-dom.json',await ev('({url:location.href,text:document.body.innerText})'))}catch{}console.error(e);process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{owned,closed:true})}
}
