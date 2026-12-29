'use strict';
// Actual installed Edge, default IWA policy: no auth-server-allowlist, token or credentials override.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out]=process.argv.slice(2);if(!/^http:\/\/localhost:\d+$/.test(origin)||['5078','5079','5080'].includes(new URL(origin).port))throw Error('isolated localhost only');
fs.mkdirSync(out,{recursive:true});const profile=path.join(out,'edge-profile');const wait=ms=>new Promise(r=>setTimeout(r,ms));
let child,ws,id=0;const pending=new Map(),checks=[],statuses=[];
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const send=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error('CDP timeout'));},10000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject});ws.send(JSON.stringify({id:n,method,params}));});
const ev=async expression=>{const r=await send('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});if(r.exceptionDetails)throw Error('page evaluation failed');return r.result.value;};
(async()=>{try{
 let sid='';for await(const chunk of process.stdin)sid+=chunk;
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 child=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(profile,'DevToolsActivePort');for(let i=0;i<100&&!fs.existsSync(active);i++)await wait(100);
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(x=>x.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Network.responseReceived'&&m.params.response.url.startsWith(origin))statuses.push({path:new URL(m.params.response.url).pathname,status:m.params.response.status});};
 await send('Page.enable');await send('Network.enable');await send('Runtime.enable');await send('Page.navigate',{url:origin+'/ask.html'});
 let loaded=false;for(let i=0;i<120;i++){loaded=await ev("!!document.querySelector('#product-rail nav a')");if(loaded)break;await wait(100);}
 check('normal-Edge-Preguntar-loaded-without-credential-entry',loaded);
 check('Windows-SID-identical',await ev(`fetch('/api/identity').then(async r=>r.ok&&(await r.json()).sid===${JSON.stringify(sid)})`));sid='';
 check('admin-destinations',await ev("[...document.querySelectorAll('#product-rail nav a')].map(a=>a.textContent.trim()).join()==='Preguntar,Documentos,Memoria del equipo,Administración'"));
 const shot=await send('Page.captureScreenshot',{format:'png'});fs.writeFileSync(path.join(out,'Preguntar.png'),Buffer.from(shot.data,'base64'));
 write('result.json',{passed:checks.length,browserVersion:(await send('Browser.getVersion')).product,authAllowlistFlag:false,credentialEntry:false,defaultPolicyUnchanged:true,statuses});
}catch(e){write('failure.json',{message:e.message,statuses});process.exitCode=1;}finally{if(ws){try{await send('Browser.close');}catch{}ws.close();}if(child&&!child.killed){try{child.kill();}catch{}}write('closed.json',{closeRequested:true});}})();
