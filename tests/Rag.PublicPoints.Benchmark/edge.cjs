'use strict';
// Product Consulta and reader; backend accepts raw sealed inputs only. Oracle stays in this test process.
const fs=require('fs'),path=require('path'),cp=require('child_process'),crypto=require('crypto');
const repo=process.cwd(),frozen=path.resolve(process.argv[2]),out=path.resolve(process.argv[3]);if(fs.existsSync(out))throw Error('Fresh output required');fs.mkdirSync(out,{recursive:true});
const seal=JSON.parse(fs.readFileSync(path.join(frozen,'seal.json'))),referenceBytes=fs.readFileSync(path.join(frozen,'expected.json'));
if(crypto.createHash('sha256').update(referenceBytes).digest('hex')!==seal.referenceSha256)throw Error('Frozen reference changed');
const expected=JSON.parse(referenceBytes).cases,checks=[],requests=[],errors=[],pending=new Map();let host,browser,ws,id=0;
const wait=ms=>new Promise(r=>setTimeout(r,ms)),write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' deadline'))},15000);pending.set(n,{resolve:r=>{clearTimeout(t);resolve(r)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.text);return r.result.value};
const until=async expression=>{for(let n=0;n<250;n++){if(await ev(expression))return;await wait(100)}throw Error('UI deadline '+expression)};
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
async function closeProfile(){const f=path.join(out,'edge-profile','DevToolsActivePort');if(!fs.existsSync(f))return;const v=fs.readFileSync(f,'utf8').trim().split(/\r?\n/);if(!/^\d+$/.test(v[0])||!/^\/devtools\/browser\/[a-f0-9-]+$/.test(v[1]))throw Error('Own browser endpoint');const x=new WebSocket('ws://127.0.0.1:'+v[0]+v[1]);await new Promise((resolve,reject)=>{const t=setTimeout(()=>reject(Error('Close browser deadline')),5000);x.onopen=()=>x.send(JSON.stringify({id:1,method:'Browser.close'}));x.onclose=x.onerror=()=>{clearTimeout(t);resolve()}})}
(async()=>{try{
 const inputOnly=path.join(out,'input-only');fs.mkdirSync(inputOnly);
 for(const file of ['seal.json','input.json','last-order.p','schema.df',...seal.sources.map(s=>s.file)]){if(!/^[a-zA-Z0-9.-]+$/.test(file))throw Error('Local sealed file name');fs.copyFileSync(path.join(frozen,file),path.join(inputOnly,file))}
 check('server-folder-has-no-expected-answer',!fs.existsSync(path.join(inputOnly,'expected.json')));
 const state=path.join(out,'host'),log=fs.openSync(path.join(out,'host.log'),'w');host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.PublicPoints.Benchmark/Release/net10.0/Rag.IntegrationTests.dll'),'serve',inputOnly,state],{cwd:repo,windowsHide:true,stdio:['ignore',log,log]});fs.closeSync(log);
 const originFile=path.join(state,'origin.txt');let origin;for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');if(fs.existsSync(originFile)){origin=fs.readFileSync(originFile,'utf8').trim();break}await wait(100)}
 if(!origin||!/http:\/\/127\.0\.0\.1:\d+$/.test(origin)||[5078,5079,5197,11434].includes(+new URL(origin).port))throw Error('Isolated loopback required');
 check('HTTP-synthetic-marker',(await(await fetch(origin+'/release-info.json')).json()).publicBenchmark===true);
 browser=cp.spawn(path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe'),['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+path.join(out,'edge-profile'),'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(out,'edge-profile','DevToolsActivePort');for(let n=0;n<150&&!fs.existsSync(active);n++)await wait(100);const port=fs.readFileSync(active,'utf8').split('\n')[0];const tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(['http:','https:'].includes(u.protocol))requests.push({origin:u.origin,path:u.pathname})}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text)};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});await cdp('Page.navigate',{url:origin+'/#consulta'});
 await until("document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&state.workspace");
 const rendered=[];
 for(const row of expected){
  const question=`¿Cuántos puntos tiene ${row.name}, cómo los consiguió y cuál fue su último pedido?`;
  await ev(`document.querySelector('#query').value=${JSON.stringify(question)};document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#submit').click();true`);
  await until("['Available','Partial'].includes(document.querySelector('.points-answer')?.dataset.disposition)&&!document.querySelector('#submit').disabled");
  const amount=await ev("document.querySelector('.points-balance').innerText"),text=await ev("document.querySelector('#results').innerText");
  check(row.id+'-exact-visible-points',amount.endsWith(': '+row.points.toLocaleString('es-MX')+' puntos.'));
  check(row.id+'-exact-visible-last',row.last?text.includes(String(row.last.id))&&text.includes(row.last.date):!text.includes('6055'));
  await ev("[...document.querySelectorAll('#results button')].find(b=>b.textContent==='Ver cita de saldo').click();true");
  check(row.id+'-original-row-citation',await ev("document.querySelector('#evidence-body').innerText.includes('example.points')&&document.querySelector('#evidence-body').innerText.includes('public-doc-')"));
  rendered.push({question,points:amount,text});
  if(row.id==='E102')fs.writeFileSync(path.join(out,'money-case.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
 await ev("document.querySelector('#query').value='¿Cuántos puntos tiene Persona Ausente?';document.querySelector('#submit').click();true");
 await until("document.querySelector('.points-answer')?.dataset.disposition==='NotFound'&&!document.querySelector('#submit').disabled");
 check('not-found-no-old-data-or-citation',await ev("!document.querySelector('.points-balance')&&!document.querySelector('.points-citation')&&!document.querySelector('#evidence-body').innerText.includes('public-doc-')"));
 check('no-inference-or-external-network',requests.every(r=>r.origin===origin&&!['/api/search','/api/chat','/api/answer','/api/embed','/v1/chat/completions'].includes(r.path)));
 check('no-script-errors',errors.length===0);write('rendered.json',rendered);write('result.json',{passed:checks.length,cases:expected.length,origin,entry:'/#consulta',browser:await cdp('Browser.getVersion'),source:'Raw-input producer and real Points reader/UI; controlled HTTP transport',officialOdooRuntime:false,expectedNeverReadByServer:true,acceptsF2:false});
 }catch(e){write('failure.json',{error:String(e.stack),errors});if(ws)try{write('failure-dom.json',await ev('document.body.innerText'))}catch{}process.exitCode=1}
 finally{let closed=true;try{await closeProfile()}catch{closed=false;process.exitCode=1}ws?.close();await stop(browser);await stop(host);write('closed.json',{closed,browserEndpointClosed:closed,ownHostStopped:true})}
})();
