"use strict";
// One state and one loopback origin, baseline -> candidate -> baseline rollback. No installation or ZIP.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),net=require('node:net'),http=require('node:http'),crypto=require('node:crypto'),readline=require('node:readline');
const [output,python,offline,baseline,baselineReceipt]=process.argv.slice(2),repo=path.resolve(__dirname,'../..'),out=path.resolve(output||'.');
const BEFORE='4ee735b021081fffbcfb0dbbd2474498ff39768c',AFTER='da46538a6a9acb82c76f845bb4958cebc61f6fd4';
if(!output||fs.existsSync(out)||![python,offline,baseline,baselineReceipt].every(p=>p&&path.isAbsolute(p)&&fs.existsSync(p)))throw Error('Fresh output and existing absolute dependency/baseline paths required');
fs.mkdirSync(out,{recursive:true});const sha=b=>crypto.createHash('sha256').update(b).digest('hex'),fileSha=p=>sha(fs.readFileSync(p));
const checks=[],owned=[],closed=[],mcpFrames=[],stubCalls=[];let provider,web,stub,mcp;
const write=(p,x)=>fs.writeFileSync(path.join(out,p),JSON.stringify(x,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
function start(exe,args,env,log){const fd=fs.openSync(path.join(out,log),'w'),p=cp.spawn(exe,args,{cwd:repo,env,windowsHide:true,stdio:['ignore',fd,fd]});fs.closeSync(fd);owned.push({pid:p.pid,kind:path.basename(exe)});return p;}
async function stop(p){if(p&&p.exitCode===null&&p.signalCode===null){p.kill();await new Promise(r=>p.once('exit',r));}if(p)closed.push({pid:p.pid,closed:p.exitCode!==null||p.signalCode!==null});}
async function run(exe,args){await new Promise((r,j)=>{const p=cp.spawn(exe,args,{cwd:repo,windowsHide:true,stdio:'inherit'});p.once('error',j);p.once('exit',code=>code===0?r():j(Error(path.basename(exe)+' '+code)));});}
async function freePort(){for(let p=5185;p<=5193;p++)if(await new Promise(r=>{const s=net.createServer();s.once('error',()=>r(false));s.listen(p,'127.0.0.1',()=>s.close(()=>r(true)));}))return p;throw Error('No QA port');}
function hashes(root){const found={};const scan=(dir)=>{for(const ent of fs.readdirSync(dir,{withFileTypes:true})){const p=path.join(dir,ent.name);if(ent.isSymbolicLink())throw Error('Linked fixture state');if(ent.isDirectory())scan(p);else found[path.relative(root,p).replaceAll('\\','/')]=fileSha(p);}};if(fs.existsSync(root))scan(root);return found;}
(async()=>{try{
 const receipt=JSON.parse(fs.readFileSync(baselineReceipt,'utf8').replace(/^\uFEFF/,''));
 check('baseline-release-receipt',receipt.revision===BEFORE&&receipt.webSha256.toLowerCase()===fileSha(path.join(baseline,'Rag.Web.dll')));
 const harnessCommit=cp.execFileSync('git',['rev-parse','HEAD'],{cwd:repo,encoding:'utf8'}).trim();
 const delta=cp.execFileSync('git',['diff','--name-only',AFTER,'HEAD'],{cwd:repo,encoding:'utf8'}).trim().split('\n').filter(Boolean);
 check('candidate-base-with-test-only-coverage',delta.every(p=>p.startsWith('tests/Rag.Integrated.Upgrade.Tests/')));
 write('candidate-code-parity.json',{productBase:AFTER,harnessCommit,delta});
 const oldApp=path.join(out,'baseline-app'),newApp=path.join(out,'candidate-app');fs.cpSync(baseline,oldApp,{recursive:true});fs.cpSync(path.join(repo,'artifacts/bin/Rag.Web/Release/net10.0'),newApp,{recursive:true});
 write('binaries.json',{baseline:{revision:BEFORE,sha256:fileSha(path.join(oldApp,'Rag.Web.dll'))},candidate:{revision:AFTER,sha256:fileSha(path.join(newApp,'Rag.Web.dll'))}});
 for(const [app,revision] of [[oldApp,BEFORE],[newApp,AFTER]])fs.writeFileSync(path.join(app,'wwwroot/release-info.json'),JSON.stringify({qaOnly:true,synthetic:true,revision}));
 const fixtures=path.join(out,'fixtures'),source=path.join(out,'input'),state=path.join(out,'state');fs.mkdirSync(source);await run(python,['-B',path.join(repo,'tests/Rag.Pdf.Citation.Tests/make-fixtures.py'),fixtures]);fs.copyFileSync(path.join(fixtures,'v1.pdf'),path.join(source,'catalogo.pdf'));
 const env={...process.env,RAG_OFFLINE_EMBEDDING_TOKEN:crypto.randomBytes(32).toString('hex').toUpperCase()},ready=path.join(out,'provider.port');
 provider=start(python,['-B',offline,'--ready',ready],env,'provider.log');for(let n=0;n<150&&!fs.existsSync(ready);n++){if(provider.exitCode!==null)throw Error('Provider exited');await wait(100);}const providerPort=Number(fs.readFileSync(ready,'utf8'));
 const embeddings=path.join(out,'embeddings.json');fs.writeFileSync(embeddings,JSON.stringify({provider:'openai-compatible',endpoint:'http://127.0.0.1:'+providerPort,model:'rag-offline-term-hashing',modelRevision:'offline-signed-term-hashing-sha256-256-v1',dimensions:256,batchSize:8,timeoutSeconds:30,apiKeyVariable:'RAG_OFFLINE_EMBEDDING_TOKEN',remote:false,verifyModel:true}));
 // Fake generation only answers the settings probe; no business/document synthesis is simulated.
 const model='upgrade-probe:synthetic',digest='a'.repeat(64);
 stub=http.createServer(async(req,res)=>{const send=(code,body)=>{res.writeHead(code,{'Content-Type':'application/json','Cache-Control':'no-store'});res.end(JSON.stringify(body));};
  if(req.method==='GET'&&req.url==='/api/tags')return send(200,{models:[{model,name:model,digest}]});
  if(req.method==='POST'&&req.url==='/api/chat'){let body='';for await(const b of req){body+=b;if(body.length>32768)return send(413,{});}const v=JSON.parse(body);const probe=v.model===model&&v.format?.required?.join(',')==='ok';stubCalls.push({probe,budget:v.options?.num_predict});write('generation-probe-metadata.json',stubCalls);return probe?send(200,{model,done:true,done_reason:'stop',message:{role:'assistant',content:'{"ok":true}'}}):send(400,{error:'Only synthetic configuration probe allowed'});}
  send(404,{});
 });await new Promise(r=>stub.listen(0,'127.0.0.1',r));const generation={endpoint:'http://127.0.0.1:'+stub.address().port,model,digest,timeoutSeconds:10,maxOutputTokens:512,maxPromptUtf8Bytes:12288};write('generation-profile.json',generation);
 const links=path.join(out,'points-links.json');fs.writeFileSync(links,JSON.stringify({version:'points-visual-links/1',links:[]}));
 const port=await freePort(),origin='http://127.0.0.1:'+port;
 async function launch(app,phase){web=start('dotnet',[path.join(app,'Rag.Web.dll'),'--state',state,'--source',source,'--library','upgrade-synthetic','--manage-library','true','--provider',embeddings,'--python',python,'--worker',path.join(repo,'workers/docling_pdf/extract.py'),'--points-example-visual-links',links,'--port',String(port)],env,phase+'.log');
  for(let n=0;n<200;n++){if(web.exitCode!==null)throw Error('Web exited: '+phase);try{if((await fetch(origin+'/',{signal:AbortSignal.timeout(1000)})).status===200){write(phase+'-process.json',{origin,pid:web.pid,app,revision:phase==='candidate'?AFTER:BEFORE,webSha256:fileSha(path.join(app,'Rag.Web.dll'))});return;}}catch{}await wait(100);}throw Error('No HTTP 200 '+phase);
 }
 async function edge(phase){await run(process.execPath,[path.join(__dirname,'edge.cjs'),origin,path.join(out,'edge-'+phase),phase,out]);}
 const post=async(route,value)=>{const r=await fetch(origin+route,{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify(value)});const data=await r.json();if(!r.ok)throw Error('HTTP '+r.status+' '+route);return data;};
 await launch(oldApp,'baseline');await edge('before');await stop(web);web=null;
 const snapshot=hashes(state),config={embeddings:fileSha(embeddings),links:fileSha(links),settings:fileSha(path.join(state,'inference-settings/settings.json')),pilot:fileSha(path.join(state,'pilot.json'))};write('before-update-state.json',snapshot);write('before-update-config.json',config);
 await launch(newApp,'candidate');const started=hashes(state);check('startup-preserves-every-existing-state-file',Object.entries(snapshot).every(([p,h])=>started[p]===h));
 check('startup-preserves-local-config-bytes',fileSha(embeddings)===config.embeddings&&fileSha(links)===config.links&&fileSha(path.join(state,'inference-settings/settings.json'))===config.settings&&fileSha(path.join(state,'pilot.json'))===config.pilot);
 await edge('after');
 // Real STDIO executable, fixed local library and same persisted workspace. No LAN or token transfer.
 const executable=path.join(repo,'artifacts/bin/Rag.Mcp.LocalReadOnly/Release/net10.0/Rag.Mcp.LocalReadOnly.dll');
 mcp=cp.spawn('dotnet',[executable,'--scope','personal-local','--state',state,'--library','upgrade-synthetic'],{cwd:repo,windowsHide:true,stdio:['pipe','pipe','pipe']});owned.push({pid:mcp.pid,kind:'MCP STDIO'});let seq=0;const pending=new Map();let mcpErrors='';mcp.stderr.on('data',b=>mcpErrors+=b);readline.createInterface({input:mcp.stdout}).on('line',line=>{const v=JSON.parse(line),p=pending.get(v.id);if(p){pending.delete(v.id);p(v);}});
 function rpc(method,params={}){const id=++seq;return new Promise((resolve,reject)=>{const timer=setTimeout(()=>{pending.delete(id);reject(Error('MCP timeout'));},10000);pending.set(id,v=>{clearTimeout(timer);mcpFrames.push(v);resolve(v);});mcp.stdin.write(JSON.stringify({jsonrpc:'2.0',id,method,params:{...params,_meta:{'io.modelcontextprotocol/protocolVersion':'2026-07-28','io.modelcontextprotocol/clientCapabilities':{}}}})+'\n');});}
 const discover=await rpc('server/discover');check('MCP-STDIO-discovery',!!discover.result&&!discover.error);
 const tools=await rpc('tools/list');check('MCP-readonly-tools-list',tools.result?.tools?.map(t=>t.name).sort().join(',')==='open_citation,retrieve_context,search_library');
 const beforeMcp=hashes(state),search=await rpc('tools/call',{name:'search_library',arguments:{query:'Prisma Control',maxHits:5}}),content=search.result?.structuredContent;
 check('MCP-real-library-search',!search.result?.isError&&content?.hits?.length>0);const evidenceId=content.hits[0].evidenceId;
 const opened=await rpc('tools/call',{name:'open_citation',arguments:{evidenceId}});check('MCP-opens-existing-citation',!opened.result?.isError&&JSON.stringify(opened.result).includes('ZX30'));
 check('MCP-does-not-write-state',JSON.stringify(beforeMcp)===JSON.stringify(hashes(state)));
 const deniedAdmin=await rpc('tools/call',{name:'admin_update',arguments:{}});check('MCP-no-administration-tool',deniedAdmin.result?.isError===true);
 const overview=await(await fetch(origin+'/api/workspace')).json(),doc=overview.management.documents.find(d=>d.document.path==='catalogo.pdf');
 await post('/api/library/access',{publicationId:overview.library.publishedId,resourceId:doc.document.resourceId,expectedAllowed:true,allowed:false});
 const revoked=await rpc('tools/call',{name:'open_citation',arguments:{evidenceId}});check('MCP-revoked-citation-closed',revoked.result?.isError===true&&!JSON.stringify(revoked.result).includes('ZX30'));
 await edge('revoked');
 await post('/api/library/access',{publicationId:overview.library.publishedId,resourceId:doc.document.resourceId,expectedAllowed:false,allowed:true});
 const restored=await rpc('tools/call',{name:'open_citation',arguments:{evidenceId}});check('MCP-regrant-recovers-same-citation',!restored.result?.isError&&JSON.stringify(restored.result).includes('ZX30'));
 mcp.stdin.end();await new Promise(r=>mcp.once('exit',r));closed.push({pid:mcp.pid,closed:true});mcp=null;write('mcp-stdio.json',{client:'Node stdio QA, native stateless 2026-07-28',physicalRemote:false,frames:mcpFrames,stderr:mcpErrors});
 const rollbackState=hashes(state);await stop(web);web=null;await launch(oldApp,'rollback');check('rollback-preserves-candidate-state',Object.entries(rollbackState).every(([p,h])=>hashes(state)[p]===h));await edge('rollback');
 check('generation-only-explicit-probe',stubCalls.length===1&&stubCalls.every(c=>c.probe&&c.budget===512));
 write('result.json',{candidate:AFTER,baseline:BEFORE,passed:checks.length,sharedState:state,oneOrigin:origin,realDocling:true,embeddings:'synthetic authenticated hashing',generation:'synthetic configuration probe only',deployed:false,zipCreated:false});console.log(JSON.stringify({passed:checks.length,origin,candidate:AFTER}));
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1;}finally{await stop(mcp);await stop(web);await stop(provider);if(stub)await new Promise(r=>stub.close(r));write('closed.json',{owned,closed,stubClosed:!stub?.listening});}})();
