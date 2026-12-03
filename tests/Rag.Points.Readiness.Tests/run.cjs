"use strict";
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net');
const repo=path.resolve(__dirname,'../..'),out=path.resolve(process.argv[2]);
if(fs.existsSync(out))throw Error('Fresh evidence directory required');fs.mkdirSync(out,{recursive:true});
const wait=ms=>new Promise(r=>setTimeout(r,ms));
async function port(){for(let p=5185;p<=5193;p++)if(await new Promise(r=>{const s=net.createServer();s.once('error',()=>r(false));s.listen(p,'127.0.0.1',()=>s.close(()=>r(true)));}))return p;throw Error('No QA port');}
(async()=>{const closed=[];try{for(const mode of ['synthetic','unknown','disabled']){
 const dir=path.join(out,mode);fs.mkdirSync(dir);const p=await port(),fd=fs.openSync(path.join(dir,'host.log'),'w');
 const host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Points.Readiness.Tests/Release/net10.0/Rag.IntegrationTests.dll'),dir,'serve',path.join(repo,'src/Rag.Web/wwwroot'),String(p),mode],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 try{let ready=false;for(let n=0;n<250;n++){if(host.exitCode!==null)throw Error('Host exited');if(fs.existsSync(path.join(dir,'server.json'))){ready=true;break;}await wait(100);}if(!ready)throw Error('Host readiness timeout');
 const origin='http://127.0.0.1:'+p;if((await fetch(origin+'/admin.html')).status!==200)throw Error('No HTTP 200');
 await new Promise((r,j)=>{const e=cp.spawn(process.execPath,[path.join(__dirname,'edge.cjs'),origin,path.join(dir,'edge'),mode],{windowsHide:true,stdio:'inherit'});e.once('error',j);e.once('exit',code=>code===0?r():j(Error('Edge '+code)));});
 }finally{if(host.exitCode===null&&host.signalCode===null){host.kill();await new Promise(r=>host.once('exit',r));}closed.push({mode,pid:host.pid,closed:host.exitCode!==null||host.signalCode!==null});}
 }}catch(e){fs.writeFileSync(path.join(out,'failure.txt'),String(e.stack));console.error(String(e));process.exitCode=1;}finally{fs.writeFileSync(path.join(out,'closed.json'),JSON.stringify(closed));}})();
