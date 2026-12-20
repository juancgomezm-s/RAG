'use strict';
// The normal ask.html form and real session endpoints, no mirrored intent predicate.
module.exports=async function({root,cfg,get,auth,write,ev,until,check,cdp,out,origin,repo}){
 const fs=require('fs'),path=require('path'),cp=require('child_process');
 const protocol=JSON.parse(fs.readFileSync(path.join(root,'..','query-protocol.json')));
 await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')");
 await ev(`(()=>{const original=window.fetch;window.fetch=async(...args)=>{const r=await original(...args);const u=String(args[0]);if(u.startsWith('/api/sessions/')&&u.endsWith('/ask')){window.__lastAsk={session:u.split('/')[3],value:await r.clone().json()}}return r};return true})()`);
 async function ask(question){await ev(`(()=>{window.__lastAsk=null;document.querySelector('#ask-question').value=${JSON.stringify(question)};document.querySelector('.ask-form').requestSubmit();return true})()`);await until(`window.__lastAsk?.value?.turn?.question===${JSON.stringify(question)}&&document.querySelector('.ask-form button[type=submit]').disabled===false`);return ev('window.__lastAsk');}
 const first=await ask(protocol.positive);write('query-positive.json',first);
 if(cfg.queryCase==='positive'){
  check('standard-Consulta-real-Spanish-paragraph',first.value.turn.status==='ProposedRelation'&&first.value.turn.answer.includes('lineRow.StoredAmount')&&!first.value.turn.answer.includes('\n')&&first.value.turn.citations.length===5);
  check('Edge-deterministic-not-generative',await ev("(()=>{const t=document.querySelector('.ask-turn');return t.querySelector('.ask-title').innerText.includes('sin generación')&&t.querySelector('.ask-answer').innerText.includes('pendiente de revisión')})()"));
  await ev("document.querySelector('.ask-turn .ask-sources button').click();true");await until("!!document.querySelector('.ask-turn .ask-source-detail pre')");
  check('Edge-source-code-citation-revalidated',await ev("document.querySelector('.ask-turn .ask-source-detail pre').innerText.length>0"));
  write('rendered-positive.json',await ev("document.querySelector('.ask-turn').innerText"));fs.writeFileSync(path.join(out,'query-positive.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
  const secondary=await ask(protocol.secondary);write('query-secondary.json',secondary);check('secondary-tax-no-sum-no-cites',secondary.value.turn.answer===null&&secondary.value.turn.citations.length===0&&secondary.value.turn.message.includes('No hay evidencia'));
  check('Edge-secondary-no-answer-residue',await ev("document.querySelector('.ask-turn').querySelector('.ask-answer')===null&&document.querySelector('.ask-turn').querySelector('.ask-sources')===null"));
  const normal=await ask(protocol.document);write('query-document.json',normal);check('existing-document-path-preserved',normal.value.turn.citations.some(c=>c.text.includes('transmite movimiento')&&!c.code)&&normal.value.turn.status!=='ProposedRelation');
  const mention=await ask(protocol.documentMention);write('query-document-mention.json',mention);check('documentary-mention-does-not-trigger-code-rule',mention.value.turn.citations.some(c=>c.text.includes('sección informativa')&&!c.code)&&mention.value.turn.status!=='ProposedRelation');
  const none=await ask(protocol.none);write('query-none.json',none);check('no-evidence-not-zero',none.value.turn.answer===null&&!none.value.turn.citations.some(c=>c.code));
  const codeCitation=first.value.turn.citations[0],evidence='/api/sessions/'+first.session+'/turns/'+first.value.turn.requestId+'/code-evidence/'+codeCitation.id;
  check('authenticated-current-code-evidence-and-anonymous-denied',(await get(evidence)).status===200&&(await get(evidence,'')).status===401&&(await get(evidence,auth.denied)).status!==200);
  const post=async(u,b,token)=>{const r=await fetch(origin+u,{method:'POST',headers:{Authorization:'Bearer '+token,Origin:origin,'Content-Type':'application/json'},body:JSON.stringify(b)});return{status:r.status,value:await r.json()}};
  const deniedSession=await post('/api/sessions',{title:'Document-only synthetic reader'},auth.denied);const deniedAnswer=await post('/api/sessions/'+deniedSession.value.id+'/ask',{requestId:'denied-code-query-0001',question:protocol.positive},auth.denied);write('query-document-only.json',deniedAnswer);
  check('library-reader-without-code-grant-never-gets-relation',deniedAnswer.status===200&&deniedAnswer.value.turn.answer===null&&!deniedAnswer.value.turn.citations.some(c=>c.code));
  const retire=cp.spawnSync('dotnet',[path.join(repo,'artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll'),'retire',root],{cwd:repo,windowsHide:true,encoding:'utf8',timeout:30000});if(retire.status!==0)throw Error('Own source retirement failed');
  const history=JSON.parse((await get('/api/sessions/'+first.session)).text),old=history.turns.find(t=>t.requestId===first.value.turn.requestId);write('query-revoked.json',old);
  check('saved-session-revocation-hides-answer-source-and-cites',old.withheld&&old.answer===null&&old.citations.every(c=>c.withheld&&!c.code&&!c.text));
  check('revoked-direct-code-citation-closed',(await get(evidence)).status!==200);
  await cdp('Page.reload');await until("!!document.querySelector('#ask-question')");
 }else{
  check('negative-standard-session-no-code-answer',first.value.turn.answer===null&&!first.value.turn.citations.some(c=>c.code));
  if(cfg.queryCase==='conflict')check('conflict-review-not-arbitrarily-selected',first.value.turn.message.includes('incompatibles')&&first.value.turn.citations.length===0);
  check('negative-Edge-no-affirmative-paragraph',await ev("document.querySelector('.ask-turn').querySelector('.ask-answer')===null"));
  write('rendered-negative.json',await ev("document.querySelector('.ask-turn').innerText"));
  fs.writeFileSync(path.join(out,'query-negative.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
};
