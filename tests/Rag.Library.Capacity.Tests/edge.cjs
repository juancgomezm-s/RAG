'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,fixtures,phase]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5078','5079','5197'].includes(new URL(origin).port)||fs.existsSync(out))throw Error('New isolated QA evidence required');
fs.mkdirSync(out,{recursive:true});const checks=[],pending=new Map();let ws,browser,id=0;
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>reject(Error(method+' timeout')),45000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value};
const until=async expression=>{for(let n=0;n<600;n++){if(await ev(expression))return;await wait(100)}throw Error('UI timeout '+expression)};
const shot=async name=>fs.writeFileSync(path.join(out,name+'.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
const button=text=>`[...document.querySelectorAll('button')].find(e=>e.textContent===${JSON.stringify(text)})`;
const press=async text=>{await ev(`${button(text)}.focus();true`);await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',windowsVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13})};
const go=async p=>cdp('Page.navigate',{url:origin+p});
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(!marker.qaOnly||!marker.synthetic||(phase==='indexed-publish'?marker.indexedPublish!==true:phase==='mass-upload'?marker.massUpload!==true:marker.capacity!==32))throw Error('Synthetic capacity QA marker required');
 const profile=path.join(path.resolve(out),'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)']||process.env.ProgramFiles,'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{stdio:'ignore',windowsHide:true});
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<100&&!fs.existsSync(active);n++)await wait(100);const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await cdp('Page.addScriptToEvaluateOnNewDocument',{source:`(()=>{const raw=window.fetch.bind(window);window.fetch=async(...args)=>{if(new URL(typeof args[0]==='string'?args[0]:args[0].url,location.href).pathname==='/api/documents/plan'&&!sessionStorage.capacityPlanHeld){sessionStorage.capacityPlanHeld='1';window.capacityPlanHeld=true;await new Promise(r=>window.releaseCapacityPlan=r);}return raw(...args);};})()`});
 if(phase==='indexed-publish'){
  await go('/documents.html');await until('window.capacityPlanHeld===true');check('upload-stays-available-during-preview',await ev("!document.querySelector('#doc-files').disabled"));await ev('window.releaseCapacityPlan();true');
  await until(`!!${button('Publicar')}`);check('indexed-capacity-declared',await ev("document.body.innerText.includes('100000 documentos')"));await press('Publicar');
  await until("(async()=>{const r=await fetch('/api/documents/publish/status');window.qaJob=(await r.json()).publishing;return window.qaJob&&window.qaJob.state!=='Running'})()");const job=await ev('window.qaJob');write('publish-status.json',job);
  check('publication-completes',job.state==='Done');check('completed-count-survives-seal',job.completed===marker.documents&&job.remaining===0);
  await until("document.querySelectorAll('.doc-table tbody tr').length===200");check('first-page-200',true);await shot('Documentos-publicados');await press('Siguiente');await until(`document.querySelectorAll('.doc-table tbody tr').length===${marker.documents-200}`);check('remaining-page-count',true);
  await ev("document.querySelector('#doc-filter').value='doc-0239.txt';true");await press('Filtrar');await until("document.querySelectorAll('.doc-table tbody tr').length===1&&document.querySelector('.doc-table').innerText.includes('doc-0239.txt')");check('filter-finds-last-document',true);
  await go('/ask.html');await until("!!document.querySelector('#ask-question')");await ev("document.querySelector('#ask-question').value='CONTROLX239';true");await press('Preguntar');await until("!document.querySelector('#ask-question').disabled&&!!document.querySelector('.ask-turn')");check('last-document-searchable',await ev("document.querySelector('.ask-sources').innerText.includes('CONTROLX239')"));await shot('Pregunta-ultimo-documento');
  write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),synthetic:true,origin,documents:marker.documents});return;
 }
 // Una carga que acaba de terminar repinta la pantalla: el nodo se busca de nuevo si cambió entre medias.
 async function files(names){for(let n=0;;n++)try{return await choose(names)}catch(e){if(n===20||!/node/i.test(e.message))throw e;await wait(100)}}
 async function choose(names){await until("document.querySelector('#doc-files')&&!document.querySelector('#doc-files').disabled");const d=await cdp('DOM.getDocument'),n=await cdp('DOM.querySelector',{nodeId:d.root.nodeId,selector:'#doc-files'});await cdp('DOM.setFileInputFiles',{nodeId:n.nodeId,files:names.map(n=>path.join(fixtures,n))});}
 async function upload(names){await files(names);await until(`!${button('Subir archivos')}.disabled`);await press('Subir archivos');await until("document.querySelector('#doc-files')?.files.length===0");}
 // Si la carga cambió la carpeta después de mostrar la vista previa, la página enseña la nueva y se publica esa.
 async function publish(count){
  const ready=`!!${button('Publicar')}&&!${button('Publicar')}.disabled`,done=`document.querySelectorAll('.doc-table tbody tr').length===${count}`;
  for(let n=0;n<3;n++){await until(ready);await press('Publicar');await until(`${done}||document.body.innerText.includes('cambió desde la vista previa')&&${ready}`);if(await ev(done))return;}
  throw Error('Publication needed too many reviews');
 }
 const controls=(a,b)=>Array.from({length:b-a+1},(_,i)=>`control${String(i+a).padStart(2,'0')}.txt`);
 if(phase==='mass-upload'){
  await go('/documents.html');await until('window.capacityPlanHeld===true');await ev('window.releaseCapacityPlan();true');
  await until("document.querySelector('#doc-files')&&!document.querySelector('#doc-files').disabled");
  check('indexed-by-default-in-product',await ev("document.body.innerText.includes('100000 documentos')"));
  await ev(`(()=>{const raw=window.fetch.bind(window);window.sentPieces=[];window.fetch=async(...args)=>{if(args[1]?.method!=='PUT')return raw(...args);window.sentPieces.push(args[0]);const lost=window.sentPieces.length===2,response=await raw(...args);if(lost&&response.ok)throw Error('Synthetic lost response after commit');return response;};return true;})()`);
  await files(controls(1,13));await until(`!${button('Subir archivos')}.disabled`);await press('Subir archivos');
  await until("document.body.innerText.includes('Subidos 13 archivos')");
  check('lost-response-is-repeated-without-asking',await ev('window.sentPieces.length===14&&new Set(window.sentPieces).size===13'));
  const before=await(await fetch(origin+'/api/documents')).json();check('no-duplicates-before-publish',before.folderFiles===13&&before.published.length===0);
  await until(`!!${button('Publicar')}`);await press('Publicar');
  await until("(async()=>{const r=await fetch('/api/documents/publish/status');window.qaJob=(await r.json()).publishing;return window.qaJob&&window.qaJob.state!=='Running'})()");
  const job=await ev('window.qaJob');write('publish-status.json',job);check('durable-publish-job-done',job.state==='Done');
  await until("document.querySelectorAll('.doc-table tbody tr').length===13");check('thirteen-documents-published-in-one-selection',true);await shot('Documentos-carga-masiva');
  await go('/ask.html');await until("!!document.querySelector('#ask-question')");await ev("document.querySelector('#ask-question').value='CAPACIDADX13';true");await press('Preguntar');await until("!!document.querySelector('.ask-sources')&&document.querySelector('.ask-sources').innerText.includes('CAPACIDADX13')");
  check('last-document-found-in-browser',true);await shot('Consulta-ultimo-documento');
  write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),synthetic:true,origin});return;
 }
 await go('/documents.html');await until("!!document.querySelector('#doc-files')");
 await until("window.capacityPlanHeld===true");
 check('pending-preview-does-not-block-choosing-files',await ev(`!document.querySelector('#doc-files').disabled&&${button('Subir archivos')}.disabled`));
 await ev("window.releaseCapacityPlan();true");await until("!document.querySelector('#doc-files').disabled");
 check('capacity-and-automatic-batches-declared-before-upload',await ev("document.body.innerText.includes('32 documentos')&&document.body.innerText.includes('se envía por partes')"));
 if(phase==='initial'){
  await upload(['v1.pdf',...controls(1,11)]);await publish(12);check('twelve-visible-documents',await ev("document.querySelectorAll('.doc-table tbody tr').length===12"));await shot('Documentos-12');
 }
 async function ask(q){await go('/ask.html');await until("!!document.querySelector('#ask-question')");await ev(`document.querySelector('#ask-question').value=${JSON.stringify(q)};document.querySelector('#ask-question').dispatchEvent(new Event('input',{bubbles:true}));true`);await press('Preguntar');await until("!document.querySelector('#ask-question').disabled&&!!document.querySelector('.ask-turn')");}
 await ask('Prisma Control');await until("document.querySelector('.ask-thread img')?.complete&&document.querySelector('.ask-thread img').naturalWidth>0");
 check('correct-product-page-and-illustration',await ev("document.querySelector('.ask-thread').innerText.includes('ZX30')&&document.querySelector('.ask-thread').innerText.includes('página 2')&&!document.querySelector('.ask-thread iframe,.ask-thread object,.ask-thread embed')"));
 const pixel=await ev("(()=>{const i=document.querySelector('.ask-thread img'),c=document.createElement('canvas');c.width=i.naturalWidth;c.height=i.naturalHeight;c.getContext('2d').drawImage(i,0,0);return [...c.getContext('2d').getImageData(30,30,1,1).data].slice(0,3)})()");check('red-figure-pixels',pixel.every((x,i)=>Math.abs(x-[210,30,40][i])<=2));
 await press('Ver cita de la página 2');await until("document.querySelector('.ask-source-detail')?.innerText.includes('ZX30')");check('citation-literal-opens',true);await shot('Pregunta-producto-'+phase);
 await ask('CAPACIDADX11');check('document-beyond-eight-has-own-citation',await ev("document.querySelector('.ask-sources').innerText.includes('CAPACIDADX11')"));
 if(phase==='restart'){
  await go('/documents.html');await until("!!document.querySelector('#doc-files')");
  await upload(controls(12,19));await upload(controls(20,27));await upload(controls(28,31));await publish(32);
  await files(['overflow.txt']);await until("document.body.innerText.includes('Quedan 0 lugares')");await press('Subir archivos');
  await until("document.body.innerText.includes('La biblioteca está llena: admite 32 documentos')");check('33rd-document-is-not-stored-and-says-why',await ev("document.querySelectorAll('.doc-table tbody tr').length===32"));
  await until(`!!${button('Descartar')}`);await press('Descartar');await ev("[...document.querySelectorAll('button')].find(e=>e.textContent.startsWith('Confirmar: borrar')).click();true");await until("document.body.innerText.includes('Carga descartada')");
  const rejected=await ev("(async()=>{const f=new FormData();f.append('files',new Blob(['FICTICIO exceso']),'overflow.txt');f.append('language','es');const r=await fetch('/api/documents/upload',{method:'POST',body:f});return {status:r.status,text:await r.text()}})()");
  write('over-capacity-response.json',rejected);
  check('server-independently-rejects-33rd',rejected.status===409&&rejected.text.includes('32 documentos'));await shot('Documentos-limite-32');
  await ask('CAPACIDADX31');check('last-of-32-has-own-citation',await ev("document.querySelector('.ask-sources').innerText.includes('CAPACIDADX31')"));
  await ask('Prisma Control');await until("document.querySelector('.ask-thread img')?.naturalWidth>0");check('PDF-survives-32-document-publication',true);
  const savedImage=await ev("document.querySelector('.ask-thread img').src");
  await go('/documents.html');await until("document.querySelector('#doc-files')&&!document.querySelector('#doc-files').disabled");
  const pdfRow="[...document.querySelectorAll('.doc-table tbody tr')].find(r=>r.innerText.includes('v1.pdf'))";
  await ev(`${pdfRow}.querySelector('button').click();true`);await until(`${pdfRow}?.innerText.includes('Oculto')`);
  const deniedImage=await ev(`(async()=>{const r=await fetch(${JSON.stringify(savedImage)});return r.status})()`);
  check('revocation-closes-direct-PDF-image',deniedImage===409);
  await ask('Prisma Control');check('revoked-PDF-no-illustration-in-new-answer',await ev("!document.querySelector('.ask-thread img')"));
  await go('/documents.html');await until("document.querySelector('#doc-files')&&!document.querySelector('#doc-files').disabled");
  await ev(`${pdfRow}.querySelector('button').click();true`);await until(`${pdfRow}?.innerText.includes('Ocultar')`);
  await ask('Prisma Control');await until("document.querySelector('.ask-thread img')?.naturalWidth>0");check('regrant-restores-authorized-figure',true);await shot('Figura-permisos-32');
 }
 check('no-horizontal-overflow',await ev("document.documentElement.scrollWidth<=innerWidth"));
 write('result.json',{passed:checks.length,phase,browser:await cdp('Browser.getVersion'),synthetic:true,origin});
 }catch(e){try{await shot('failure');write('failure-body.json',await ev('document.body.innerText'))}catch{}write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}if(browser&&browser.exitCode===null){browser.kill();await new Promise(r=>browser.once('exit',r))}write('closed.json',{browserClosed:true})}
})();
