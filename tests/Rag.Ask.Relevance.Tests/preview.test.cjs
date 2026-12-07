'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict');
const {previewPassage}=require('../../src/Rag.Web/wwwroot/ask-view.js');
test('PDF/Markdown soft lines are joined without merging paragraphs or lists',()=>{
 const value=previewPassage({unitPath:'guide.md',text:'LUMINARA®\nUna\nbebida\nficticia.\n\n- Primero\n- Segundo\n\n## Otro apartado\nUn\ntexto.'});
 assert.equal(value,'LUMINARA®\nUna bebida ficticia.\n\n- Primero\n- Segundo\n\n## Otro apartado\nUn texto.');
});
test('literal excerpt flags remain explicit and raw quote is unchanged',()=>{
 const c={unitPath:'guide.pdf',text:'Un texto original completo',preview:{text:'Información\nverificada.',prefixOmitted:true,suffixOmitted:true}};
 assert.equal(previewPassage(c),'… Información verificada. …');assert.equal(c.text,'Un texto original completo');
});
test('code indentation and non-document formats are preserved',()=>{
 const code='```abl\n  FIND FIRST Customer.\n\n  DISPLAY Customer.Name.\n```';
 assert.equal(previewPassage({unitPath:'guide.md',text:code}),code);
 assert.equal(previewPassage({unitPath:'data.csv',text:'a,b\n1,2'}),'a,b\n1,2');
});
test('revoked preview never yields text',()=>assert.equal(previewPassage({unitPath:'guide.md',withheld:true,text:'private',preview:{text:'private'}}),''));
test('legacy capped previews remain explicitly excerpts',()=>assert.ok(previewPassage({unitPath:'guide.md',text:'x'.repeat(600)}).endsWith(' …')));
