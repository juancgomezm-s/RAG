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
 const baseline=process.argv[4]==='before';
 const marker=await(await fetch(origin+'/release-info.json')).json();if(marker.qaOnly!==true||marker.synthetic!==true)throw Error('Synthetic QA marker required');
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await cdp('Page.navigate',{url:origin+'/#consulta'});await until("!!document.querySelector('#query')&&!document.querySelector('#reload').disabled&&typeof state!=='undefined'&&!!state.workspace");
 const question='¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?';
 const submit=async()=>ev(`document.querySelector('#query').value=${JSON.stringify(question)};document.querySelector('#query').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#submit').click();true`);
 const scenario=async name=>{const r=await fetch(origin+'/qa/scenario/'+name,{method:'POST',headers:{Origin:origin}});if(!r.ok)throw Error('QA setup failed');};
 const disposition=expected=>until(`document.querySelector('.points-answer')?.dataset.disposition===${JSON.stringify(expected)}&&!document.querySelector('#submit').disabled`);
 await scenario('ready');await submit();await disposition('Available');await clickText('#results button','Ver cita de saldo');
 check('initial-success-has-source-citation',await ev("document.querySelector('#evidence-body').innerText.includes('example.points')"));
 for(const [mode,status,description] of [['down-points','SourceUnavailable','Fuente no disponible'],['incomplete-record','IncompleteSource','Fuente incompleta']]){
  await scenario(mode);await submit();await disposition(status);
  if(baseline){
   check('reproduced-hidden-failure-'+mode,await ev(`!document.querySelector('#results').innerText.includes(${JSON.stringify(description)})&&document.querySelector('#evidence-body').innerText.startsWith('Abre una cita')`));
  }else{
   check('visible-failure-'+mode,await ev(`document.querySelector('#results').innerText.includes(${JSON.stringify(description)})`));
   check('no-invitation-to-nonexistent-citation-'+mode,await ev("document.querySelector('#evidence-body').innerText.includes('No hay citas')&&!document.querySelector('.points-citation')"));
   check('no-previous-figures-or-zero-'+mode,await ev("!document.querySelector('#results').innerText.includes('1,300')&&!document.querySelector('#results').innerText.includes('P102')&&!document.querySelector('#results').innerText.includes('Saldo documentado: 0')&&!document.querySelector('#evidence-body').innerText.includes('M01')"));
  }
  await shot(mode);
 }
 await scenario('ready');await submit();await disposition('Available');await clickText('#results button','Ver cita de último pedido');
 check('later-success-replaces-failure-and-opens-correct-citation',await ev("document.querySelector('.points-balance').innerText.includes('1,300')&&document.querySelector('#results').innerText.includes('P102')&&document.querySelector('#evidence-body').innerText.includes('order_id: P102')&&!document.querySelector('#evidence-body').innerText.includes('M01')"));
 await shot('recovered');check('no-script-exceptions',errors.length===0);
 write('result.json',{passed:checks.length,reproducedBeforeFix:baseline,browser:await cdp('Browser.getVersion'),entry:'normal Consulta, existing name reader, synthetic HTTP transport'});console.log(JSON.stringify({passed:checks.length,before:baseline}));
}catch(e){write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
