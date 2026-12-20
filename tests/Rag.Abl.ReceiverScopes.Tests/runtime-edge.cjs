'use strict';
module.exports=async function({cfg,get,auth,write,ev,until,check,cdp,out}){
 const fs=require('fs'),path=require('path');
 const query='/api/managed-code/own/revisions/'+cfg.snapshotId+'/runtime-observations?generation='+cfg.generation+'&runId=normal';
 const live=await get(query),v=JSON.parse(live.text),observed=v.runs[0].calls[0];write('runtime-api.json',v);
 check('runtime-exact-sealed-dossier-system-gates',v.dossier.dossierId===cfg.dossierId&&v.dossier.staticCompletedStages===4&&v.dossier.laboratoryDispatches===8&&v.dossier.laboratoryDatasetReferences===8);
 check('runtime-native-call-linked-to-original-source',live.status===200&&observed.originalCallerLine===28&&observed.staticCallEvidenceId&&observed.instance.stages.length===8);
 check('runtime-dataset-reference-and-copy-boundary',observed.instance.dataset.state==='ObservedReferenceSubset'&&observed.instance.dataset.callerInstance===observed.instance.dataset.calleeInstance&&observed.instance.dataset.outerBoundary==='DifferentObservedOuterInstance; explicit BY-VALUE formal'&&observed.instance.dataset.citations.length===3&&observed.instance.dataset.outerMarkerSha256&&observed.instance.dataset.outerDriverSha256);
 check('runtime-anonymous-denied',(await get(query,'')).status===401);check('runtime-other-source-denied',(await get(query,auth.denied)).status===403);
 check('runtime-stale-generation-denied',(await get(query.replace('generation='+cfg.generation,'generation='+(cfg.generation+1)))).status!==200);
 check('runtime-path-and-parameters-not-leaked',!live.text.includes(cfg.scope)&&!live.text.includes('4402.02')&&(!observed.instance.dataset.schema?!live.text.includes('Customer.Name'):true));
 await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver ejecuciones observadas').click();true");await until("[...document.querySelectorAll('button')].some(b=>b.textContent==='Mostrar sesión')");
 const selectRun=async id=>{await ev(`(()=>{const l=[...document.querySelectorAll('label')].find(l=>l.firstChild?.textContent==='Sesión de laboratorio'),s=l.querySelector('select');s.value=${JSON.stringify(id)};s.dispatchEvent(new Event('change'));[...document.querySelectorAll('button')].find(b=>b.textContent==='Mostrar sesión').click();return true})()`);await until(`document.querySelector('#code-body').innerText.includes('Observación ${id} ·')`)};
 await selectRun('normal');check('Edge-eight-ordered-stages-and-static-unknown',await ev("document.querySelector('#code-body').innerText.includes('Etapas acreditadas: 8')&&document.querySelector('#code-body').innerText.includes('identidad estática desconocida; contrato DATASET pendiente.')"));
 check('Edge-sealed-dossier-counts-visible',await ev("document.querySelector('#code-body').innerText.includes('Etapas estáticas: 4 · invocaciones de laboratorio: 8 · vínculos DATASET observados: 8')"));
 check('Edge-dataset-subset-not-static-shape',await ev("document.querySelector('#code-body').innerText.includes('ObservedReferenceSubset')")&&(observed.instance.dataset.schema?await ev("document.querySelector('#code-body').innerText.includes('CompatibleNativeCompiledSchema')"):await ev("document.querySelector('#code-body').innerText.includes('UnknownShape; no static contract promotion')")));
 if(observed.instance.dataset.schema){
  check('runtime-schema-map-counts',v.dossier.compatibleNativeSchemas===8&&v.dossier.effectiveBufferMaps===24);
  check('Edge-schema-source-declarations-visible',await ev("document.querySelector('#code-body').innerText.includes('Esquema y mapa efectivo')&&document.querySelector('#code-body').innerText.includes('Declaración OrderEntity.p')"));
  await ev("[...document.querySelectorAll('summary')].find(s=>s.textContent.startsWith('ttOline · ObservedEffectiveMapOnly')).parentElement.open=true;true");
  check('Edge-default-map-valid-with-unknown-pairlist',await ev("document.querySelector('#code-body').innerText.includes('ttOline.ExtendedPrice ← OrderLine.ExtendedPrice · CompleteMapDefault')&&document.querySelector('#code-body').innerText.includes('Unknown; default complete map remains usable')"));
  await ev("[...document.querySelectorAll('summary')].find(s=>s.textContent.startsWith('ttOrder · ObservedEffectiveMapOnly')).parentElement.open=true;true");
  check('Edge-explicit-name-map',await ev("document.querySelector('#code-body').innerText.includes('ttOrder.CustName ← Customer.Name · ExplicitPairlist')"));
 }
 if(observed.instance.callbacks){check('runtime-six-accumulations',v.dossier.observedAccumulators===6);check('Edge-callback-body-and-parent',await ev("document.querySelector('#code-body').innerText.includes('ObservedTemporaryAccumulatorWithinParent')&&document.querySelector('#code-body').innerText.includes('términos 6')&&document.querySelector('#code-body').innerText.includes('línea original de invocación no acreditada')"));}
 if(observed.instance.callbacks){
  const explanation=observed.instance.callbacks[0].explanation;
  check('runtime-explanation-derived-not-oracle-total',explanation?.claims.length===4&&!JSON.stringify(explanation).includes('4402.02'));
  check('Edge-explanation-claims-are-visible',await ev(`(()=>{const s=document.querySelector('.runtime-deterministic-explanation');return s&&${JSON.stringify(explanation?.claims.map(c=>c.text))}.every(t=>s.innerText.includes(t))})()`));
  await ev("(()=>{const s=document.querySelector('.runtime-deterministic-explanation'),d=s.querySelector('details');d.open=true;s.querySelector('h5').scrollIntoView({block:'center',behavior:'instant'});return true})()");
  write('normal-explanation-geometry.json',await ev("document.querySelector('.runtime-deterministic-explanation h5').getBoundingClientRect().toJSON()"));
  await until("(()=>{const r=document.querySelector('.runtime-deterministic-explanation h5').getBoundingClientRect();return r.top>=0&&r.bottom<innerHeight})()");
  check('Edge-parent-selection-source-clause-opened',await ev("document.querySelector('.runtime-deterministic-explanation details[open] pre').innerText==='FOR EACH ttOline WHERE ttOline.OrderNum = ttOrder.OrderNum:'"));
  write('normal-explanation.json',{text:await ev("document.querySelector('.runtime-deterministic-explanation').innerText"),explanation});
  fs.writeFileSync(path.join(out,'normal-explanation.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
  await ev("(()=>{const s=[...document.querySelectorAll('summary')].find(s=>s.textContent.includes('cuerpo fuente'));s.parentElement.open=true;s.scrollIntoView({block:'center',behavior:'instant'});return true})()");
  await until("[...document.querySelectorAll('details[open] pre')].some(p=>p.innerText.includes('dTotal = dTotal + ttOline.ExtendedPrice.'))");
  check('Edge-callback-source-body-opened',true);
  fs.writeFileSync(path.join(out,'runtime-callback.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
 await ev("(()=>{const s=[...document.querySelectorAll('summary')].find(s=>s.textContent.startsWith('OrderSource.p:13'));s.parentElement.open=true;return true})()");
 check('Edge-dataset-formal-source-content-visible',await ev("[...document.querySelectorAll('details[open] pre')].some(p=>p.innerText.includes('INPUT-OUTPUT PARAMETER DATASET')&&p.innerText.includes('FOR dsOrder.'))"));
 await ev("[...document.querySelectorAll('h4')].find(h=>h.textContent.startsWith('Observación normal')).scrollIntoView({block:'center',behavior:'instant'});true");
 check('Edge-runtime-heading-in-viewport',await ev("(()=>{const r=[...document.querySelectorAll('h4')].find(h=>h.textContent.startsWith('Observación normal')).getBoundingClientRect();return r.top>=0&&r.top<innerHeight})()"));
 fs.writeFileSync(path.join(out,'runtime-session.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await ev("[...document.querySelectorAll('h5')].find(h=>h.textContent.startsWith('DATASET')).scrollIntoView({block:'center',behavior:'instant'});true");
 await until("(()=>{const r=[...document.querySelectorAll('h5')].find(h=>h.textContent.startsWith('DATASET')).getBoundingClientRect();return r.top>=0&&r.bottom<=innerHeight})()");
 check('Edge-dataset-heading-in-viewport',true);
 fs.writeFileSync(path.join(out,'runtime-dataset.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await ev("[...document.querySelectorAll('button')].find(b=>b.textContent==='Ver llamada en fuente').click();true");await until("document.querySelector('#code-evidence-body')?.innerText.includes('RUN fetchOrder IN hSourceProc')");check('Edge-real-callsite-citation-opened',true);
 write('runtime-rendered.json',await ev("document.querySelector('#code-body').innerText"));fs.writeFileSync(path.join(out,'runtime.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 await selectRun('instances');check('Edge-two-instances-three-invocations',await ev("document.querySelector('#code-body').innerText.split('Etapas acreditadas: 8').length===4"));
 await selectRun('reassign');check('Edge-reassignment-visible',await ev("document.querySelector('#code-body').innerText.includes('Propietario al crear:')&&document.querySelector('#code-body').innerText.includes('llamador actual:')"));
 await selectRun('noinit');check('Edge-uninitialized-explicit-no-observation',await ev("document.querySelector('#code-body').innerText.includes('NoObservedDispatch')&&document.querySelector('#code-body').innerText.includes('No hay entradas admitidas de llamada')&&!document.querySelector('#code-body').innerText.includes('Instancia observada de esta ejecución:')"));
 if(observed.instance.callbacks){
  await selectRun('absent');
  check('Edge-absent-callback-not-zero-and-no-stale-terms',await ev("document.querySelector('#code-body').innerText.includes('Sin callback observado en este padre capturado. No acredita suma cero ni ausencia global.')&&!document.querySelector('#code-body').innerText.includes('ObservedTemporaryAccumulatorWithinParent')"));
  check('Edge-absent-explanation-abstains-without-positive-residue',await ev("(()=>{const s=document.querySelector('.runtime-deterministic-explanation');return s.innerText.includes('No se puede afirmar un total, ni siquiera cero.')&&!s.querySelector('details')&&!s.innerText.includes('6 términos')})()"));
  write('absent-explanation.json',{text:await ev("document.querySelector('.runtime-deterministic-explanation').innerText")});
  await ev("document.querySelector('.runtime-deterministic-explanation h5').scrollIntoView({block:'center',behavior:'instant'});true");
  await until("(()=>{const r=document.querySelector('.runtime-deterministic-explanation h5').getBoundingClientRect();return r.top>=0&&r.bottom<innerHeight})()");
  fs.writeFileSync(path.join(out,'absent-explanation.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 }
 write('runtime-final-selection.json',await ev("document.querySelector('#code-body').innerText"));
 fs.writeFileSync(path.join(out,'runtime-final-selection.png'),Buffer.from((await cdp('Page.captureScreenshot',{format:'png'})).data,'base64'));
 return query;
};
