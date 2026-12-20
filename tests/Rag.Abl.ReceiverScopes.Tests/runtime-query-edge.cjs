'use strict';
module.exports=async function({root,cfg,get,auth,write,ev,until,check,cdp,out,origin,repo}){
 const fs=require('fs'),path=require('path');const protocol=JSON.parse(fs.readFileSync(path.join(root,'..','query-protocol.json')));
 await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')");
 await ev(`(()=>{const original=window.fetch;window.fetch=async(...args)=>{const r=await original(...args),u=String(args[0]);if(u.startsWith('/api/sessions/')&&u.endsWith('/ask'))window.__lastAsk={session:u.split('/')[3],value:await r.clone().json()};return r};return true})()`);
 async function ask(question){const began=Date.now();await ev(`(()=>{window.__lastAsk=null;document.querySelector('#ask-question').value=${JSON.stringify(question)};document.querySelector('.ask-form').requestSubmit();return true})()`);await until(`window.__lastAsk?.value?.turn?.question===${JSON.stringify(question)}&&!document.querySelector('.ask-form button[type=submit]').disabled`);return{...await ev('window.__lastAsk'),elapsedMs:Date.now()-began};}
 const first=await ask(protocol.question);write('first-answer.json',first);write('rendered-first.json',await ev("document.querySelector('.ask-turn').innerText"));
 fs.writeFileSync(path.join(out,'first-answer.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 if(cfg.runtimeQueryCase==='red'){check('RED-standard-Consulta-has-no-runtime-adapter',first.value.turn.answer===null&&!first.value.turn.citations.some(c=>c.code));return;}
 const turn=first.value.turn;
 check('host-enabled-runtime-context-in-standard-session',!!turn.codeContext?.runtime&&!turn.withheld);
 check('runtime-response-not-a-row-or-oracle-payload',!JSON.stringify(turn).includes('4402.02')&&!JSON.stringify(turn).includes('4891.12'));
 if(cfg.runtimeQueryCase==='normal'){
  check('real-ProDataSet-observed-parent-field-map-and-temporary-effect',turn.status==='ObservedRelation'&&turn.answer.includes('ttOline.ExtendedPrice')&&turn.answer.includes('OrderLine.ExtendedPrice')&&turn.answer.includes('tabla temporal')&&turn.citations.length===4);
  check('Edge-deterministic-not-generated-single-paragraph',await ev("(()=>{const t=document.querySelector('.ask-turn');return t.querySelector('.ask-title').innerText.includes('sin generación')&&!t.querySelector('.ask-answer').innerText.includes('\\n')})()"));
 }else if(cfg.runtimeQueryCase==='absent'){
  check('absent-callback-not-zero-not-other-capture',turn.answer===null&&turn.citations.length===0&&turn.message.includes('ni siquiera cero'));
  check('Edge-absence-explicit-no-positive-residue',await ev("(()=>{const t=document.querySelector('.ask-turn');return t.innerText.includes('no hay callback')&&!t.querySelector('.ask-answer')&&!t.querySelector('.ask-sources')})()"));
 }else{
  check('ambiguous-captures-only-source-proposal',turn.status==='ProposedRelation'&&turn.answer.includes('varias ejecuciones')&&!turn.answer.includes('términos')&&!turn.answer.includes('En la única captura'));
  check('Edge-ambiguous-execution-not-picked',await ev("document.querySelector('.ask-turn .ask-answer').innerText.includes('no se elige la primera')"));
 }
 let evidence=null;if(turn.citations.length){
  const c=turn.citations[0];evidence='/api/sessions/'+first.session+'/turns/'+turn.requestId+'/code-evidence/'+c.id;
  check('source-citation-with-current-permission-only',(await get(evidence)).status===200&&(await get(evidence,auth.denied)).status!==200&&(await get(evidence,'')).status===401);
  await ev("document.querySelector('.ask-turn .ask-sources button').click();true");await until("!!document.querySelector('.ask-turn .ask-source-detail pre')");check('Edge-original-clause-readable',await ev("document.querySelector('.ask-turn .ask-source-detail pre').innerText.includes('ttOline')"));
 }
 const tax=await ask(protocol.tax);write('tax-answer.json',tax);check('secondary-tax-question-no-affirmative-result',tax.value.turn.answer===null&&tax.value.turn.citations.length===0);
 const order=await ask(protocol.rawOrder);write('order-selector-rejected.json',order);check('free-question-never-chooses-order-number',order.value.turn.answer===null&&order.value.turn.citations.length===0);
 const unknown=await ask(protocol.unbackedMeaning);write('unbacked-meaning.json',unknown);check('commercial-translation-not-invented',unknown.value.turn.answer===null&&!unknown.value.turn.citations.some(c=>c.code));
 const cp=require('child_process');const retire=cp.spawnSync('dotnet',[path.join(repo,'artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll'),'retire',root],{cwd:repo,windowsHide:true,encoding:'utf8',timeout:30000});if(retire.status!==0)throw Error('Own source retirement failed');
 const history=JSON.parse((await get('/api/sessions/'+first.session)).text);const saved=history.turns.find(t=>t.requestId===turn.requestId);write('revoked-history.json',saved);
 check('revoked-positive-or-citeless-negative-context-withheld',saved.withheld&&saved.codeContext==null&&saved.answer===null&&saved.citations.every(c=>c.withheld&&!c.code));
 check('revoked-observation-message-not-retained',!saved.message.includes('no hay callback')&&!saved.message.includes('varias ejecuciones'));
 if(evidence)check('revoked-direct-citation-closed',(await get(evidence)).status!==200);
};
