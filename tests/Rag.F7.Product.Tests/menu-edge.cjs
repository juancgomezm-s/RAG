'use strict';
// Installed Edge, isolated profile, fixture-enabled QA server only. Never use the user deployment.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const [origin,out]=process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)||['5079','5197'].includes(new URL(origin).port))throw Error('Use an isolated loopback QA port');
if(fs.existsSync(out))throw Error('Use a new evidence directory');fs.mkdirSync(out,{recursive:true});
const requests=[];let override=null;const checks=[],errors=[];let browser,ws,seq=0;const pending=new Map();
const write=(n,v)=>fs.writeFileSync(path.join(out,n),JSON.stringify(v,null,2));
const check=(name,pass)=>{checks.push({name,pass:!!pass});write('checks.json',checks);if(!pass)throw Error(name);};
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const cdp=(method,params={})=>new Promise((resolve,reject)=>{const id=++seq,t=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout'));},120000);pending.set(id,{resolve:v=>{clearTimeout(t);resolve(v)},reject:e=>{clearTimeout(t);reject(e)}});ws.send(JSON.stringify({id,method,params}));});
const ev=async expression=>{const r=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description??r.exceptionDetails.text);return r.result.value;};
const until=async test=>{for(let i=0;i<300;i++){if(await ev(test))return;await wait(100);}throw Error('UI timed out: '+test);};
const shot=async n=>{const x=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(out,n+'.png'),Buffer.from(x.data,'base64'));};
const clickText=async (selector,text)=>ev(`(()=>{const b=[...document.querySelectorAll(${JSON.stringify(selector)})].find(b=>b.textContent===${JSON.stringify(text)});if(!b)throw Error('Missing control');b.click();return true})()`);
(async()=>{try{
 let input='';for await(const chunk of process.stdin)input+=chunk;const tokens=JSON.parse(input);
 const profile=path.join(out,'edge-profile');
 const edge=path.join(process.env['ProgramFiles(x86)']||'C:/Program Files (x86)','Microsoft/Edge/Application/msedge.exe');
 browser=cp.spawn(edge,['--headless=new','--auth-server-allowlist=127.0.0.1','--no-first-run','--no-default-browser-check','--remote-debugging-port=0','--remote-debugging-address=127.0.0.1','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'});
 let active;for(let i=0;i<100;i++){active=path.join(profile,'DevToolsActivePort');if(fs.existsSync(active))break;await wait(100);}
 const port=fs.readFileSync(active,'utf8').split('\n')[0],tabs=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();
 ws=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((r,j)=>{ws.onopen=r;ws.onerror=j;});
 ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);pending.delete(m.id);if(p)m.error?p.reject(Error(m.error.message)):p.resolve(m.result);}else if(m.method==='Fetch.requestPaused'){void cdp('Fetch.fulfillRequest',{requestId:m.params.requestId,responseCode:200,responseHeaders:[{name:'Content-Type',value:'application/json'}],body:Buffer.from(JSON.stringify(override)).toString('base64')}).catch(e=>errors.push(String(e)));}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);else if(m.method==='Network.requestWillBeSent'){const u=new URL(m.params.request.url);if(u.protocol==='http:'||u.protocol==='https:')requests.push({origin:u.origin,path:u.pathname});}};
 await cdp('Network.enable');await cdp('Page.enable');await cdp('Runtime.enable');await cdp('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});

 const go=async route=>{await cdp('Page.navigate',{url:origin+route});await until("!!document.querySelector('#product-rail nav a')");};
 const labels=()=>ev("[...document.querySelectorAll('#product-rail nav a')].map(a=>a.textContent)");
 const same=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
 const enter=async selector=>{await ev(`document.querySelector(${JSON.stringify(selector)}).focus();true`);await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Enter',code:'Enter',windowsVirtualKeyCode:13});};
 for(const mobile of [false,true]){
  await cdp('Emulation.setDeviceMetricsOverride',{width:mobile?390:1440,height:mobile?844:1000,deviceScaleFactor:1,mobile});
  for(const role of ['reader','contributor','administrator']){
   await cdp('Network.setExtraHTTPHeaders',{headers:tokens[role]?{Authorization:'Bearer '+tokens[role]}:{}});
   await go('/ask.html');
   const expected=role==='reader'?['Preguntar']:role==='contributor'?['Preguntar','Documentos']:['Preguntar','Documentos','Administración'];
   check(role+'-primary-'+mobile,same(await labels(),expected));
   check(role+'-ask-current-'+mobile,await ev("document.querySelector('#product-rail [aria-current=page]').getAttribute('href')==='/ask.html'"));
   await go('/admin.html');await until("document.querySelector('#administration-options').children.length>0");
   check(role+'-management-links-'+mobile,await ev("document.querySelectorAll('#administration-options a').length")===(role==='administrator'?4:0));
   check(role+'-no-overflow-'+mobile,await ev("document.documentElement.scrollWidth<=innerWidth"));
   if(role!=='administrator')check(role+'-no-maintenance-'+mobile,await ev("document.querySelector('#administration-maintenance').hidden"));
   else{
    await shot(mobile?'administracion-mobile':'administracion-desktop');
    check('admin-current-'+mobile,await ev("document.querySelector('#product-rail [aria-current=page]').getAttribute('href')==='/admin.html'"));
    for(const route of ['/settings.html','/connect.html']){
     await enter('#administration-options a[href="'+route+'"]');await until("location.pathname==="+JSON.stringify(route)+"&&!!document.querySelector('#product-rail [aria-current=page]')");
     check('old-route-current-'+route+'-'+mobile,await ev("document.querySelector('#product-rail [aria-current=page]').getAttribute('href')==='/admin.html'"));
     check('old-route-function-'+route+'-'+mobile,await ev(route==='/settings.html'?"!!document.querySelector('#ui-product')":"document.body.innerText.includes('Claude Code')"));
     // Tab through the real navigation, then follow its parent with Enter.
     await ev("document.querySelector('#product-rail a[href=\"/ask.html\"]').focus();true");
     let tabbed=false;for(let i=0;i<5;i++){await cdp('Input.dispatchKeyEvent',{type:'keyDown',key:'Tab',code:'Tab',windowsVirtualKeyCode:9});await cdp('Input.dispatchKeyEvent',{type:'keyUp',key:'Tab',code:'Tab',windowsVirtualKeyCode:9});if(await ev("document.activeElement.getAttribute('href')==='/admin.html'")){tabbed=true;break;}}
     check('keyboard-tab-parent-'+route+'-'+mobile,tabbed);await enter('#product-rail a[href="/admin.html"]');await until("location.pathname==='/admin.html'&&document.querySelectorAll('#administration-options a').length===4");
    }
   }
  }
 }
 // Presentation-only capability combinations; authentication and negative API checks are separate real server tests.
 await cdp('Network.setExtraHTTPHeaders',{headers:{Authorization:'Bearer '+tokens.reader}});
 await cdp('Fetch.enable',{patterns:[{urlPattern:origin+'/api/product',requestStage:'Request'}]});
 for(let mask=0;mask<16;mask++){
  override={can:{ask:true,documents:false,configure:!!(mask&1),connect:!!(mask&2),advanced:!!(mask&4),maintain:!!(mask&8)},user:{identity:true,name:'Fixture de capacidades'},settings:{}};
  await go('/admin.html');await until("document.querySelector('#administration-options').children.length>0");
  const hrefs=await ev("[...document.querySelectorAll('#administration-options a')].map(a=>a.getAttribute('href'))");
  const expected=[['/settings.html',1],['/upkeep.html',8],['/connect.html',2],['/index.html',4]].filter(([,bit])=>mask&bit).map(([href])=>href);
  check('independent-capabilities-'+mask,same(hrefs,expected));
  check('partial-role-has-hub-'+mask,(await labels()).includes('Administración')===(mask!==0));
  if(mask===2||mask===4){await shot('partial-'+mask);check('partial-never-sends-to-settings-'+mask,!hrefs.includes('/settings.html')&&await ev("location.pathname==='/admin.html'"));}
 }
 await cdp('Fetch.disable');
 write('result.json',{passed:checks.length,browser:await cdp('Browser.getVersion'),viewports:['1440x1000','390x844 emulated'],realRoles:"reader/contributor Bearer, administrator Windows Negotiate",partialCapabilities:'presentation only; /api/product intercepted in own fixture host',physicalMobile:false});console.log(JSON.stringify({passed:checks.length}));
}catch(e){try{await shot('failure');write('failure-state.json',{body:await ev('document.body.innerText')});}catch{}write('failure.json',{error:String(e.stack)});console.error(String(e));process.exitCode=1;}finally{if(ws){try{await cdp('Browser.close')}catch{}ws.close();}if(browser&&browser.exitCode===null)browser.kill();}})();
