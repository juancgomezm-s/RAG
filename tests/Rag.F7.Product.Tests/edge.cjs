'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out,fixtures,source]=process.argv.slice(2);
const crypto=require("node:crypto");const manifest=JSON.parse(fs.readFileSync(path.join(fixtures,"manifest.json"),"utf8"));
if(path.dirname(fixtures)!==path.dirname(source)||path.basename(source)!=="input")throw Error("Own sibling fixture/input directories required");
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},120000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 const marker=await(await fetch(origin+'/release-info.json')).json();if(marker.qaOnly!==true||marker.synthetic!==true)throw Error('Synthetic QA marker required');
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 const button=text=>`[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(text)})`;
 const press=async text=>{await ev(`${button(text)}.focus();true`);await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',text:'\r',unmodifiedText:'\r',windowsVirtualKeyCode:13,nativeVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});};
 const go=async route=>cdp('Page.navigate',{url:origin+route});
 await go('/');await until("!!document.querySelector('#ask-question')");
 check('product-home-without-technical-selectors',await ev("document.querySelector('h1').innerText==='Preguntar'&&!document.querySelector('#mode')&&!!document.querySelector('#ask-question')"));
 await go('/documents.html');await until("!!document.querySelector('#doc-files')");
 check('document-limits-before-upload',await ev("document.body.innerText.includes('100000 documentos')&&document.body.innerText.includes('256 MiB')"));
 const dom=await cdp('DOM.getDocument');const file=await cdp('DOM.querySelector',{nodeId:dom.root.nodeId,selector:'#doc-files'});
 await cdp('DOM.setFileInputFiles',{nodeId:file.nodeId,files:[path.join(fixtures,'v1.pdf')]});await until(`!${button('Subir archivos')}.disabled`);await press('Subir archivos');
 await until(`!!${button('Publicar')}&&document.body.innerText.includes('v1.pdf')`);await shot('Documentos-preview');await press('Publicar');
 await until("!!document.querySelector('.doc-table tbody tr')&&document.querySelector('.doc-table').innerText.includes('Visible')");
 check('real-upload-plan-and-publication-from-Documents',await ev("document.querySelector('.doc-table').innerText.includes('v1.pdf')"));
 const ask=async text=>{await ev(`document.querySelector('#ask-question').value=${JSON.stringify(text)};document.querySelector('#ask-question').dispatchEvent(new Event('input',{bubbles:true}));true`);await press('Preguntar');};
 await go('/');await until("!!document.querySelector('#ask-question')");await ask('Prisma Control');
 await until("document.querySelector('.ask-thread img')?.complete&&document.querySelector('.ask-thread img').naturalWidth>0");
 check('illustration-rendered-in-product-question',await ev("document.querySelector('.ask-thread').innerText.includes('Prisma')&&!document.querySelector('#ask-root iframe,#ask-root embed,#ask-root object')"));
 check('citation-page-is-original-two',await ev("document.querySelector('.ask-thread').innerText.includes('página original 2')"));
 const rgb=await ev("(()=>{const img=document.querySelector('.ask-thread img'),c=document.createElement('canvas');c.width=img.naturalWidth;c.height=img.naturalHeight;c.getContext('2d').drawImage(img,0,0);return [...c.getContext('2d').getImageData(30,30,1,1).data].slice(0,3)})()");check('exact-red-figure-pixels',rgb.every((x,i)=>Math.abs(x-[210,30,40][i])<=2));
 await press('Ver cita de la página 2');await until("document.querySelector('.ask-source-detail')?.innerText.includes('ZX30')");check('literal-citation-opens',await ev("document.querySelector('.ask-source-detail').innerText.includes('ZX30')"));await shot('Preguntar-documento');
 const postsBefore= requests.filter(x=>/\/api\/(sessions|ask)/.test(x.path)).length;
 await ask('¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?');await until("document.querySelector('.points-answer')?.dataset.disposition==='Available'");
 check('points-name-with-own-citations-in-product',await ev("document.querySelector('.points-balance').innerText.includes('1,300')&&document.querySelector('.points-answer').innerText.includes('P102')&&document.querySelector('.points-answer').innerText.includes('Ejemplo ficticio')"));await press('Ver cita de saldo');check('points-citation-opens',await ev("document.querySelector('#ask-root').innerText.includes('example.points')"));await shot('Preguntar-puntos');
 for(const [q,status] of [['¿Cuántos puntos tiene Juan Carlos?','Available'],['¿Cómo ganó sus puntos Juan Carlos?','Available'],['¿Cuántos puntos tiene Sin Movimientos?','Partial'],['¿Cuántos puntos tiene Alex Ríos?','NeedsClarification'],['¿Cuántos puntos tiene Persona Inexistente?','NotFound']]){
  await ask(q);await until(`document.querySelector('.points-answer')?.dataset.disposition===${JSON.stringify(status)}`);
  check('natural-points-'+status+'-'+q,await ev(status==='Available' ? "![...document.querySelectorAll('.points-answer h3')].some(e=>e.innerText==='Ultimo pedido')" : "!document.querySelector('.points-answer').innerText.includes('P102')"));
 }
 check('names-not-posted-to-document-sessions',requests.filter(x=>/\/api\/(sessions|ask)/.test(x.path)).length===postsBefore);
 const sessions=await(await fetch(origin+'/api/sessions')).json();check('names-not-persisted-as-document-conversations',sessions.items.every(x=>!x.title.includes('Juan')));
 await ask('Prisma Control');await until("document.querySelector('.ask-thread img')?.complete&&document.querySelector('.ask-thread img').naturalWidth>0");check('document-query-after-points',await ev("!document.querySelector('.points-answer')"));
 // The same name with other content: keeping both must keep separate source identities and revocation.
 await go('/documents.html');await until("!!document.querySelector('#doc-files')");
 const hdom=await cdp('DOM.getDocument'),hfile=await cdp('DOM.querySelector',{nodeId:hdom.root.nodeId,selector:'#doc-files'});
 await cdp('DOM.setFileInputFiles',{nodeId:hfile.nodeId,files:[path.join(path.dirname(fixtures),'homonym/v1.pdf')]});await until(`!${button('Subir archivos')}.disabled`);await press('Subir archivos');
 // The page draws itself again after saving: count when it is still.
 const holding=`!!${button('Guardar ambas')}&&!!document.querySelector('.doc-table tbody tr')`;for(let still=0;still<4;){await until(holding);await new Promise(r=>setTimeout(r,150));still=await ev(holding)?still+1:0;}
 check('same-name-with-other-content-waits-for-a-decision',await ev("document.querySelectorAll('.doc-table tbody tr').length===1"));await press('Guardar ambas');await until(`!!${button('Publicar')}`);await press('Publicar');
 await until("document.querySelectorAll('.doc-table tbody tr').length===2");
 const overview=await(await fetch(origin+'/api/workspace')).json();
 const red=overview.management.documents.find(d=>d.document.sha256===manifest[0].sha256).document.path;
 const blue=overview.management.documents.find(d=>d.document.sha256===manifest[1].sha256).document.path;
 check('kept-both-under-distinct-paths',red==='v1.pdf'&&blue==='v1 (2).pdf');
 async function visibility(doc,show){await go('/documents.html');await until("document.querySelectorAll('.doc-table tbody tr').length===2");await ev(`(()=>{const row=[...document.querySelectorAll('.doc-table tbody tr')].find(r=>r.cells[0].innerText===${JSON.stringify(doc)});const b=row.querySelector('button');if(b.textContent!==${JSON.stringify(show?'Hacer visible':'Ocultar')})throw Error('Unexpected visibility');b.click();return true})()`);await until(`[...document.querySelectorAll('.doc-table tbody tr')].find(r=>r.cells[0].innerText===${JSON.stringify(doc)}).querySelector('button').textContent===${JSON.stringify(show?'Ocultar':'Hacer visible')}`);}
 await visibility(blue,false);
 await go('/');await until("!!document.querySelector('#ask-question')");await ask('Prisma Control');await until("document.querySelector('.ask-thread img')?.complete&&document.querySelector('.ask-thread img').naturalWidth>0");
 check('revoking-homonym-does-not-hide-authorized-conversation',await ev("!document.querySelector('.ask-withheld')&&document.querySelector('.ask-thread').innerText.includes('ZX30')"));
 const canonical=await(await fetch(origin+'/api/sessions/'+sessions.items[0].id)).json();check('stored-citations-use-full-published-path',canonical.turns.filter(t=>t.citations.length).every(t=>t.citations.every(c=>c.unitPath===red&&!c.withheld)));
 const rpc=async(method,params)=>{const res=await fetch(origin+'/mcp',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({jsonrpc:'2.0',id:1,method,params})});return {status:res.status,body:await res.json()};};
 const init=await rpc('initialize',{protocolVersion:'2025-06-18',capabilities:{},clientInfo:{name:'local-f7-QA',version:'1'}});check('MCP-HTTP-initialize',init.status===200&&init.body.result.protocolVersion==='2025-06-18');
 const tools=await rpc('tools/list',{});check('MCP-HTTP-readonly-tools',tools.body.result.tools.length===6&&tools.body.result.tools.filter(t=>!t.annotations?.readOnlyHint).map(t=>t.name).join()==='actualizar-contexto');
 const asked=await rpc('tools/call',{name:'rag_ask',arguments:{question:'Prisma Control'}});const answer=asked.body.result.structuredContent;check('MCP-HTTP-real-documents-and-citation',answer.citations.length>0&&answer.citations[0].quote.includes('ZX30'));
 const cite=answer.citations[0],opened=await rpc('tools/call',{name:'rag_open_citation',arguments:{resultId:cite.resultId,citationId:cite.citationId}});check('MCP-HTTP-open-citation',!opened.body.result.isError&&opened.body.result.structuredContent.text.includes('ZX30'));
 const rejected=await rpc('tools/call',{name:'rag_ask',arguments:{question:'¿Cuántos puntos tiene Juan Carlos?'}});check('MCP-document-tool-does-not-infer-points',rejected.body.result.isError===true);
 await visibility(red,false);
 const revoked=await rpc('tools/call',{name:'rag_open_citation',arguments:{resultId:cite.resultId,citationId:cite.citationId}});check('MCP-HTTP-revoked-citation-closed',revoked.body.result.isError===true&&!JSON.stringify(revoked.body.result).includes('ZX30'));
 await go('/');await until("!!document.querySelector('#ask-question')");await ask('Prisma Control');await until("!!document.querySelector('.ask-turn')&&!document.querySelector('.ask-form button[type=submit]').disabled");check('revoked-document-no-figure',await ev("!document.querySelector('.ask-thread img')"));
 await visibility(red,true);
 await go('/documents.html');await until("!!document.querySelector('#doc-files')");
 const tdom=await cdp('DOM.getDocument'),tfile=await cdp('DOM.querySelector',{nodeId:tdom.root.nodeId,selector:'#doc-files'});
 await cdp('DOM.setFileInputFiles',{nodeId:tfile.nodeId,files:[path.join(path.dirname(fixtures),'nota.txt')]});await until(`!${button('Subir archivos')}.disabled`);await press('Subir archivos');await until(`!!${button('Publicar')}`);await press('Publicar');await until("document.querySelectorAll('.doc-table tbody tr').length===3");
 await go('/');await until("!!document.querySelector('#ask-question')");await ask('PORTATILXYZ');await until("document.querySelector('.ask-sources')?.innerText.includes('PORTATILXYZ')");
 check('uploaded-text-citation-not-falsely-withheld',await ev("!document.querySelector('.ask-withheld')"));await press('Ver el pasaje completo');await until("document.querySelector('.ask-source-detail').innerText.includes('PORTATILXYZ')");check('uploaded-text-original-opens',true);
 await go('/settings.html');await until(`!!${button('Revisar cambios')}`);check('settings-has-models-maintenance-guidance',await ev("document.body.innerText.includes('Inferencia')"));
 await ev("document.querySelector('#mcp-on').checked=false;document.querySelector('#mcp-on').dispatchEvent(new Event('input',{bubbles:true}));true");await press('Revisar cambios');await until(`!!${button('Guardar')}&&!${button('Guardar')}.hidden`);await press('Guardar');await until("document.body.innerText.includes('Configuración guardada')");check('settings-explicit-preview-and-save',await ev("document.body.innerText.includes('Reinicia RAG')"));await shot('Configuracion');
 await go('/connect.html');await until("document.body.innerText.includes('Claude Code')&&!!document.querySelector('pre')");check('MCP-connect-copyable-local-config',await ev("document.querySelector('pre').innerText.includes('/mcp')&&document.body.innerText.includes('Desde otro equipo')"));await shot('Conectar');
 await go('/admin.html');await until("!!document.querySelector('#administration-options a[href=\"/index.html\"]')");await ev("document.querySelector('#administration-options a[href=\"/index.html\"]').click();true");await until("!!document.querySelector('#query')&&typeof state!=='undefined'&&!!state.workspace");check('advanced-menu-and-existing-points-script',await ev("document.querySelectorAll('[data-rail-group]').length===5&&typeof window.pointsQuery.matches==='function'&&!!document.querySelector('[data-nav=consulta]')"));
 check('advanced-menu-no-duplicate-targets',await ev("(()=>{const a=[...document.querySelectorAll('.rail nav a')].map(x=>x.href);return new Set(a).size===a.length})()"));
 await go('/admin.html#points-source-readiness');await until("document.querySelector('[data-readiness]')?.dataset.readiness==='Loaded'&&document.querySelector('#administration-maintenance').open");check('saved-administration-anchor-reveals-maintenance',true);await press('Verificar control sintético');await until("document.querySelector('[data-readiness]').dataset.readiness==='Ready'");check('existing-admin-points-readiness',true);
 check('no-script-errors',errors.length===0);write('network-paths.json',requests);write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),entry:'Actual Product / -> Documents upload/preview/publish -> question/figure/citation/Puntos/settings/MCP; all fixtures',physicalRemote:false});console.log(JSON.stringify({passed:checks.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{body:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack),scriptErrors:errors});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
