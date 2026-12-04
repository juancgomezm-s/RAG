'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),crypto=require('node:crypto');
const [origin,out,fixtures,trial='',trialReport='']=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5078','5079','5099','5197'].includes(new URL(origin).port)||fs.existsSync(out))throw Error('Fresh isolated QA origin required');
fs.mkdirSync(out,{recursive:true});const checks=[],pending=new Map();let ws,browser,id=0;
const write=(name,v)=>fs.writeFileSync(path.join(out,name),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>reject(Error(method+' timeout')),45000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value};
const until=async e=>{for(let n=0;n<900;n++){if(await ev(e))return;await wait(100)}throw Error('QA condition timeout')};
const button=t=>`[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(t)})`;
const press=async t=>{await ev(`${button(t)}.focus();true`);await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',windowsVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13})};
const openCitation=async()=>press(await ev("document.querySelector('.ask-product-card button')?.textContent")||'Ver el pasaje completo');
const go=async p=>cdp('Page.navigate',{url:origin+p});
const shot=async name=>{if(!trial)fs.writeFileSync(path.join(out,name+'.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'))};
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(!marker.qaOnly||!marker.figureOmissions||marker.trialIncluded!==!!trial)throw Error('Figure QA marker missing');
 const profile=path.join(path.resolve(out),'edge-profile'),edge=path.join(process.env['ProgramFiles(x86)']||process.env.ProgramFiles,'Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{stdio:'ignore',windowsHide:true});
 const active=path.join(profile,'DevToolsActivePort');for(let n=0;n<100&&!fs.existsSync(active);n++)await wait(100);const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}};
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await go('/documents.html');await until("document.querySelector('#doc-files')&&!document.querySelector('#doc-files').disabled");
 const doc=await cdp('DOM.getDocument'),input=await cdp('DOM.querySelector',{nodeId:doc.root.nodeId,selector:'#doc-files'});
 await cdp('DOM.setFileInputFiles',{nodeId:input.nodeId,files:[path.join(fixtures,'bitmap-mask.pdf'),path.join(fixtures,'prisma/v1.pdf'),...(trial?[path.resolve(trial)]:[])]});await press('Subir archivos');await until(`!!${button('Publicar')}`);await press('Publicar');
 await until("(async()=>{const r=await fetch('/api/documents/publish/status');window.qaJob=(await r.json()).publishing;return window.qaJob&&window.qaJob.state!=='Running'})()");const job=await ev('window.qaJob');
 write('preparation-metadata.json',{state:job.state,preparation:job.result?.pdfPreparation,completed:job.completed,error:job.error});check('indexed-publication-completed',job.state==='Done');
 const prepared=job.result.pdfPreparation;check('mask-preparation-is-partial-not-failed',prepared.some(x=>x.path.endsWith('bitmap-mask.pdf')&&x.state==='Partial'&&x.count===1));check('ordinary-bitmap-remains-complete',prepared.some(x=>x.path.endsWith('v1.pdf')&&x.state==='Complete'&&x.count===1));
 async function ask(q){await go('/ask.html');await until("!!document.querySelector('#ask-question')");await ev(`document.querySelector('#ask-question').value=${JSON.stringify(q)};document.querySelector('#ask-question').dispatchEvent(new Event('input',{bubbles:true}));true`);await press('Preguntar');await until("!document.querySelector('#ask-question').disabled&&!!document.querySelector('.ask-turn')");}
 await ask('Control Mascara');await until("document.querySelector('.ask-thread img')?.complete&&document.querySelector('.ask-thread img').naturalWidth>0");
 check('masked-pdf-has-information-image-and-page-one',await ev("document.querySelector('.ask-thread').innerText.includes('MASK30')&&document.querySelector('.ask-thread').innerText.includes('página 1')&&!document.querySelector('.ask-thread iframe,.ask-thread object,.ask-thread embed')"));
 const rgb=await ev("(()=>{const i=document.querySelector('.ask-thread img'),c=document.createElement('canvas');c.width=i.naturalWidth;c.height=i.naturalHeight;c.getContext('2d').drawImage(i,0,0);return [...c.getContext('2d').getImageData(30,30,1,1).data].slice(0,3)})()");check('verified-red-bitmap-rendered',rgb.every((x,i)=>Math.abs(x-[210,30,40][i])<=2));
 const savedImage=await ev("document.querySelector('.ask-thread img').src");await openCitation();await until("document.querySelector('.ask-source-detail')?.innerText.includes('MASK30')");check('literal-citation-opens',true);await shot('Ficha-mascara');
 const missing=savedImage.replace(/\/figures\/[^/?]+/,'/figures/picture-2');const absent=await ev(`(async()=>{const r=await fetch(${JSON.stringify(missing)},{cache:'no-store'});return r.status})()`);check('omitted-region-never-served-as-image',[404,409].includes(absent));
 await ask('Prisma Control');await until("document.querySelector('.ask-thread img')?.naturalWidth>0");check('ordinary-pdf-page-two-regression',await ev("document.querySelector('.ask-thread').innerText.includes('ZX30')&&document.querySelector('.ask-thread').innerText.includes('página 2')"));
 if(trial){
  const report=JSON.parse(fs.readFileSync(trialReport,'utf8'));check('authorized-trial-preparation-partial',prepared.some(x=>x.path.endsWith(path.basename(trial))&&x.state==='Partial'&&x.count===report.figures.length));
  const stop=new Set(['que','qué','como','cómo','figura','imagen','pdf','para','del','las','los','una','con']);
  const candidates=report.figures.filter(f=>{const b=Buffer.from(f.pngBase64,'base64');return b.readUInt32BE(16)>=64&&b.readUInt32BE(20)>=64});
  const selected=candidates.find(f=>(f.caption.match(/[\p{L}\p{N}]{3,}/gu)||[]).some(t=>!stop.has(t.toLowerCase())));if(!selected)throw Error('No caption anchor for trial bitmap');
  const words=[...new Set((selected.caption.match(/[\p{L}\p{N}]{3,}/gu)||[]).filter(t=>!stop.has(t.toLowerCase())))].slice(0,4);
  await ask('En el documento '+path.basename(trial,'.pdf')+' '+words.join(' '));await until("[...document.querySelectorAll('.ask-thread img')].some(i=>i.complete&&i.naturalWidth>0)");
  const rendered=await ev("[...document.querySelectorAll('.ask-thread img')].filter(i=>i.naturalWidth>0).map(i=>i.src)");
  const expected=report.figures.map(f=>f.sha256);const hashes=[];for(const url of rendered){const r=await fetch(url);hashes.push(crypto.createHash('sha256').update(Buffer.from(await r.arrayBuffer())).digest('hex'))}check('authorized-trial-rendered-image-matches-extracted-bitmap',hashes.some(h=>expected.includes(h)));
  await openCitation();await until("!!document.querySelector('.ask-source-detail a')");const original=await ev("document.querySelector('.ask-source-detail a').href");const file=await fetch(original);check('authorized-trial-original-source-hash',file.status===200&&crypto.createHash('sha256').update(Buffer.from(await file.arrayBuffer())).digest('hex')===report.sourceSha256);
 }
 await go('/documents.html');await until("document.querySelector('#doc-files')&&!document.querySelector('#doc-files').disabled");const row="[...document.querySelectorAll('.doc-table tbody tr')].find(r=>r.innerText.includes('bitmap-mask.pdf'))";await ev(`${row}.querySelector('button').click();true`);await until(`${row}?.innerText.includes('Oculto')`);
 const denied=await ev(`(async()=>{const r=await fetch(${JSON.stringify(savedImage)},{cache:'no-store'});return r.status})()`);check('revocation-denies-saved-image',[403,409].includes(denied));
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),syntheticControls:true,authorizedTrialIncluded:!!trial,origin});
 }catch(e){await shot('failure').catch(()=>{});write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}
 finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}if(browser&&browser.exitCode===null){browser.kill();await new Promise(r=>browser.once('exit',r))}write('closed.json',{browserClosed:true})}
})();
