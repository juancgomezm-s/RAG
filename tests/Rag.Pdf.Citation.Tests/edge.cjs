'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,fixtures,source]=process.argv.slice(2);
const crypto=require("node:crypto");const manifest=JSON.parse(fs.readFileSync(path.join(fixtures,"manifest.json"),"utf8"));
if(path.dirname(fixtures)!==path.dirname(source)||path.basename(source)!=="input")throw Error("Own sibling fixture/input directories required");
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},120000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(marker.qaOnly!==true||marker.synthetic!==true)throw Error('Synthetic QA marker required');
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await cdp('Page.navigate',{url:origin+'/index.html#consulta'});
 await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&typeof state!=='undefined'&&!!state.workspace");

 const post=async(route,body)=>ev(`(async()=>{const r=await fetch(${JSON.stringify(route)},{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(${JSON.stringify(body)})});const value=await r.json();if(!r.ok)throw Error(JSON.stringify(value));return value})()`);
 const read=async route=>{const r=await fetch(origin+route,{cache:'no-store'}),bytes=Buffer.from(await r.arrayBuffer());return {status:r.status,contentType:r.headers.get('content-type'),etag:r.headers.get('etag'),sha256:crypto.createHash('sha256').update(bytes).digest('hex'),text:r.headers.get('content-type')?.includes('json')?bytes.toString('utf8'):null};};
 const reload=async()=>{await ev("document.querySelector('#reload').click();true");await until("!document.querySelector('#reload').disabled");};
 const query=async()=>{
  await ev("document.querySelector('#mode').value='lexical';document.querySelector('#query').value='Prisma Control';document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#submit').click();true");
  await until("!!document.querySelector('#results img')&&!document.querySelector('#submit').disabled");await ev("document.querySelector('#results img').scrollIntoView();true");
  await until("document.querySelector('#results img').complete&&document.querySelector('#results img').naturalWidth>0");
 };
 const pixels=()=>ev("(()=>{const img=document.querySelector('#results img');const c=document.createElement('canvas');c.width=img.naturalWidth;c.height=img.naturalHeight;c.getContext('2d').drawImage(img,0,0);return [...c.getContext('2d').getImageData(30,30,1,1).data].slice(0,3)})()");
 const capture=async(expected)=>{
  const result=await post('/api/search',{query:'Prisma Control',mode:'lexical'}),c=result.sourcePage?.citation??result.citations.find(c=>c.page===expected.page);
  check(expected.version+'-source-page',!!c&&c.page===expected.page&&result.sourcePage.figures.length===1);
  const route='/api/evidence/'+c.resultId+'/'+c.id;
  const citation=await(await fetch(origin+route)).json(),figures=await(await fetch(origin+route+'/figures?query=Prisma%20Control')).json();
  const image=result.sourcePage.figures[0].imageUrl;
  check(expected.version+'-canonical-version-and-original-hash',citation.page===expected.page&&citation.sourceSha256===expected.sha256&&citation.snapshotId.length===64);
  const original=await read(route+'/pdf'),png=await read(image);
  check(expected.version+'-original-bytes-and-etag',original.status===200&&original.sha256===expected.sha256&&original.etag.includes(expected.sha256));
  check(expected.version+'-png-matches-cited-occurrence',png.status===200&&png.sha256===result.sourcePage.figures[0].figureSha256&&result.sourcePage.figures[0].page===expected.page&&result.sourcePage.figures[0].sourceSha256===expected.sha256&&figures.figures.some(f=>f.figureSha256===png.sha256));
  const rendered=await pixels();write(expected.version+'-pixels.json',{expected:expected.rgb,rendered});check(expected.version+'-browser-pixels',rendered.every((v,i)=>Math.abs(v-expected.rgb[i])<=2));
  check(expected.version+'-literal-field-and-page',await ev(`document.querySelector('#results').innerText.includes(${JSON.stringify(expected.code)})&&document.querySelector('#results').innerText.includes('página original ${expected.page}')&&!document.querySelector('#results iframe,#results object,#results embed')`));
  const label='Ver cita de la página '+expected.page;await clickText('#results button',label);await until(`document.querySelector('#evidence-body').innerText.includes(${JSON.stringify(expected.code)})`);
  check(expected.version+'-opens-citation-in-UI',await ev(`document.querySelector('#evidence-body').innerText.includes(${JSON.stringify(expected.code)})&&document.querySelector('#evidence-body').innerText.includes('Página ${expected.page}')`));
  await shot(expected.version+'-figure-and-citation');
  const saved={route,wrapper:'/evidence/'+c.resultId+'/'+c.id+'/pdf?query=Prisma%20Control',image,original:route+'/pdf',sourceSha256:citation.sourceSha256,version:citation.snapshotId,page:citation.page,figureSha256:png.sha256};write(expected.version+'-saved.json',saved);return saved;
 };
 const first=await post('/api/library/sync',{maxDocuments:1,prepareProductCards:true});check('v1-published-via-real-library-route',first.outcome==='Published');await reload();await query();const saved=await capture(manifest[0]);
 // Reopen the URL that a user can save, before replacement: the image is red and page is physical 2.
 await cdp('Page.navigate',{url:origin+saved.wrapper});await until("document.querySelector('figure img')?.complete&&document.querySelector('figure img').naturalWidth>0");
 check('saved-page-before-change-has-exact-version',await ev(`document.body.innerText.includes(${JSON.stringify(saved.version)})&&document.body.innerText.includes('página 2')`));await shot('saved-v1-before-replacement');
 fs.copyFileSync(path.join(fixtures,'v2.pdf'),path.join(source,'catalogo.pdf'));
 await cdp('Page.navigate',{url:origin+'/index.html#consulta'});await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");
 const second=await post('/api/library/sync',{maxDocuments:1,prepareProductCards:true});check('v2-published-same-logical-document',second.outcome==='Published'&&second.library.publishedDocuments===1&&second.library.publishedId!==first.library.publishedId);
 await reload();await query();const fresh=await capture(manifest[1]);
 check('revision-page-and-figure-not-mixed',saved.page===2&&fresh.page===3&&saved.version!==fresh.version&&saved.figureSha256!==fresh.figureSha256&&saved.sourceSha256!==fresh.sourceSha256);
 // Contract: a superseded publication with changed content is not historical read access.
 for(const [label,route] of [['citation',saved.route],['wrapper',saved.wrapper],['original',saved.original],['image',saved.image],['figures',saved.route+'/figures?query=Prisma%20Control']]){
  const response=await read(route);write('superseded-'+label+'.json',response);
  check('superseded-'+label+'-explicit-no-substitution',response.status===409&&response.text?.includes('publicación anterior')&&!response.text.includes(fresh.version)&&!response.text.includes('ZX45'));
 }
 await cdp('Page.navigate',{url:origin+saved.wrapper});await until("document.body.innerText.includes('publicación anterior')");
 check('saved-link-displays-policy-error-in-Edge',await ev("!document.querySelector('img,object,embed,iframe')&&document.body.innerText.includes('sin un original equivalente verificable')"));await shot('saved-v1-policy-error');
 // Revoke via the existing scoped maintenance action. Each direct evidence request rechecks access.
 await cdp('Page.navigate',{url:origin+'/index.html#consulta'});await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");
 const overview=await(await fetch(origin+'/api/workspace')).json(),doc=overview.management.documents.find(d=>d.document.path==='catalogo.pdf');
 const revoked=await post('/api/library/access',{publicationId:overview.library.publishedId,resourceId:doc.document.resourceId,expectedAllowed:true,allowed:false});check('access-revoked-real-maintenance-route',revoked.accessibleDocuments===0);
 for(const [label,route] of [['citation',fresh.route],['wrapper',fresh.wrapper],['original',fresh.original],['image',fresh.image],['figures',fresh.route+'/figures?query=Prisma%20Control']]){
  const response=await read(route);write('revoked-'+label+'.json',response);check('revoked-'+label+'-closed',response.status===409&&!!response.text?.includes('Cita ajena')&&!response.text.includes('ZX45')&&response.contentType.includes('json'));
 }
 const denied=await post('/api/search',{query:'Prisma Control',mode:'lexical'});check('revoked-search-has-no-citation-or-image',denied.citations.length===0&&!(denied.sourcePage?.figures?.length));
 await cdp('Page.navigate',{url:origin+fresh.wrapper});await until("document.body.innerText.includes('Cita ajena')");check('revoked-saved-page-explicit-in-Edge',await ev("!document.querySelector('img,object,embed,iframe')&&!document.body.innerText.includes('ZX45')"));await shot('revoked-explicit-error');

 // Retirement is a separate eligibility policy, not the read-access flag.
 await cdp('Page.navigate',{url:origin+'/index.html#consulta'});await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");
 await post('/api/library/access',{publicationId:overview.library.publishedId,resourceId:doc.document.resourceId,expectedAllowed:false,allowed:true});
 check('regrant-restores-only-current-original',(await read(fresh.original)).status===200&&(await read(saved.original)).status===409);
 const maintain=async change=>{const preview=await post('/api/library/maintenance/preview',{change});return post('/api/library/maintenance/apply',{change,previewId:preview.id});};
 await maintain({action:'Register',expectedRevision:0,operationId:crypto.randomUUID(),title:'Catalogo sintetico'});
 await maintain({action:'Retire',expectedRevision:1,operationId:crypto.randomUUID(),resourceId:doc.document.resourceId});
 for(const [label,route] of [['original',fresh.original],['image',fresh.image],['wrapper',fresh.wrapper]])check('retired-'+label+'-not-substituted',(await read(route)).status===409);
 const retired=await post('/api/search',{query:'Prisma Control',mode:'lexical'});check('retired-search-no-evidence',retired.citations.length===0&&!(retired.sourcePage?.figures?.length));
 await cdp('Page.navigate',{url:origin+fresh.wrapper});await until("document.body.innerText.includes('Cita ajena')");check('retired-bookmark-explicit-in-Edge',await ev("!document.querySelector('img,object,embed,iframe')"));await shot('retired-explicit-error');
 check('no-script-exceptions',errors.length===0);write('network-paths.json',requests);write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),origin,base:'1a6adc6a39025affe3111844622806ff08ab32ce',entry:'Actual Rag.Web Program, library sync/access endpoints, normal Consulta and saved citation URL',policy:'Changed prior publication: explicit 409, no historical substitution',syntheticOnly:true});console.log(JSON.stringify({passed:checks.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{text:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
