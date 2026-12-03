'use strict';
const assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const base=path.resolve(__dirname,'../../src/Rag.Web/wwwroot');
const {mcpClientConfiguration}=require(path.join(base,'mcp-setup.js'));
const {adminDestinations}=require(path.join(base,'admin-directory.js'));
let passed=0;
function check(name,fn){fn();passed++;console.log('PASS '+name);}
check('copyable-stdio-config-has-no-token-value',()=>{
 const value=mcpClientConfiguration('https://rag.example.test:5443','C:\\Apps\\RAG\\mcp\\Rag.Mcp.LocalReadOnly.exe','RAG_SERVICE_TOKEN');
 assert.deepEqual(value.mcpServers.rag.args,['--scope','personal-local','--rag-web','https://rag.example.test:5443','--token-env','RAG_SERVICE_TOKEN','--protocol','2025-11-25']);
 assert.equal('env' in value.mcpServers.rag,false);
});
for(const origin of ['http://192.0.2.1','https://user:pass@rag.example.test','https://rag.example.test/path','https://rag.example.test/?key=value','https://rag.example.test/#private'])
 check('reject-non-origin-'+passed,()=>assert.throws(()=>mcpClientConfiguration(origin,'bridge.exe','TOKEN')));
check('loopback-mode-retained',()=>assert.equal(mcpClientConfiguration('http://127.0.0.1:5079','bridge.exe','TOKEN').mcpServers.rag.args[3],'http://127.0.0.1:5079'));
check('variable-is-name-not-secret',()=>assert.throws(()=>mcpClientConfiguration('https://rag.example.test','bridge.exe','Bearer private token')));
check('all-directory-destinations-local-and-unique',()=>{
 assert.equal(new Set(adminDestinations.map(x=>x[0])).size,adminDestinations.length);
 for(const [,title,href,description,permission] of adminDestinations){assert.ok(title&&description&&permission);assert.ok((href.startsWith('/')&&!href.startsWith('//'))||href.startsWith('#'));
  assert.equal(new URL(href,'http://127.0.0.1').origin,'http://127.0.0.1');}
});
check('directory-reuses-each-existing-maintenance',()=>{
 const html=fs.readFileSync(path.join(base,'index.html'),'utf8');
 for(const type of ['documentos','codigo','repositorios','bases-remotas','conectores','inferencia','auditoria','estado']){
  assert.ok(adminDestinations.some(x=>x[2]==='/index.html#mantenimientos?tipo='+type));assert.ok(html.includes('data-maintenance-section="'+type+'"'));
 }
});
check('query-controls-preserved-without-default-advanced-form',()=>{
 const html=fs.readFileSync(path.join(base,'index.html'),'utf8');
 for(const id of ['mode','scope','query-terms','docx-row','save-review','submit'])assert.equal((html.match(new RegExp('id="'+id+'"','g'))||[]).length,1);
 assert.ok(html.includes('<details class="query-options">'));
 assert.ok(html.indexOf('id="federated-library-search"')<html.indexOf('<details class="query-options">'));
});
console.log(JSON.stringify({passed,failed:0,kind:'code-contracts-not-browser'}));
