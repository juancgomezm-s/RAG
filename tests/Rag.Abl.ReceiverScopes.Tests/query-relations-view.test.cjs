'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const {describeTurn,citationPlace}=require('../../src/Rag.Web/wwwroot/ask-view.js');
test('a source proposal is deterministic even when a generator exists',()=>{
 const turn={state:'Completed',status:'ProposedRelation',message:'Explicación determinista; sin generación.',answer:'Una propuesta citada.',citations:[{resultId:'p',id:'e',unitPath:'own.p',text:'FIELD value AS DECIMAL.',code:{sourceId:'own'},contentVersionId:'a'.repeat(64)}]};
 const view=describeTurn(turn,{generation:true});assert.equal(view.state,'proposed');assert.match(view.title,/sin generación/);assert.equal(view.answer,turn.answer);assert.equal(view.citations[0].code.sourceId,'own');assert.match(citationPlace(view.citations[0]),/código/);
});
test('unknown and conflict do not get an affirmative paragraph',()=>{
 for(const message of ['No hay evidencia para esa regla.','Hay propuestas incompatibles.']){const v=describeTurn({state:'Completed',status:'EvidenceOnly',message,answer:null,citations:[]},{generation:true});assert.equal(v.answer,null);assert.equal(v.title,message);assert.deepEqual(v.citations,[]);}
});
test('runtime observation is explicitly deterministic; citeless absence is qualified',()=>{
 const seen=describeTurn({state:'Completed',status:'ObservedRelation',message:'Captura de laboratorio; sin generación.',answer:'Sólo esta ejecución.',citations:[]},{generation:true});assert.equal(seen.title,'Captura de laboratorio; sin generación.');assert.equal(seen.answer,'Sólo esta ejecución.');
 const absent=describeTurn({state:'Completed',status:'EvidenceOnly',message:'No hay callback; no se puede afirmar cero.',answer:null,citations:[]},{generation:true});assert.equal(absent.answer,null);assert.match(absent.title,/no se puede afirmar cero/);
});
