'use strict';
const fs=require('fs'),path=require('path'),cp=require('child_process');
const repo=path.resolve(__dirname,'../..'),out=path.resolve(process.argv[2]||'artifacts/manifest-retention-new');if(process.platform!=='win32'||!out.startsWith(path.join(repo,'artifacts')+path.sep)||fs.existsSync(out))throw Error('Windows and fresh output under repository artifacts required');fs.mkdirSync(out,{recursive:true});
const env=Object.fromEntries(['SystemRoot','WINDIR','PATH','TEMP','TMP','USERPROFILE','LOCALAPPDATA','APPDATA','ProgramFiles','ProgramFiles(x86)'].filter(k=>process.env[k]).map(k=>[k,process.env[k]]));
let host,collector;const stats=[],owned=[];const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2)),wait=ms=>new Promise(r=>setTimeout(r,ms));
async function phase(name,after=0){const start=Date.now();while(Date.now()-start<90000){const v=stats.slice(after).find(s=>s.phase===name);if(v)return v;if(host.exitCode!==null)throw Error('Own probe exited before '+name);await wait(100)}throw Error('Phase timed out '+name)}
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
async function dump(name){host.stdin.write('stats\n');const s=await phase('frozen',stats.length);if(s.PrivateMemorySize64>256*1024**2||s.freeMiB<2560)throw Error('No headroom for diagnostic dump');
 const fd=fs.openSync(path.join(out,name+'.log'),'w');collector=cp.spawn(path.join(process.env.USERPROFILE,'.dotnet/tools/dotnet-dump.exe'),['collect','--process-id',String(host.pid),'--type','Full','--output',path.join(out,name+'.dmp')],{cwd:repo,env,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push(collector.pid);
 const result=await new Promise((resolve,reject)=>{const timer=setTimeout(()=>reject(Error('Collector timeout')),30000);collector.once('error',e=>{clearTimeout(timer);reject(e)});collector.once('exit',code=>{clearTimeout(timer);resolve(code)})});if(result!==0)throw Error('Collector failed '+result);collector=null;
}
(async()=>{try{
 host=cp.spawn('dotnet',[path.join(repo,'artifacts/bin/Rag.Manifest.Retention.Tests/Release/net10.0/Rag.IntegrationTests.dll'),path.join(out,'work')],{cwd:repo,env,windowsHide:true,stdio:['pipe','pipe','pipe']});owned.push(host.pid);let buffer='';
 host.stdout.on('data',b=>{buffer+=b;for(let k;(k=buffer.indexOf('\n'))>=0;){const line=buffer.slice(0,k).trim();buffer=buffer.slice(k+1);fs.appendFileSync(path.join(out,'stdout.log'),line+'\n');try{stats.push(JSON.parse(line));write('stats.json',stats)}catch{}}});host.stderr.on('data',b=>fs.appendFileSync(path.join(out,'stderr.log'),b));
 await phase('frozen-before-state-replace');await dump('before-gc');host.stdin.write('gc\n');await phase('frozen-after-gc');await dump('after-gc');host.stdin.write('cancel\n');await phase('closed');await new Promise(r=>host.exitCode!==null?r():host.once('exit',r));if(host.exitCode!==0)throw Error('Probe failed '+host.exitCode);
 write('result.json',{synthetic:true,owned,stats,diagnosticForcedGCOnly:true,capacityClaim:false});
 }catch(e){write('failure.json',{outcome:/headroom/i.test(String(e))||stats.some(s=>s.phase==='insufficient-headroom')?'SkippedInsufficientMemory':stats.some(s=>s.phase==='safe-stop')?'StoppedByResourceGuard':'DiagnosticFailed',error:String(e.stack),owned,stats});console.error(String(e));process.exitCode=1;}
 finally{await stop(collector);await stop(host);write('closed.json',{owned,closed:true})}
})();
