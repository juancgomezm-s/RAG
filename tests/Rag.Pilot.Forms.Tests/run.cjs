'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net'),crypto=require('node:crypto');
const repo=path.resolve(__dirname,'../..'),out=path.resolve(process.argv[2]),phase=process.argv[3];
if(!['before','after'].includes(phase)||fs.existsSync(out))throw Error('Fresh output and before/after required');fs.mkdirSync(out,{recursive:true});
const source=path.join(out,'empty-source');fs.mkdirSync(source);let web;
const wait=ms=>new Promise(r=>setTimeout(r,ms));
async function freePort(){for(let p=5185;p<=5193;p++)if(await new Promise(r=>{const s=net.createServer();s.once('error',()=>r(false));s.listen(p,'127.0.0.1',()=>s.close(()=>r(true)));}))return p;throw Error('No own QA port');}
(async()=>{try{
 const app=path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0');
 // C# host unchanged by the client fix. Copy only the actual source asset being tested.
 fs.copyFileSync(path.join(repo,'src/Rag.Web/wwwroot/pilot.js'),path.join(app,'wwwroot/pilot.js'));
 fs.writeFileSync(path.join(app,'wwwroot/release-info.json'),JSON.stringify({qaOnly:true,synthetic:true,base:'c8bbe92b7c3e118355920eb566628f80c2c86a2c'}));
 const provider=path.join(out,'synthetic-profile.json');fs.writeFileSync(provider,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:1',model:'pilot-synthetic-unused',modelRevision:'fixture-only-no-inference',dimensions:2,verifyModel:false}));
 const port=await freePort(),origin='http://127.0.0.1:'+port,fd=fs.openSync(path.join(out,'web.log'),'w');
 web=cp.spawn('dotnet',[path.join(app,'Rag.Web.dll'),'--state',path.join(out,'state'),'--source',source,'--library','pilot-synthetic','--manage-library','true','--provider',provider,'--port',String(port)],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 let ready=false;for(let n=0;n<200;n++){if(web.exitCode!==null)throw Error('Web exited');try{if((await fetch(origin+'/',{signal:AbortSignal.timeout(1000)})).status===200){ready=true;break;}}catch{}await wait(100);}if(!ready)throw Error('No HTTP 200');
 fs.writeFileSync(path.join(out,'preflight.json'),JSON.stringify({origin,http:200,pid:web.pid,phase,syntheticOnly:true,pilotSha256:crypto.createHash('sha256').update(fs.readFileSync(path.join(app,'wwwroot/pilot.js'))).digest('hex')}));
 await new Promise((resolve,reject)=>{const p=cp.spawn(process.execPath,[path.join(__dirname,'edge.cjs'),origin,path.join(out,'edge'),phase],{cwd:repo,windowsHide:true,stdio:'inherit'});p.once('error',reject);p.once('exit',code=>code===0?resolve():reject(Error('Edge '+code)));});
}catch(e){fs.writeFileSync(path.join(out,'failure.txt'),String(e.stack));console.error(String(e));process.exitCode=1;}finally{if(web&&web.exitCode===null&&web.signalCode===null){web.kill();await new Promise(r=>web.once('exit',r));}fs.writeFileSync(path.join(out,'closed.json'),JSON.stringify({pid:web?.pid,closed:!web||web.exitCode!==null||web.signalCode!==null}));}})();
