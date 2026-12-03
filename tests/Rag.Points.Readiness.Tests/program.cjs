"use strict";
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net');
const repo=path.resolve(__dirname,'../..'),out=path.resolve(process.argv[2]);if(fs.existsSync(out))throw Error('New evidence required');fs.mkdirSync(out,{recursive:true});
const wait=ms=>new Promise(r=>setTimeout(r,ms));
async function port(){for(let p=5185;p<=5193;p++)if(await new Promise(r=>{const s=net.createServer();s.once('error',()=>r(false));s.listen(p,'127.0.0.1',()=>s.close(()=>r(true)));}))return p;throw Error('No QA port');}
(async()=>{let web;const closed=[];try{for(const mode of ['program-disabled','program-fixture']){
 const dir=path.join(out,mode);fs.mkdirSync(dir);const source=path.join(dir,'empty-source');fs.mkdirSync(source);
 const app=path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0');fs.writeFileSync(path.join(app,'wwwroot/release-info.json'),JSON.stringify({qaOnly:true,synthetic:true}));
 const provider=path.join(dir,'unused-provider.json');fs.writeFileSync(provider,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:1',model:'unused-synthetic',modelRevision:'no-inference',dimensions:2,verifyModel:false}));
 const p=await port(),origin='http://127.0.0.1:'+p,fd=fs.openSync(path.join(dir,'web.log'),'w');
 if(mode==='program-fixture'){const init=cp.spawnSync('dotnet',[path.join(repo,'artifacts/bin/Rag.Points.Readiness.Tests/Release/net10.0/Rag.IntegrationTests.dll'),path.join(dir,'state'),'init'],{windowsHide:true});if(init.status!==0)throw Error('Synthetic state initialization');}
 const args=mode==='program-fixture'?['--remote-database-fixture','points']:['--source',source,'--library','synthetic-readiness','--manage-library','true','--provider',provider];
 web=cp.spawn('dotnet',[path.join(app,'Rag.Web.dll'),'--state',path.join(dir,'state'),'--port',String(p),...args],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 try{let ready=false;for(let i=0;i<200;i++){if(web.exitCode!==null)throw Error('Program exited');try{if((await fetch(origin+'/admin.html',{signal:AbortSignal.timeout(1000)})).status===200){ready=true;break;}}catch{}await wait(100);}if(!ready)throw Error('No HTTP 200');
 await new Promise((r,j)=>{const e=cp.spawn(process.execPath,[path.join(__dirname,'edge.cjs'),origin,path.join(dir,'edge'),mode],{windowsHide:true,stdio:'inherit'});e.once('error',j);e.once('exit',code=>code===0?r():j(Error('Edge '+code)));});
 }finally{if(web.exitCode===null&&web.signalCode===null){web.kill();await new Promise(r=>web.once('exit',r));}closed.push({mode,pid:web.pid,closed:true,origin});web=null;}
 }}catch(e){fs.writeFileSync(path.join(out,'failure.txt'),String(e.stack));console.error(String(e));process.exitCode=1;}finally{if(web&&web.exitCode===null)web.kill();fs.writeFileSync(path.join(out,'closed.json'),JSON.stringify(closed));}})();
