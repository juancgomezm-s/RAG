'use strict';
const fs=require('fs'),path=require('path'),cp=require('child_process'),net=require('net'),crypto=require('crypto');
const out=path.resolve(process.argv[2]),repo=path.resolve(__dirname,'../..');if(fs.existsSync(out))throw Error('New output required');fs.mkdirSync(out,{recursive:true});
const wikimediaRequests=[];const checks=[],owned=[],wait=ms=>new Promise(r=>setTimeout(r,ms)),write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2)),check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};let host,browser,ws,id=0;const pending=new Map();
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},20000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error('Browser expression failed');return r.result.value},until=async e=>{for(let n=0;n<250;n++){if(await ev(e))return;await wait(100)}throw Error('Browser condition timeout: '+e)};
const api=(url,body)=>ev(`(async()=>{const r=await fetch(${JSON.stringify(url)},${body===undefined?"{cache:'no-store'}":JSON.stringify({method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)})});return {status:r.status,value:await r.json().catch(()=>null)}})()`);
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
(async()=>{try{
 const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const port=s.address().port;await new Promise(r=>s.close(r));if([5078,5079,5197].includes(port))throw Error('Reserved port');const origin='http://127.0.0.1:'+port;
 async function launch(mode){const root=path.join(out,'synthetic-'+mode),fd=fs.openSync(path.join(out,mode+'.log'),'w');host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll'),'host',root,String(port),...(process.argv[3]?[path.resolve(process.argv[3])]:[])],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push(host.pid);for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');try{if((await fetch(origin+'/api/product')).ok)return}catch{}await wait(100)}throw Error('No HTTP 200')}
 await launch('reader');check('loopback-HTTP200-before-Edge',true);
 const profile=path.join(out,'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe');browser=cp.spawn(edge,['--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});owned.push(browser.pid);
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<150&&!fs.existsSync(active);n++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.method==='Network.requestWillBeSent'&&/https?:\/\/(?:[^/]*\.)?(?:wikipedia|wikimedia)\.org\//.test(m.params.request.url))wikimediaRequests.push(m.params.request.url);const p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1365,height:1000,deviceScaleFactor:1,mobile:false});
 async function open(){await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&!document.querySelector('#ask-question').disabled");}
 async function ask(q){await ev(`([...document.querySelectorAll('button')].find(b=>b.textContent==='Nueva conversación')).click();document.querySelector('#ask-question').value=${JSON.stringify(q)};document.querySelector('.ask-form').requestSubmit();true`);await until("document.querySelector('.ask-turn')&&!document.querySelector('#ask-question').disabled&&!document.querySelector('.ask-turn.ask-running')");}
 const view=()=>ev("({text:document.querySelector('.ask-thread').innerText,images:[...document.querySelectorAll('.ask-thread img')].map(i=>({url:i.src,loaded:i.complete&&i.naturalWidth>0})),embedded:!!document.querySelector('.ask-thread iframe,.ask-thread embed,.ask-thread object'),answers:document.querySelectorAll('.ask-answer').length})");
 const session=async()=>{const list=(await api('/api/sessions')).value.items;return (await api('/api/sessions/'+list[0].id)).value;};
 async function reopen(id){await open();await until("document.querySelector('.ask-sessions button')");await ev(`[...document.querySelectorAll('.ask-sessions li')].find(li=>li.dataset.sessionId===${JSON.stringify(id)}).querySelector('button').click();true`);await until("document.querySelector('.ask-turn')");}
 const real=!!process.argv[3],question=real?'Ciclo hidrológico':'evaporación',revision=real?176222138:101;
 await open();await ask(question);const saved=await session(),cite=saved.turns[0].citations.find(c=>c.text.startsWith(real?'# Ciclo hidrológico':'# Agua sintética'));
 check('question-in-standard-Preguntar-has-literal-evidence',!!cite);
 check('native-origin-not-cached-in-history',!JSON.stringify(saved).includes('es.wikipedia.org'));
 await ev(`[...document.querySelectorAll('.ask-sources li')].find(li=>li.querySelector('blockquote')?.textContent.startsWith(${JSON.stringify(real?'# Ciclo hidrológico':'# Agua sintética')})).querySelector('button').click();true`);
 await until("!!document.querySelector('.ask-native-source a')");
 await ev("document.querySelector('.ask-native-source').scrollIntoView({block:'center'});true");const native=await ev("({href:document.querySelector('.ask-native-source a').href,text:document.querySelector('.ask-native-source').parentElement.innerText})");
 check('native-revision-section-link-visible',native.href.startsWith('https://es.wikipedia.org/w/index.php?oldid='+revision+'#')&&native.text.includes('CC-BY-SA-4.0'));
 check('local-original-link-preserved',await ev("!!document.querySelector('.ask-source-detail a[href^=\"/api/evidence/\"]')"));
 const original=await ev(`fetch(${JSON.stringify(cite.link||'/api/evidence/'+cite.resultId+'/'+cite.id+'/text')}).then(async r=>({status:r.status,text:await r.text()}))`);
 check('local-original-opens-captured-section',original.status===200&&original.text.includes(real?'hidrológico':'evaporación'));
 check('no-fabricated-PDF-page-or-image',!await ev("!!document.querySelector('.ask-thread img,.ask-thread iframe,.ask-thread object,.ask-thread embed')")&&cite.page==null);
 fs.writeFileSync(path.join(out,'desktop-native-citation.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await api('/test/revoke',{});const denied=await api('/api/evidence/'+cite.resultId+'/'+cite.id);
 check('revocation-denies-direct-evidence-and-origin',denied.status!==200&&!JSON.stringify(denied.value).includes('es.wikipedia.org'));
 await cdp('Page.navigate',{url:'about:blank'});await reopen(saved.id);
 check('reloaded-history-has-no-revoked-native-link',!await ev("!!document.querySelector('.ask-native-source')")&&!(await view()).text.includes(real?'Wikipedia en español':'Autores ficticios'));
 await ask(question);check('new-query-does-not-return-revoked-origin',!await ev("!!document.querySelector('.ask-native-source')"));
 await api('/test/restore',{});await ask(question);
 await ev(`[...document.querySelectorAll('.ask-sources li')].find(li=>li.querySelector('blockquote')?.textContent.startsWith(${JSON.stringify(real?'# Ciclo hidrológico':'# Agua sintética')})).querySelector('button').click();true`);await until("!!document.querySelector('.ask-native-source a')");
 check('restore-returns-same-frozen-revision',await ev(`document.querySelector('.ask-native-source a').href.includes('oldid=${revision}#')`));
 await cdp('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
 await ev("document.querySelector('.ask-native-source').scrollIntoView({block:'center'});true");
 check('mobile-native-link-visible',await ev("(()=>{const r=document.querySelector('.ask-native-source a').getBoundingClientRect();return r.top>=0&&r.bottom<=innerHeight})()"));
 check('mobile-native-citation-without-overflow',await ev('document.documentElement.scrollWidth<=innerWidth'));
 fs.writeFileSync(path.join(out,'mobile-native-citation.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await ask('ZZXQVP receta de tarta marciana');check('unverified-result-does-not-auto-display-native-metadata',!await ev("!!document.querySelector('.ask-native-source')")&&(await view()).images.length===0);
 check('no-query-time-Wikimedia-fetch',wikimediaRequests.length===0);
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),origin,synthetic:!real,offlineWikipediaCapture:real,realAssetsAndQuerySessionEndpoints:true,viewports:['1365x1000','390x844'],model:'constant in-memory vectors; no generator, engine or external calls',owned});
 }catch(e){write('failure.json',{error:String(e.stack)});if(ws)try{write('failure-dom.json',await ev('({url:location.href,text:document.body.innerText})'))}catch{}console.error(String(e));process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}await stop(browser);await stop(host);write('closed.json',{owned,closed:true})}
})();
