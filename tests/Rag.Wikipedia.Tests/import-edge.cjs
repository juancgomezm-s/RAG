'use strict';
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net'),crypto=require('crypto');
const out=path.resolve(process.argv[2]),repo=path.resolve(__dirname,'../..');if(fs.existsSync(out))throw Error('New output required');fs.mkdirSync(out,{recursive:true});
const wikimediaRequests=[];const checks=[],owned=[],wait=ms=>new Promise(r=>setTimeout(r,ms)),write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2)),check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};let host,browser,ws,id=0;const pending=new Map();
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},20000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||'Browser expression failed');return r.result.value},until=async e=>{for(let n=0;n<250;n++){if(await ev(e))return;await wait(100)}throw Error('Browser condition timeout: '+e)};
const api=(url,body)=>ev(`(async()=>{const r=await fetch(${JSON.stringify(url)},${body===undefined?"{cache:'no-store'}":JSON.stringify({method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)})});return {status:r.status,value:await r.json().catch(()=>null)}})()`);
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
(async()=>{try{
 const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const port=s.address().port;await new Promise(r=>s.close(r));if([5078,5079,5197].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 async function launch(mode){const root=path.join(out,'synthetic-'+mode),fd=fs.openSync(path.join(out,mode+'.log'),'w');host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll'),'import-host',root,String(port),...(process.argv[3]?[path.resolve(process.argv[3])]:[])],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push(host.pid);for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/api/product')).ok)return}catch{}await wait(100)}throw Error('No HTTP 200')}
 await launch('reader');check('loopback-HTTP200-before-Edge',true);
 const profile=path.join(out,'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe');browser=cp.spawn(edge,['--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});owned.push(browser.pid);
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<150&&!fs.existsSync(active);n++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.method==='Network.requestWillBeSent'&&/https?:\/\/(?:[^/]*\.)?(?:wikipedia|wikimedia)\.org\//.test(m.params.request.url))wikimediaRequests.push(m.params.request.url);const p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1365,height:1000,deviceScaleFactor:1,mobile:false});
 async function open(){await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&!document.querySelector('#ask-question').disabled");}
 async function ask(q){await ev(`([...document.querySelectorAll('button')].find(b=>b.textContent==='Nueva conversación')).click();document.querySelector('#ask-question').value=${JSON.stringify(q)};document.querySelector('.ask-form').requestSubmit();true`);await until("document.querySelector('.ask-turn')&&!document.querySelector('#ask-question').disabled&&!document.querySelector('.ask-turn.ask-running')");}
 const view=()=>ev("({text:document.querySelector('.ask-thread').innerText,images:[...document.querySelectorAll('.ask-thread img')].map(i=>({url:i.src,loaded:i.complete&&i.naturalWidth>0})),embedded:!!document.querySelector('.ask-thread iframe,.ask-thread embed,.ask-thread object'),answers:document.querySelectorAll('.ask-answer').length})");
 const session=async()=>{const list=(await api('/api/sessions')).value.items;return (await api('/api/sessions/'+list[0].id)).value;};
 async function reopen(id){await open();await until("document.querySelector('.ask-sessions button')");await ev(`[...document.querySelectorAll('.ask-sessions li')].find(li=>li.dataset.sessionId===${JSON.stringify(id)}).querySelector('button').click();true`);await until("document.querySelector('.ask-turn')");}
 const real=!!process.argv[3],packet=path.join(out,'synthetic-reader','packet'),packageInput=JSON.parse(fs.readFileSync(path.join(packet,'package.json'),'utf8'));
 const firstFigure=packageInput.articles.flatMap(a=>(a.figures||[]).map(f=>({article:a,figure:f})))[0];
 async function documents(){await cdp('Page.navigate',{url:origin+'/documents.html'});await until("!!document.querySelector('#wiki-package')&&!document.querySelector('#doc-files')?.disabled");}
 async function folder(directory){const doc=await cdp('DOM.getDocument');const node=await cdp('DOM.querySelector',{nodeId:doc.root.nodeId,selector:'#wiki-package'});await cdp('DOM.setFileInputFiles',{nodeId:node.nodeId,files:[directory]});await until("document.querySelector('#wiki-package').files.length>0");}
 const click=label=>ev(`[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(label)}).click();true`);
 async function jobState(){return (await api('/api/documents/publish/status')).value.publishing;}
 async function waitJob(state){for(let n=0;n<200;n++){const j=await jobState();if(j?.state===state)return j;await wait(100)}throw Error('Job did not reach '+state)}
 await documents();const before=(await api('/test/state')).value;
 check('administrator-enters-existing-Documentos',await ev("!!document.querySelector('#wiki-import-title')&&!!document.querySelector('#doc-plan-title')"));
 // A separate copy of this test's selected packet; never edit the captured original.
 const bad=path.join(out,'bad-packet');fs.cpSync(packet,bad,{recursive:true});const png=path.join(bad,firstFigure.figure.file),b=fs.readFileSync(png);b[b.length-1]^=1;fs.writeFileSync(png,b);
 await folder(bad);await click('Revisar paquete');await until("!document.querySelector('#wiki-package').disabled&&document.querySelector('#documents-root [role=status]').textContent.length>0");
 check('tampered-integrity-visible-rejection-no-publication',(await api('/test/state')).value.publication===before.publication&&!await ev("!!document.querySelector('#wiki-plan ul')"));
 await folder(packet);await click('Revisar paquete');await until("!!document.querySelector('#wiki-plan ul')");
 const selected=await ev("document.querySelector('#wiki-preparations').value"),plan=(await api('/api/documents/wikipedia/'+selected)).value;
 check('folder-select-reuses-shared-package-plan',plan.canConfirm&&plan.sections.length===packageInput.articles.reduce((n,a)=>n+a.anchors.length,0)&&plan.articles.length===packageInput.articles.length);
 check('plan-has-version-sections-variant-and-warnings',await ev("document.querySelector('#wiki-plan').innerText.includes('Miniatura')&&document.querySelector('#wiki-plan').innerText.includes('revisión')&&document.querySelector('#wiki-plan').innerText.includes('sin figura')"));
 fs.writeFileSync(path.join(out,'documentos-plan.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await api('/test/fail',{});await click('Confirmar y publicar paquete');const failed=await waitJob('Failed');
 check('failure-before-seal-preserves-old-publication',(await api('/test/state')).value.publication===before.publication&&(await api('/test/state')).value.documents===1);
 await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Reanudar publicación'&&!b.disabled)");await click('Reanudar publicación');await waitJob('Done');
 check('normal-durable-resume-publishes-complete-package',(await api('/test/state')).value.documents===1+plan.sections.length);
 // The normal screen refresh also owns the existing product gate. Record and retry only its explicit busy response.
 async function afterRefresh(url,body){for(let n=0;n<30;n++){const r=await api(url,body);write('last-admin-response.json',{url,...r});if(r.status!==429||r.value?.code!=='busy')return r;await wait(100)}throw Error('Product gate stayed busy');}
 const repeated=await afterRefresh('/api/documents/wikipedia/confirm',{id:selected,visible:true});check('replay-does-not-duplicate-documents',repeated.status===200&&(await api('/test/state')).value.documents===1+plan.sections.length);
 const discarded=await afterRefresh('/api/documents/wikipedia/discard',{id:selected});check('discard-preparation-keeps-published-data',discarded.status===200&&(await api('/test/state')).value.documents===1+plan.sections.length);
 await api('/test/reader',{});await cdp('Page.navigate',{url:'about:blank'});await cdp('Page.navigate',{url:origin+'/documents.html'});await until("document.querySelector('#documents-root')?.innerText.includes('no puede')");
 check('reader-has-no-import-controls',!await ev("!!document.querySelector('#wiki-package')"));
 const denied=await api('/api/documents/wikipedia');const deniedConfirm=await api('/api/documents/wikipedia/confirm',{id:selected,visible:true});
 const deniedUpload=await ev("fetch('/api/documents/wikipedia/preview',{method:'POST',body:new FormData()}).then(r=>r.status)");
 check('reader-API-denied-before-body-or-package-access',denied.status===403&&deniedConfirm.status===403&&deniedUpload===403);
 await open();await ask(real?'Diagrama del ciclo hidrológico':'evaporación');const saved=await session();let chosen=null;
 for(const c of saved.turns[0].citations){const value=(await api('/api/evidence/'+c.resultId+'/'+c.id)).value;if(value?.wikipedia?.figure){chosen={citation:c,origin:value.wikipedia};break}}
 check('reader-Preguntar-recovers-source-with-local-figure',!!chosen);
 await ev(`[...document.querySelectorAll('.ask-sources li')].find(li=>li.querySelector('.ask-source-place')?.textContent.includes(${JSON.stringify(path.posix.basename(chosen.citation.unitPath))})).querySelector('button').click();true`);
 await until("!!document.querySelector('.ask-wikipedia-figure img')&&document.querySelector('.ask-wikipedia-figure img').complete&&document.querySelector('.ask-wikipedia-figure img').naturalWidth>0");
 const rendered=await ev("(async()=>{const img=document.querySelector('.ask-wikipedia-figure img'),r=await fetch(img.src),b=await r.arrayBuffer();return {width:img.naturalWidth,height:img.naturalHeight,hash:[...new Uint8Array(await crypto.subtle.digest('SHA-256',b))].map(x=>x.toString(16).padStart(2,'0')).join(''),caption:img.closest('figure').innerText}})()");
 check('real-image-rendered-after-staging-removal',rendered.hash===chosen.origin.figure.sha256&&rendered.width===chosen.origin.figure.width&&rendered.height===chosen.origin.figure.height);
 check('citation-original-revision-and-variant',chosen.origin.oldId===firstFigure.article.oldId&&rendered.caption.includes('Miniatura')&&!await ev("!!document.querySelector('.ask-thread iframe,.ask-thread embed')"));
 await ev("document.querySelector('.ask-wikipedia-figure').scrollIntoView({block:'center'});true");fs.writeFileSync(path.join(out,'reader-native-figure.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 check('no-query-time-Wikimedia-fetch',wikimediaRequests.length===0);
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),origin,syntheticProvider:true,realWikipediaPackage:real,realProductEndpoints:true,viewport:'1365x1000',owned});
 }catch(e){write('failure.json',{error:String(e.stack)});if(ws)try{write('failure-dom.json',await ev('({url:location.href,text:document.body.innerText})'))}catch{}console.error(String(e));process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{owned,closed:true})}
})();
