'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict');
const {describeTurn}=require('../../src/Rag.Web/wwwroot/ask-view.js');
test('no lexical anchor uses scoped message, not global absence',()=>{
 const r=describeTurn({state:'Completed',status:'NoVerifiedMatch',message:'No se recuperaron coincidencias verificables.',citations:[]});
 assert.equal(r.state,'none');assert.equal(r.title,'No se recuperaron coincidencias verificables.');assert.deepEqual(r.citations,[]);
});
test('outage remains explicit even without a passage',()=>{
 const r=describeTurn({state:'Completed',status:'EvidenceOnly',message:'No se pudo redactar una respuesta.',citations:[]});assert.equal(r.title,'No se pudo redactar una respuesta.');assert.equal(r.answer,null);
});
test('partial passages keep citations and qualification',()=>{
 const r=describeTurn({state:'Completed',status:'PartialMatches',message:'Coincidencias parciales.',citations:[{unitPath:'own.md',id:'e',resultId:'r',text:'Literal'}]});assert.equal(r.title,'Coincidencias parciales.');assert.equal(r.citations.length,1);assert.equal(r.answer,null);
});
test('semantic-only candidates remain unverified, with their review hint',()=>{
 const r=describeTurn({state:'Completed',status:'UnverifiedMatches',message:'Sin evidencia suficiente para responder.',citations:[{id:'e',resultId:'r',unitPath:'own.md',text:'Automóvil',queryWordMatch:false}]});
 assert.equal(r.state,'unverified');assert.equal(r.answer,null);assert.equal(r.citations[0].queryWordMatch,false);
});
