'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},15000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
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
 await cdp('Page.navigate',{url:origin+'/#consulta'});
 await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");

 await ev("document.querySelector('#mode').value='lexical';document.querySelector('#query').value='Manual de criterios de fidelizacion';document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#submit').click();true");
 await until("!!document.querySelector('#results article')");write('debug.json',{html:await ev("document.querySelector('#results').innerHTML"),render:await ev("typeof window.renderPdfFigures")});
 await until("!!document.querySelector('#results img')");await ev("document.querySelector('#results img').scrollIntoView();true");
 await until("[...document.querySelectorAll('#results img')].some(i=>i.complete&&i.naturalWidth>=100)&&!document.querySelector('#submit').disabled");
 check('manual-not-intercepted-by-personal-dispatch',await ev("!window.pointsQuery.matches('Manual de criterios de fidelizacion')&&!document.querySelector('.points-answer')"));
 check('actual-docling-figure-rendered',await ev("[...document.querySelectorAll('#results img')].some(i=>i.complete&&i.naturalWidth===128&&i.naturalHeight===128)"));
 check('no-embedded-pdf',await ev("!document.querySelector('#results iframe,#results embed,#results object')"));
 write('rendered.html',{text:await ev("document.querySelector('#results').innerText"),buttons:await ev("[...document.querySelectorAll('#results button,#results a')].map(x=>({text:x.textContent,href:x.getAttribute('href')}))")});
 const result=await ev("fetch('/api/search',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({query:'Manual de criterios de fidelizacion',mode:'lexical',resultId:null})}).then(r=>r.json())");
 check('documentary-source-page-one',result.citations.some(c=>c.page===1&&c.sourceSha256));
 const c=result.citations[0];const citation=await(await fetch(origin+'/api/evidence/'+c.resultId+'/'+c.id)).json();
 check('literal-citation-text',citation.page===1&&citation.text.includes('criterios de fidelizacion'));
 // Open the visible citation control used by the UI.
 await ev("[...document.querySelectorAll('#results button')].find(b=>/Ver (?:cita|evidencia)/i.test(b.textContent))?.click();true");
 await until("document.querySelector('#evidence-body').innerText.includes('criterios')");
 check('citation-opened-in-ui',await ev("document.querySelector('#evidence-body').innerText.includes('criterios')"));
 await shot('manual-figure-and-citation');
 check('no-script-errors',errors.length===0);write('network-paths.json',requests);write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),source:'own PDF extracted using installed Docling; deterministic fixture embeddings, lexical retrieval',entry:'normal Consulta and citation UI'});console.log(JSON.stringify({passed:checks.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{text:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
