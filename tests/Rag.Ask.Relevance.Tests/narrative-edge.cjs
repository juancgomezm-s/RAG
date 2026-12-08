'use strict';
const fs=require('fs'),path=require('path'),cp=require('child_process'),crypto=require('crypto');
const [origin,out]=process.argv.slice(2);if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||fs.existsSync(out))throw Error('Fresh loopback output required');if([5078,5079,5197,11434].includes(Number(new URL(origin).port)))throw Error('Fixture port required');fs.mkdirSync(out,{recursive:true});
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2)),sha=s=>crypto.createHash('sha256').update(s).digest('hex'),wait=ms=>new Promise(r=>setTimeout(r,ms));
let browser,ws,id=0,currentCase;const pending=new Map(),requests=new Map(),replies=[],checks=[],traffic=[],responses=new Map();
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name)};
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const n=++id,t=setTimeout(()=>{pending.delete(n);reject(Error(method+' timeout'))},20000);pending.set(n,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id:n,method,params}))});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error('Browser expression failed');return r.result.value};
const until=async e=>{const start=Date.now();while(Date.now()-start<250000){if(await ev(e))return;await wait(150)}throw Error('Browser condition timeout')};
async function query(name,text){
 currentCase=name;await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Nueva conversación').click();true");
 await ev(`document.querySelector('#ask-question').value=${JSON.stringify(text)};document.querySelector('#ask-question').closest('form').requestSubmit();true`);
 await until("!!document.querySelector('.ask-turn .ask-reply')&&!document.querySelector('#ask-question').disabled");
 for(let i=0;i<100&&!responses.has(name);i++)await wait(100);const response=responses.get(name);if(!response)throw Error('Missing real response');
 const meta={state:response.turn.state,status:response.turn.status,reason:response.result.reason,answerLength:response.turn.answer?.length??0,answerSha256:sha(response.turn.answer??''),citations:response.turn.citations.length,claims:response.result.claims?.length??0,webResults:response.turn.web?.results?.length??0,sourcePage:response.turn.sourcePage?.state??null};write(name+'-metadata.json',meta);return {response,meta};
}
(async()=>{try{
 const profile=path.join(out,'profile'),exe=path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe');browser=cp.spawn(exe,['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 const active=path.join(profile,'DevToolsActivePort');for(let i=0;i<150&&!fs.existsSync(active);i++)await wait(100);const debug=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+debug+'/json/list')).json();ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j});
 let positiveSession;
 ws.onmessage=e=>{const m=JSON.parse(e.data),p=pending.get(m.id);if(p){pending.delete(m.id);m.error?p.reject(Error(m.error.message)):p.resolve(m.result)}
  if(m.method==='Network.requestWillBeSent'){const q=m.params.request,u=new URL(q.url);if(u.protocol.startsWith('http'))traffic.push(u.origin===origin);if(/\/api\/sessions\/[^/]+\/ask$/.test(u.pathname)&&q.method==='POST'){requests.set(m.params.requestId,{name:currentCase});if(currentCase==='positive')positiveSession=u.pathname.split('/')[3];}}
  if(m.method==='Network.loadingFinished'&&requests.has(m.params.requestId)){const q=requests.get(m.params.requestId);requests.delete(m.params.requestId);replies.push(cdp('Network.getResponseBody',{requestId:m.params.requestId}).then(r=>{const v=JSON.parse(r.base64Encoded?Buffer.from(r.body,'base64').toString('utf8'):r.body);write(q.name+'-response.json',v);responses.set(q.name,v)}));}
 };
 await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Network.enable');await cdp('Page.navigate',{url:origin+'/ask.html'});await until("!!document.querySelector('#ask-question')&&!document.querySelector('#ask-question').disabled");check('normal-Preguntar-entry',true);
 const p=await query('positive','¿Qué es Aurora?'),a=p.response.turn.answer??'',c=p.response.result.claims??[];
 check('real-answer-keeps-category-and-two-independent-details',/recubrimiento acuoso/i.test(a)&&/pigmento azul/i.test(a)&&/fibra vegetal/i.test(a)&&c.length>=3);
 check('evidence-spans-two-source-documents',new Set(p.response.turn.citations.map(x=>x.unitPath)).size===2);
 check('natural-paragraph-names-subject-once',!/[\r\n]/.test(a)&&(a.match(/Aurora/gi)||[]).length===1);
 check('neighbor-and-nonexistent-figure-not-borrowed',!/Nubelia|cobre/i.test(a)&&!await ev("!!document.querySelector('.ask-turn:first-child img')"));
 check('generated-content-rendered-directly',await ev("document.querySelector('.ask-turn:first-child .ask-answer').innerText.includes('pigmento')"));
 await ev("document.querySelector('.ask-sources button').click();true");await until("document.querySelector('.ask-source-detail:not([hidden])')?.innerText.includes('Aurora')");check('literal-citation-opens',await ev("document.querySelector('.ask-source-detail:not([hidden])').innerText.includes('Aurora')"));
 await query('absent','¿Qué es ZZXQVP?');check('absent-no-invention-or-residual-answer',!responses.get('absent').turn.answer&&!await ev("!!document.querySelector('.ask-turn:first-child .ask-answer,.ask-turn:first-child img')"));
 const revoked=await ev("(async()=>{const r=await fetch('/test/revoke',{method:'POST'});return r.status})()");check('fixture-source-revoked',revoked===200);
 await ev(`[...document.querySelectorAll('.ask-sessions li')].find(li=>li.dataset.sessionId===${JSON.stringify(positiveSession)}).querySelector('button').click();true`);await until("!!document.querySelector('.ask-withheld')");check('revocation-withholds-saved-narrative',!await ev("!!document.querySelector('.ask-turn:first-child .ask-answer,.ask-turn:first-child img')"));
 const history=await ev(`(async()=>await(await fetch('/api/sessions/'+${JSON.stringify(positiveSession)})).json())()`);check('revoked-citation-redacted-authorized-source-retained',history.turns[0].withheld&&history.turns[0].citations.some(c=>c.withheld)&&history.turns[0].citations.filter(c=>!c.withheld).every(c=>c.unitPath==='other.md'));
 const denied=p.response.turn.citations.find(c=>c.unitPath==='guide.md');check('revoked-direct-evidence-rejected',(await fetch(origin+'/api/evidence/'+encodeURIComponent(denied.resultId)+'/'+encodeURIComponent(denied.id))).status!==200);
 check('browser-stays-on-fixture-origin',traffic.every(Boolean));await Promise.all(replies);write('result.json',{passed:checks.length,realModel:true,deterministicFixtureEmbeddings:true,syntheticSource:true,answer:a,citations:p.response.turn.citations.length,claims:c.length,browser:await cdp('Browser.getVersion')});
 }catch(e){write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close()}if(browser&&browser.exitCode===null){browser.kill();await new Promise(r=>browser.once('exit',r))}write('closed.json',{browserClosed:true})}
})();
