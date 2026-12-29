'use strict';
// Actual Rag.Web Program + installed model-free Docling; own state, source, provider and Edge only.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net'),crypto=require('node:crypto');
const [output,python,offline]=process.argv.slice(2);const repo=path.resolve(__dirname,'../..'),out=path.resolve(output);
if(!output||!fs.existsSync(python)||!fs.existsSync(offline)||fs.existsSync(out))throw Error('New output and installed portable Python/offline helper required');
fs.mkdirSync(out,{recursive:true});const source=path.join(out,'input'),state=path.join(out,'state'),fixtures=path.join(out,'fixtures');fs.mkdirSync(source);
const wait=ms=>new Promise(r=>setTimeout(r,ms));let provider,web;const owned=[];
const run=(file,args)=>new Promise((resolve,reject)=>{const p=cp.spawn(file,args,{cwd:repo,windowsHide:true,stdio:'inherit'});p.on('error',reject);p.on('exit',code=>code===0?resolve():reject(Error(path.basename(file)+' '+code)));});
async function freePort(){for(let p=5185;p<=5193;p++)if(await new Promise(r=>{const s=net.createServer();s.once('error',()=>r(false));s.listen(p,'127.0.0.1',()=>s.close(()=>r(true)));}))return p;throw Error('No isolated loopback port');}
function start(file,args,env,log){const fd=fs.openSync(path.join(out,log),'w'),p=cp.spawn(file,args,{cwd:repo,env,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push({pid:p.pid,executable:path.basename(file)});return p;}
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r));}}
(async()=>{try{
 await run(python,['-B',path.join(repo,'tests/Rag.Pdf.Citation.Tests/make-fixtures.py'),fixtures]);
 fs.writeFileSync(path.join(out,'nota.txt'),'PORTATILXYZ es un control textual ficticio de cita subida, sin datos reales.\n');
 const homonym=path.join(out,'homonym');fs.mkdirSync(homonym);fs.copyFileSync(path.join(fixtures,'v2.pdf'),path.join(homonym,'v1.pdf'));
 const ready=path.join(out,'provider.port'),env={...process.env,RAG_OFFLINE_EMBEDDING_TOKEN:crypto.randomBytes(32).toString('hex').toUpperCase()};
 provider=start(python,['-B',offline,'--ready',ready],env,'provider.log');for(let i=0;i<150&&!(fs.existsSync(ready)&&fs.readFileSync(ready,'utf8').trim());i++){if(provider.exitCode!==null)throw Error('Synthetic provider exited');await wait(100);}const providerPort=Number(fs.readFileSync(ready,'utf8'));
 fs.writeFileSync(path.join(out,'embeddings.json'),JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:'+providerPort,model:'rag-offline-term-hashing',modelRevision:'offline-signed-term-hashing-sha256-256-v1',dimensions:256,batchSize:8,timeoutSeconds:30,apiKeyVariable:'RAG_OFFLINE_EMBEDDING_TOKEN',remote:false,verifyModel:true}));
 const app=path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0'),marker={qaOnly:true,synthetic:true,base:'99e1a576d521b7bfebf5d17025c39cf9953abb40'};
 fs.writeFileSync(path.join(app,'wwwroot/release-info.json'),JSON.stringify(marker));
 const links=path.join(out,'points-links.json');fs.writeFileSync(links,JSON.stringify({version:'points-visual-links/1',links:[]}));
 const port=await freePort(),origin='http://127.0.0.1:'+port;
 web=start('dotnet',[path.join(app,'Rag.Web.dll'),'--state',state,'--source',source,'--library','saved-citation','--manage-library','true','--provider',path.join(out,'embeddings.json'),'--python',python,'--worker',path.join(repo,'workers/docling_pdf/extract.py'),'--port',String(port),'--ui','product','--points-example-visual-links',links],env,'web.log');
 let healthy=false;for(let i=0;i<200;i++){if(web.exitCode!==null)throw Error('Web exited');try{if((await fetch(origin+'/',{signal:AbortSignal.timeout(1000)})).status===200){healthy=true;break;}}catch{}await wait(100);}if(!healthy)throw Error('No HTTP 200 preflight');
 fs.writeFileSync(path.join(out,'preflight.json'),JSON.stringify({...marker,origin,http:200,webPid:web.pid,providerPid:provider.pid}));
 await run(process.execPath,[path.join(__dirname,'edge.cjs'),origin,path.join(out,'edge'),fixtures,source]);
}catch(e){fs.writeFileSync(path.join(out,'failure.txt'),String(e.stack));console.error(String(e));process.exitCode=1;}finally{await stop(web);await stop(provider);fs.writeFileSync(path.join(out,'closed.json'),JSON.stringify({owned,webClosed:!web||web.exitCode!==null||web.signalCode!==null,providerClosed:!provider||provider.exitCode!==null||provider.signalCode!==null}));}})();
