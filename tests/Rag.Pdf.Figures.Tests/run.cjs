'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net'),crypto=require('node:crypto');
const [directory,python,trial='',trialReport='']=process.argv.slice(2),repo=path.resolve(__dirname,'../..'),out=path.resolve(directory||'.');
if(!directory||fs.existsSync(out)||!fs.existsSync(python)||(trial&&(!fs.existsSync(trial)||!fs.existsSync(trialReport))))throw Error('Fresh output, installed Python and optional authorized trial/report required');
if(trial&&JSON.parse(fs.readFileSync(trialReport,'utf8')).sourceSha256!==crypto.createHash('sha256').update(fs.readFileSync(trial)).digest('hex'))throw Error('Authorized trial and report source hashes differ');
fs.mkdirSync(out,{recursive:true});const state=path.join(out,'state'),source=path.join(out,'input'),fixtures=path.join(out,'fixtures');fs.mkdirSync(source);
const wait=ms=>new Promise(r=>setTimeout(r,ms));let web,provider;const owned=[];
const write=(name,v)=>fs.writeFileSync(path.join(out,name),JSON.stringify(v,null,2));
const run=(file,args)=>new Promise((r,j)=>{const p=cp.spawn(file,args,{cwd:repo,windowsHide:true,stdio:'inherit'});p.on('error',j);p.on('exit',code=>code===0?r():j(Error(file+' '+code)))});
function start(file,args,env,log){const fd=fs.openSync(path.join(out,log),'w'),p=cp.spawn(file,args,{cwd:repo,env,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push({pid:p.pid,file});return p}
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
async function port(){const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const n=s.address().port;await new Promise(r=>s.close(r));return [5078,5079,5099,5197].includes(n)?port():n}
(async()=>{try{
 await run(python,['-B',path.join(__dirname,'make-fixtures.py'),fixtures]);await run(python,['-B',path.join(repo,'tests/Rag.Pdf.Citation.Tests/make-fixtures.py'),path.join(fixtures,'prisma')]);
 const env=Object.fromEntries(['SystemRoot','WINDIR','TEMP','TMP','PATH','USERPROFILE','LOCALAPPDATA','APPDATA','ProgramFiles','ProgramFiles(x86)'].filter(k=>process.env[k]).map(k=>[k,process.env[k]]));env.RAG_OFFLINE_EMBEDDING_TOKEN=crypto.randomBytes(32).toString('hex').toUpperCase();
 const ready=path.join(out,'provider.port');provider=start(python,['-B',path.join(repo,'tools/windows-installer/offline_embeddings.py'),'--ready',ready],env,'provider.log');for(let n=0;n<150&&!fs.existsSync(ready);n++)await wait(100);
 const profile=path.join(out,'embeddings.json');fs.writeFileSync(profile,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:'+Number(fs.readFileSync(ready,'utf8')),model:'rag-offline-term-hashing',modelRevision:'offline-signed-term-hashing-sha256-256-v1',dimensions:256,batchSize:8,timeoutSeconds:30,apiKeyVariable:'RAG_OFFLINE_EMBEDDING_TOKEN',remote:false,verifyModel:true}));
 await run('dotnet',[path.join(repo,'artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll'),'documents','library','register-indexed','--library','figures','--root',source,'--state',state]);
 const app=path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0'),n=await port(),origin='http://127.0.0.1:'+n;
 fs.writeFileSync(path.join(app,'wwwroot/release-info.json'),JSON.stringify({qaOnly:true,figureOmissions:true,trialIncluded:!!trial}));
 web=start('dotnet',[path.join(app,'Rag.Web.dll'),'--state',state,'--source',source,'--library','figures','--manage-library','true','--provider',profile,'--python',python,'--worker',path.join(repo,'workers/docling_pdf/extract.py'),'--port',String(n),'--ui','product'],env,'web.log');
 let healthy=false;for(let i=0;i<200;i++){if(web.exitCode!==null)throw Error('QA Web exited');try{if((await fetch(origin+'/')).status===200){healthy=true;break}}catch{}await wait(100)}if(!healthy)throw Error('No HTTP 200 preflight');
 await run(process.execPath,[path.join(__dirname,'edge.cjs'),origin,path.join(out,'edge'),fixtures,trial,trialReport]);
 write('result.json',{origin,indexed:true,syntheticControls:true,authorizedTrialIncluded:!!trial,dllSha256:crypto.createHash('sha256').update(fs.readFileSync(path.join(app,'Rag.Web.dll'))).digest('hex')});
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}
 finally{await stop(web);await stop(provider);write('closed.json',{owned,webClosed:!web||web.exitCode!==null||web.signalCode!==null,providerClosed:!provider||provider.exitCode!==null||provider.signalCode!==null})}
})();
