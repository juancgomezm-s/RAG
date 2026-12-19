'use strict';
// Actual Web and reader credentials; no model, business state, or external fetch.
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net'),crypto=require('crypto');
const repo=process.cwd(),root=path.resolve(process.argv[2]),baseline=process.argv[3]==='baseline',cfg=JSON.parse(fs.readFileSync(path.join(root,'launch.json'))),out=path.join(root,baseline?'edge-baseline':'edge');
if(fs.existsSync(out))throw Error('Fresh Edge output required');fs.mkdirSync(out);
let host,browser,ws,id=0;const pending=new Map(),checks=[],errors=[];
const wait=ms=>new Promise(r=>setTimeout(r,ms)),write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const hash=p=>crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const sealed=JSON.parse(fs.readFileSync(path.join(root,'dossier-before-query.json')));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' deadline'))},15000);pending.set(n,{resolve:r=>{clearTimeout(t);resolve(r)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.text);return r.result.value};
const until=async expression=>{for(let n=0;n<240;n++){if(await ev(expression))return;await wait(100)}throw Error('UI deadline '+expression)};
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await Promise.race([new Promise(r=>p.once('exit',r)),wait(5000).then(()=>{throw Error('Owned process stop deadline')})])}}
async function closeProfile(){const f=path.join(out,'edge-profile','DevToolsActivePort');if(!fs.existsSync(f))return;const v=fs.readFileSync(f,'utf8').trim().split(/\r?\n/);if(!/^\d+$/.test(v[0])||!/^\/devtools\/browser\/[a-f0-9-]+$/.test(v[1]))throw Error('Own browser endpoint');const x=new WebSocket('ws://127.0.0.1:'+v[0]+v[1]);await new Promise((resolve,reject)=>{const t=setTimeout(()=>reject(Error('Browser close deadline')),5000);x.onopen=()=>x.send(JSON.stringify({id:1,method:'Browser.close'}));x.onclose=x.onerror=()=>{clearTimeout(t);resolve()}})}
(async()=>{try{
 let raw='';for await(const chunk of process.stdin)raw+=chunk;const auth=JSON.parse(raw);
 const listener=net.createServer();await new Promise(r=>listener.listen(0,'127.0.0.1',r));const port=listener.address().port;await new Promise(r=>listener.close(r));if([5078,5079,5197,11434].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 const docs=cfg.state+'-documents';fs.mkdirSync(docs,{recursive:true});const profile=path.join(cfg.state,'provider.json');fs.writeFileSync(profile,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:1',model:'synthetic-unused',modelRevision:'fixture',dimensions:2,verifyModel:false}));
 const stateFile=path.join(cfg.analysis,'workspace.json'),before=hash(stateFile),log=fs.openSync(path.join(out,'host.log'),'w');
 host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll'),'--state',cfg.state,'--source',docs,'--manage-library','true','--library','qa','--provider',profile,'--port',String(port),'--managed-code-root',cfg.scope,'--code-analysis-source','own','--code-analysis-state-copy',cfg.analysis,'--identity','windows','--access-policy',path.join(cfg.state,'policy.json')],{cwd:repo,windowsHide:true,stdio:['ignore',log,log]});fs.closeSync(log);
 let ready=false;for(let n=0;n<240;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/api/product')).status===401){ready=true;break}}catch{}await wait(100)}check('anonymous-denied',ready);
 const base='/api/managed-code/own/revisions/'+cfg.snapshotId+'/ingestion-dossiers',query=new URLSearchParams({generation:cfg.generation,configuration:1,profileId:cfg.profileId}),detail=base+'/'+cfg.dossierId;
 const get=async(u,token=auth.allowed)=>{const r=await fetch(origin+u,{headers:{Authorization:'Bearer '+token}});return{status:r.status,value:await r.json().catch(()=>null)}};
 check('different-source-reader-denied',(await get(detail+'?'+query,auth.denied)).status===403);
 const first=await get(detail+'?'+query);check('sealed-partial-report-preserved-not-confirmed',first.status===200&&sealed.state==='Partial'&&first.value.state===sealed.state&&!!first.value.report===!!sealed.report&&JSON.stringify(first.value.report?.candidates.map(c=>[c.id,c.state])??[])===JSON.stringify(sealed.report?.candidates.map(c=>[c.id,c.state])??[]));write('dossier-api.json',first.value);
 check('stale-profile-denied',(await get(detail+'?'+new URLSearchParams({...Object.fromEntries(query),profileId:'wrong'}))).status!==200);
 check('stale-generation-denied',(await get(detail+'?'+new URLSearchParams({...Object.fromEntries(query),generation:cfg.generation+1}))).status!==200);
 browser=cp.spawn(path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe'),['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+path.join(out,'edge-profile'),'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(out,'edge-profile','DevToolsActivePort');for(let n=0;n<160&&!fs.existsSync(active);n++)await wait(100);const tabs=await(await fetch('http://127.0.0.1:'+fs.readFileSync(active,'utf8').split('\n')[0]+'/json/list')).json();ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text)};
 await cdp('Runtime.enable');await cdp('Page.enable');await cdp('Network.enable');await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+auth.allowed}});await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
 await cdp('Page.navigate',{url:origin+'/index.html#codigo?'+new URLSearchParams({source:'own',revision:cfg.snapshotId,configuration:1})});await until("document.querySelector('#code-body')?.innerText.includes('Etapas de análisis')");
 check('existing-profile-editors-preserve-include-policy',await ev(`(()=>{const p={name:'Own native path policy',languageVersion:'11.7',encodingName:'utf-8',schemaVersion:null,proPath:['.'],defines:{},includePathComparison:'windows-ascii-ignore-case'};const f=repositoryProfileFields(p);const read=f.read();let captured;const c=codeProfile({latest:'fixture',generation:1},{profile:p},(operation,value)=>{captured=value});c.dispatchEvent(new Event('submit',{cancelable:true}));return read.profile?.includePathComparison===p.includePathComparison&&normalizedUploadProfile(p).includePathComparison===p.includePathComparison&&captured?.profile?.includePathComparison===p.includePathComparison})()`));
 const link="[...document.querySelectorAll('#code-body a')].find(a=>a.textContent==='Expedientes de candidatos de ingesta')";
 const available=await ev(`!!(${link})`);write('baseline.json',{available,hasSchemaMap:!!cfg.schemaMap,baseline});
 if(baseline)check('RED-partial-dossier-has-no-entry-before-fix',!available&&!cfg.schemaMap);
 else{
  check('direct-dossier-link-independent-of-schema-map',available);await ev(`${link}.click();true`);
  await until("[...document.querySelectorAll('#code-body article')].some(a=>a.innerText.includes("+JSON.stringify(cfg.dossierId)+"))");
  await ev(`(()=>{const a=[...document.querySelectorAll('#code-body article')].find(a=>a.innerText.includes(${JSON.stringify(cfg.dossierId)}));a.querySelector('button').click();return true})()`);
  if(!sealed.report)await until("document.querySelector('#code-body')?.innerText.includes('Sin reporte de candidatos conservado; no interpretar como vacío válido.')");
  else await until("document.querySelector('#code-body')?.innerText.includes("+JSON.stringify(`Reporte ${sealed.report.version}; candidatos ${sealed.report.candidates.length}.`)+")");
  check('visible-honest-partial-not-empty-rule',await ev("document.querySelector('#code-body').innerText.includes('Parcial')&&!document.querySelector('#code-body').innerText.includes('Vacío en el alcance analizado')"));
  if(sealed.report)check('unknown-candidates-not-confirmed-rules',sealed.report.candidates.every(c=>c.state==='Desconocido')&&await ev("document.querySelector('#code-body').innerText.includes('Estado candidato: Desconocido')"));
  check('opening-dossier-read-only',hash(stateFile)===before&&JSON.stringify((await get(detail+'?'+query)).value)===JSON.stringify(first.value));
 }
 write('rendered.json',await ev("document.querySelector('#code-body').innerText"));fs.writeFileSync(path.join(out,'result.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 if(cfg.persistentRoot){
  const dynamic='/api/managed-code/own/revisions/'+cfg.snapshotId+'/dynamic-calls',catalog=await get(dynamic+'?generation='+cfg.generation),map=catalog.value.includeMaps[0];
  const persistentUrl=dynamic+'/persistent-origins?'+new URLSearchParams({generation:cfg.generation,includeMapId:map.id,rootPath:cfg.persistentRoot}),r=await get(persistentUrl);write('persistent-api.json',r.value);
  check('public-literal-origin-remains-unknown-no-dataset-binding',r.status===200&&r.value.calls[0].state==='Unknown'&&r.value.calls[0].argumentsState==='NotAnalyzed'&&r.value.calls[0].candidates[0].targetUnitPath===cfg.persistentTarget&&!r.value.runtimeVerified);
  check('public-persistent-origin-other-source-denied',(await get(persistentUrl,auth.denied)).status===403);
  await cdp('Page.navigate',{url:origin+'/index.html#codigo?'+new URLSearchParams({source:'own',revision:cfg.snapshotId,configuration:1,lineage:1})});
  const select=label=>`[...document.querySelectorAll('label')].find(l=>l.firstChild?.textContent===${JSON.stringify(label)})?.querySelector('select')`;
  await until(`(${select('Mapa dinámico')})?.options.length>1`);
  await ev(`(()=>{const s=${select('Mapa dinámico')};s.value=s.options[1].value;s.dispatchEvent(new Event('change'));[...document.querySelectorAll('button')].find(b=>b.textContent==='Consultar llamadas dinámicas').click();return true})()`);
  await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Ver origen persistente')");
  await ev(`(()=>{const s=${select('Mapa de includes del perfil')};s.value=${JSON.stringify(map.id)};s.dispatchEvent(new Event('change'));const r=${select('Raíz de expansión')};r.value=${JSON.stringify(cfg.persistentRoot)};[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver origen persistente'&&b.closest('article')?.innerText.includes(${JSON.stringify(cfg.persistentRoot)})).click();return true})()`);
  await until("document.querySelector('#code-body').innerText.includes('Creacion literal candidata')");check('public-origin-visible-in-Code-lineage',await ev(`document.querySelector('#code-body').innerText.includes(${JSON.stringify(cfg.persistentTarget+' → '+cfg.persistentTarget)})&&document.querySelector('#code-body').innerText.includes('Parametros no analizados')`));
  await ev(`[...document.querySelectorAll('section.code-card')].find(c=>c.firstElementChild?.textContent===${JSON.stringify(cfg.persistentTarget+' → '+cfg.persistentTarget)}).querySelector('button').click();true`);await until("document.querySelector('#code-evidence-body')?.innerText.includes('PERSISTENT SET hEntity')");check('public-creation-original-citation-opens',true);
  check('public-origin-read-only',hash(stateFile)===before);write('persistent-rendered.json',await ev("document.querySelector('#code-body').innerText"));fs.writeFileSync(path.join(out,'persistent.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
 if(!baseline){
  const retired=cp.spawnSync('dotnet',[path.join(repo,'artifacts/bin/Rag.ProDataSet.Discovery.Tests/Release/net10.0/Rag.IntegrationTests.dll'),'retire',cfg.scope,root],{cwd:repo,windowsHide:true,encoding:'utf8',timeout:30000});if(retired.status!==0)throw Error('Own QA source retirement failed');
  const denied=await get(detail+'?'+query);check('retired-source-no-dossier-or-metadata',denied.status!==200&&!JSON.stringify(denied.value).includes(cfg.dossierId));
  await cdp('Page.reload');await until("!document.querySelector('#code-body')?.innerText.includes("+JSON.stringify(cfg.dossierId)+")");check('reload-no-retired-dossier',true);
 }
 check('no-runtime-script-errors',errors.length===0);write('result.json',{passed:checks.length,baseline,origin,browser:await cdp('Browser.getVersion'),modelCalls:0,acceptsF2:false});
}catch(e){write('failure.json',{error:String(e.stack),errors});if(ws)try{write('failure-dom.json',await ev('document.body.innerText'))}catch{}process.exitCode=1}
finally{let closed=true;try{await closeProfile()}catch{closed=false;process.exitCode=1}ws?.close();await stop(browser);await stop(host);write('closed.json',{closed,ownHostStopped:true})}})();
