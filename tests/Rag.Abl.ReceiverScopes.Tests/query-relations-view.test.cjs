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
