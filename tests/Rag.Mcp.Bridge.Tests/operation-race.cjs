'use strict';
// Deterministic DOM harness, not a browser. Transport deliberately ignores AbortSignal to exercise generation checks.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
class Node {
 constructor(tag){this.tag=tag;this.children=[];this.listeners={};this.attributes={};this.value='';this.disabled=false;this._text='';}
 append(...nodes){this.children.push(...nodes);if(this.tag==='select'&&!this.value)this.value=nodes.find(n=>n.tag==='option')?.value||'';}
 replaceChildren(...nodes){this.children=[];this._text='';this.append(...nodes);}
 setAttribute(k,v){this.attributes[k]=v;}
 addEventListener(k,fn){(this.listeners[k]??=[]).push(fn);}
 async dispatch(k){await Promise.all((this.listeners[k]||[]).map(fn=>fn({})));}
 querySelectorAll(tag){return this.children.flatMap(n=>[...(n.tag===tag?[n]:[]),...n.querySelectorAll(tag)]);}
 get textContent(){return this._text+this.children.map(n=>n.textContent).join(' ');}
 set textContent(v){this._text=String(v);this.children=[];}
}
const doc={createElement:t=>new Node(t),getElementById:()=>null,addEventListener:()=>{}};
const requests=[];
const context=vm.createContext({document:doc,AbortController,console,fetch:(_url,_options)=>new Promise((resolve,reject)=>requests.push({resolve,reject}))});
vm.runInContext(fs.readFileSync(path.join(__dirname,'../../src/Rag.Web/wwwroot/operations.js'),'utf8'),context);
const catalog={statement:'Synthetic only',operations:[{id:'synthetic.points',purpose:'Synthetic points',parameters:[{name:'customer'}],semantics:{unit:'points',aggregation:'sum',exclusions:'none'},freshnessMaxMinutes:5}]};
const result=(state,value)=>({state,sourceAsOfUtc:null,totals:value===undefined?[]:[{name:'Balance',value,unit:'points',citations:[]}],rows:[],semantics:{sourceCalculation:'Synthetic source'},responseSha256:'synthetic'});
let passed=0;const check=(name,fn)=>{fn();passed++;console.log('PASS '+name);};
(async()=>{
 const root=new Node('section');await context.startOperations(root,catalog);
 const customer=root.querySelectorAll('input').find(n=>n.name==='customer'),run=root.querySelectorAll('button').find(n=>n.textContent==='Consultar');
 customer.value='C001';await customer.dispatch('input');const first=run.dispatch('click');assert.equal(requests.length,1);
 customer.value='C004';await customer.dispatch('input');const second=run.dispatch('click');assert.equal(requests.length,2);
 requests[1].resolve({status:200,json:async()=>result('ConfirmedZero',0)});await second;
 check('second-response-renders-confirmed-zero',()=>assert.match(root.textContent,/Cero confirmado/));
 requests[0].resolve({status:200,json:async()=>result('Available',1300)});await first;
 check('late-first-response-cannot-replace-second',()=>{assert.match(root.textContent,/Cero confirmado/);assert.doesNotMatch(root.textContent,/1300/);});
 customer.value='C999';await customer.dispatch('input');const missing=run.dispatch('click');requests[2].resolve({status:200,json:async()=>result('NoRecords')});await missing;
 check('missing-record-does-not-claim-zero',()=>{assert.match(root.textContent,/Sin registros/);assert.doesNotMatch(root.textContent,/Cero confirmado/);});
 customer.value='C001';await customer.dispatch('input');const failed=run.dispatch('click');requests[3].reject(new Error('synthetic transport outage'));await failed;
 check('outage-is-explicit-without-stale-number',()=>{assert.match(root.textContent,/fuente no está disponible/);assert.doesNotMatch(root.textContent,/1300|Cero confirmado/);});
 check('query-action-reenabled-after-outage',()=>assert.equal(run.disabled,false));
 console.log(JSON.stringify({passed,failed:0,kind:'deterministic-DOM-not-browser'}));
})().catch(e=>{console.error(e);process.exitCode=1;});
