'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const repo=path.resolve(__dirname,'../..'),out=path.resolve(process.argv[2]),phase=process.argv[3];
if(fs.existsSync(out))throw Error('Use a new directory');
fs.mkdirSync(out,{recursive:true});
const serverRoot=path.join(out,'server'),fd=fs.openSync(path.join(out,'server.log'),'w');
const server=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Points.Query.Tests/Release/net10.0/Rag.IntegrationTests.dll'),serverRoot,'serve',path.join(repo,'src/Rag.Web/wwwroot'),path.resolve(process.argv[3])],{cwd:repo,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);
const wait=ms=>new Promise(r=>setTimeout(r,ms));
(async()=>{try{
 let origin;for(let n=0;n<200;n++){
  if(server.exitCode!==null)throw Error('Own synthetic host exited');
  const f=path.join(serverRoot,'origin.txt');if(fs.existsSync(f)){origin=fs.readFileSync(f,'utf8').trim();try{if((await fetch(origin+'/',{signal:AbortSignal.timeout(2000)})).status===200)break;}catch{}}
  origin=null;await wait(100);
 }
 if(!origin)throw Error('No HTTP 200 preflight');
 fs.writeFileSync(path.join(out,'preflight.json'),JSON.stringify({origin,status:200,synthetic:true,phase}));
 const found=JSON.parse(fs.readFileSync(path.join(serverRoot,'manual-result.json'),'utf8'));const cite=found.citations[0];const fr=await fetch(origin+'/api/evidence/'+cite.resultId+'/'+cite.id+'/figures?query=Manual%20de%20criterios%20de%20fidelizacion');fs.writeFileSync(path.join(out,'figures-http.txt'),fr.status+' '+await fr.text());
 await new Promise((resolve,reject)=>{const edge=cp.spawn(process.execPath,[path.join(__dirname,'manual-smoke.cjs'),origin,path.join(out,'edge'),phase],{cwd:repo,windowsHide:true,stdio:'inherit'});edge.on('exit',code=>code===0?resolve():reject(Error('Edge '+code)));edge.on('error',reject);});
}catch(e){fs.writeFileSync(path.join(out,'failure.txt'),String(e.stack));console.error(String(e));process.exitCode=1;}
finally{if(server.exitCode===null){server.kill();await new Promise(r=>server.once('exit',r));}fs.writeFileSync(path.join(out,'closed.json'),JSON.stringify({pid:server.pid,closed:true}));}})();
