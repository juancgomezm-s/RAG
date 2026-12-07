"use strict";
const fs=require("fs"),path=require("path"),vm=require("vm");
class Element {
 constructor(tag,text,cls){this.tag=tag;this.textContent=text??"";this.className=cls??"";this.children=[];this.style={};this.events={};}
 append(...nodes){for(const n of nodes){this.children.push(n);n.parent=this;}}
 addEventListener(name,fn){this.events[name]=fn;}
 remove(){this.parent.children=this.parent.children.filter(n=>n!==this);}
}
const context={window:{},location:{origin:"http://127.0.0.1:1234"},URL};vm.createContext(context);
vm.runInContext(fs.readFileSync(path.join(__dirname,"../../src/Rag.Web/wwwroot/document-pdf-figures.js"),"utf8"),context);
const element=(...a)=>new Element(...a),walk=n=>[n,...n.children.flatMap(walk)],text=n=>walk(n).map(n=>n.textContent).join(" ");let opened=0;
const base={state:"Ready",label:"Producto ficticio",origin:{document:"own.pdf",page:4},citation:{resultId:"publication",id:"evidence"},figures:[{id:"own",page:4,caption:"Producto ficticio",imageUrl:"/api/evidence/publication/evidence/figures/own",sourceSha256:"a".repeat(64),figureSha256:"b".repeat(64),region:[0,0,100,100]}]};
function render(answer,compact=true){const area=element("div");context.window.renderSourcePageAnswer({area,answer,compact,element,isCurrent:()=>true,openEvidence:()=>opened++});return area;}
const rows=[];function check(name,pass){rows.push({name,pass:!!pass});console.log((pass?"PASS ":"FAIL ")+name);}
let a=render(base),nodes=walk(a),image=nodes.find(n=>n.tag==="img"),panel=a.children[0];
check("original-figure-inline-without-opening-citation",!!image&&opened===0);
check("figure-only-response-has-no-empty-card-instruction",!text(a).includes("No hay una ficha breve"));
check("figure-precedes-optional-citation-in-compact-response",panel.children.findIndex(n=>n.tag==="figure")<panel.children.findIndex(n=>n.tag==="button"));
check("configured-source-relative-image-url-preserved",image?.src===base.figures[0].imageUrl);
check("no-empty-compact-panel-without-body-or-figure",render({...base,figures:[]}).children.length===0);
a=render({...base,figures:[],fields:[{label:"Composición",text:"Componente de ensayo"}]});check("verified-facts-visible-without-click",text(a).includes("Componente de ensayo")&&opened===0);
check("external-image-does-not-create-empty-compact-panel",render({...base,figures:[{...base.figures[0],imageUrl:"https://untrusted.invalid/picture.png"}]}).children.length===0);
check("missing-authorization-citation-no-metadata-panel",render({...base,citation:null}).children.length===0);
a=render(base);image=walk(a).find(n=>n.tag==="img");image.events.error();check("failed-image-is-explicit-without-substitution",!walk(a).some(n=>n.tag==="img")&&text(a).includes("No se sustituye"));
a=render({...base,figures:[]},false);check("advanced-view-retains-explicit-no-facts-state",text(a).includes("No hay una ficha breve"));
const result={passed:rows.filter(r=>r.pass).length,total:rows.length,syntheticDom:true,browserRendering:false};if(process.argv[2]){fs.mkdirSync(process.argv[2],{recursive:true});fs.writeFileSync(path.join(process.argv[2],"checks.json"),JSON.stringify(rows,null,2));fs.writeFileSync(path.join(process.argv[2],"result.json"),JSON.stringify(result,null,2));}if(rows.some(r=>!r.pass))process.exitCode=1;
