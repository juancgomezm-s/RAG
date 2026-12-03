'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net'),crypto=require('node:crypto');
const [directory,application,python]=process.argv.slice(2),repo=path.resolve(__dirname,'../..'),out=path.resolve(directory||'.'),app=path.resolve(application||'.');
if(!directory||fs.existsSync(out)||!fs.existsSync(path.join(app,'Rag.Web.exe'))||!fs.existsSync(python))throw Error('New synthetic output, published app and installed Docling Python required');
const appRelative=path.relative(path.join(repo,'artifacts'),app);
if(!appRelative||appRelative.startsWith('..')||path.isAbsolute(appRelative))throw Error('Use an isolated published app under this checkout artifacts, never the user installation');
fs.mkdirSync(out,{recursive:true});const source=path.join(out,'input'),state=path.join(out,'state'),fixtures=path.join(out,'fixtures');fs.mkdirSync(source);
const wait=ms=>new Promise(r=>setTimeout(r,ms));const checks=[],owned=[];let web,provider;
const write=(name,v)=>fs.writeFileSync(path.join(out,name),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const run=(file,args)=>new Promise((r,j)=>{const p=cp.spawn(file,args,{cwd:repo,windowsHide:true,stdio:'inherit'});p.on('error',j);p.on('exit',code=>code===0?r():j(Error(file+' '+code)))});
const sha=p=>crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');
function readState(){const envelope=JSON.parse(fs.readFileSync(path.join(state,'workspace.json'),'utf8'));if(envelope.formatVersion!==1||crypto.createHash('sha256').update(envelope.payload,'utf8').digest('hex')!==envelope.sha256)throw Error('State envelope hash mismatch');return JSON.parse(envelope.payload)}
function start(file,args,env,log){const fd=fs.openSync(path.join(out,log),'w'),p=cp.spawn(file,args,{cwd:app,env,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push({pid:p.pid,file});return p}
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r))}}
async function port(){const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const n=s.address().port;await new Promise(r=>s.close(r));if([5078,5079,5197].includes(n))return port();return n}
(async()=>{try{
 fs.mkdirSync(fixtures);
 for(let i=0;i<240;i++)fs.writeFileSync(path.join(source,`doc-${String(i).padStart(4,'0')}.txt`),`FICTICIO CONTROLX${i} dato documentado ${i}.`);
 const workers=path.join(app,'workers/docling_pdf');fs.mkdirSync(workers,{recursive:true});for(const name of ['extract.py','figures.py'])fs.copyFileSync(path.join(repo,'workers/docling_pdf',name),path.join(workers,name));
 const offline=path.join(out,'offline_embeddings.py');fs.copyFileSync(path.join(repo,'tools/windows-installer/offline_embeddings.py'),offline);
 const env=Object.fromEntries(['SystemRoot','WINDIR','TEMP','TMP','PATH','USERPROFILE','LOCALAPPDATA','APPDATA','ProgramFiles','ProgramFiles(x86)'].filter(k=>process.env[k]).map(k=>[k,process.env[k]]));
 env.RAG_OFFLINE_EMBEDDING_TOKEN=crypto.randomBytes(32).toString('hex').toUpperCase();
 const ready=path.join(out,'provider.port');provider=start(python,['-B',offline,'--ready',ready],env,'provider.log');for(let i=0;i<150&&!fs.existsSync(ready);i++){if(provider.exitCode!==null)throw Error('Synthetic provider exited');await wait(100)}
 const embedding=path.join(out,'embeddings.json');fs.writeFileSync(embedding,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:'+Number(fs.readFileSync(ready,'utf8')),model:'rag-offline-term-hashing',modelRevision:'offline-signed-term-hashing-sha256-256-v1',dimensions:256,batchSize:8,timeoutSeconds:30,apiKeyVariable:'RAG_OFFLINE_EMBEDDING_TOKEN',remote:false,verifyModel:true}));
 const n=await port(),origin='http://127.0.0.1:'+n;
 fs.writeFileSync(path.join(app,'wwwroot/release-info.json'),JSON.stringify({qaOnly:true,synthetic:true,indexedPublish:true,documents:240}));
 async function launch(mode,phase){web=start(path.join(app,'Rag.Web.exe'),['--state',state,'--source',source,'--library','capacity','--manage-library','true','--provider',embedding,'--python',python,'--worker',path.join(workers,'extract.py'),'--port',String(n),'--ui','product',...(mode?['--library-storage','external-v1']:[])],env,phase+'.log');
  for(let i=0;i<200;i++){if(web.exitCode!==null)throw Error('Installed Web exited: '+phase);try{if((await fetch(origin+'/',{signal:AbortSignal.timeout(1000)})).status===200)return}catch{}await wait(100)}throw Error('No HTTP 200 preflight')}
 async function edge(phase){await run(process.execPath,[path.join(repo,'tests/Rag.Library.Capacity.Tests/edge.cjs'),origin,path.join(out,'edge-'+phase),fixtures,phase]);}
 await run('dotnet',[path.join(repo,'artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll'),'documents','library','register-indexed','--library','capacity','--root',source,'--state',state]);
 await launch(false,'publishing');await edge('indexed-publish');
 write('result.json',{origin,documents:240,synthetic:true,dllSha256:sha(path.join(app,'Rag.Web.dll'))});
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}
 finally{await stop(web);await stop(provider);write('closed.json',{owned,webClosed:!web||web.exitCode!==null||web.signalCode!==null,providerClosed:!provider||provider.exitCode!==null||provider.signalCode!==null})}
})();
