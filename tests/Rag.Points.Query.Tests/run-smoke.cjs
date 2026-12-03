'use strict';
// Reproducible local engineering run. Own child processes only; never the user's 5079/5197.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net');
const repo=path.resolve(__dirname,'../..'),out=path.resolve(process.argv[2]);
if(fs.existsSync(out))throw Error('Choose a new evidence directory');fs.mkdirSync(out,{recursive:true});
const records=[];let child;
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const run=(file,args,options={})=>new Promise((resolve,reject)=>{const p=cp.spawn(file,args,{cwd:repo,windowsHide:true,...options});p.on('error',reject);p.on('exit',code=>code===0?resolve():reject(Error(file+' exit '+code)));});
async function stop(){if(!child)return;const p=child;if(p.exitCode===null){p.kill();await new Promise(r=>p.once('exit',r));}records.push({pid:p.pid,stopped:true,exitCode:p.exitCode});child=null;fs.writeFileSync(path.join(out,'processes.json'),JSON.stringify(records,null,2));}
async function serve(args,originFile,knownOrigin){
 const fd=fs.openSync(path.join(out,'host-'+records.length+'.log'),'w');
 child=cp.spawn('dotnet',args,{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
 let origin;for(let i=0;i<300;i++){if(child.exitCode!==null)throw Error('QA server exited: '+child.exitCode);origin=knownOrigin||(fs.existsSync(originFile)?fs.readFileSync(originFile,'utf8').trim():null);if(origin){try{const r=await fetch(origin+'/');if(r.status===200){fs.appendFileSync(path.join(out,'http-preflight.txt'),origin+' GET / 200\n');return origin;}}catch{}}await wait(100);}throw Error('No HTTP 200 from QA server');
}
async function freePort(){for(let port=5185;port<=5193;port++){if(await new Promise(r=>{const s=net.createServer();s.once('error',()=>r(false));s.listen(port,'127.0.0.1',()=>s.close(()=>r(true)));}))return port;}throw Error('No dedicated fixture QA port available');}
(async()=>{try{
 const baseline=path.join(out,'baseline-wwwroot');fs.cpSync(path.join(repo,'src/Rag.Web/wwwroot'),baseline,{recursive:true});
 for(const f of ['app.js','index.html'])fs.writeFileSync(path.join(baseline,f),cp.execFileSync('git',['show','4ee735b021081fffbcfb0dbbd2474498ff39768c:src/Rag.Web/wwwroot/'+f],{cwd:repo}));
 fs.rmSync(path.join(baseline,'points-query.js'));
 const dll=path.join(repo,'artifacts/bin/Rag.Points.Query.Tests/Release/net10.0/Rag.IntegrationTests.dll');
 for(const [name,assets,script] of [['baseline',baseline,'baseline-smoke.cjs'],['candidate',path.join(repo,'src/Rag.Web/wwwroot'),'edge-smoke.cjs']]){
  const server=path.join(out,name+'-server');const origin=await serve([dll,server,'serve',assets],path.join(server,'origin.txt'));
  await run(process.execPath,[path.join(__dirname,script),origin,path.join(out,name+'-edge')],{stdio:'inherit'});await stop();
 }
 const app=path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll');
 for(const mode of ['points','missing']){
  const port=await freePort(),args=[app,'--state',path.join(out,'program-'+mode), '--port',String(port)];
  await run('dotnet',[dll,path.join(out,'program-'+mode),'init'],{stdio:'inherit'});
  if(mode==='points')args.push('--remote-database-fixture','points');
  const origin=await serve(args,null,'http://127.0.0.1:'+port);
  await run(process.execPath,[path.join(__dirname,'program-smoke.cjs'),origin,path.join(out,'program-'+mode+'-edge'),mode],{stdio:'inherit'});await stop();
 }
 fs.writeFileSync(path.join(out,'result.json'),JSON.stringify({passed:true,base:'4ee735b021081fffbcfb0dbbd2474498ff39768c',synthetic:true,physicalPhone:false},null,2));
}catch(e){fs.writeFileSync(path.join(out,'failure.txt'),String(e.stack));console.error(e);process.exitCode=1;}finally{await stop();}})();
