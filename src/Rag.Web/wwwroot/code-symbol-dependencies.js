"use strict";
function showCodeSymbolDependencies(host,params,revision,signal,symbolId){
 const panel=element("section",null,"panel"),status=element("p"),output=element("div"),direction=element("select"),depth=element("input");depth.type="number";depth.min=1;depth.max=32;depth.value="8";
 for(const [v,t] of [["incoming","Quién puede llamar a este símbolo"],["outgoing","Qué puede llamar este símbolo"]]){const o=element("option",t);o.value=v;direction.append(o);}direction.value="incoming";let busy=false;
 const run=codeButton("Recorrer llamadas transitivas",()=>void read(),false);panel.append(element("h3","Dependencias transitivas de llamadas"),direction,element("label","Profundidad máxima"),depth,run,status,output);host.append(panel);
 async function read(){if(busy||signal.aborted)return;const maxDepth=Number(depth.value),dir=direction.value;if(!Number.isInteger(maxDepth)||maxDepth<1||maxDepth>32){status.textContent="Profundidad entre 1 y 32.";return;}busy=true;run.disabled=direction.disabled=depth.disabled=true;output.replaceChildren();
 try{const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/symbols/"+encodeURIComponent(symbolId)+"/dependencies",params,{generation:revision.generation,direction:dir,maxDepth,maxNodes:50}),{signal});if(signal.aborted)return;
 if(r.snapshotId!==revision.id||r.generation!==revision.generation||r.symbolId!==symbolId||r.direction!==dir)throw new Error("Recorrido de otro símbolo o revisión.");
 status.textContent=`${r.nodes.length} símbolos; ${r.relations.length} relaciones. Recorrido ${r.traversalComplete?"completo en el mapa":"limitado"}; sin destino ${r.unresolved}; no legibles ${r.hidden}; frontera ${r.frontier.length}. ${r.scopeStatement}`;
 for(const n of r.nodes){const card=element("article",null,"code-card");card.append(codeLink(`${n.symbol.name} (${n.symbol.unit})`,{...params,symbol:n.symbol.id,relationPage:null}),element("p",`Profundidad ${n.depth}; predecesor ${n.parentId??"origen"}`,"compact"));if(n.viaEvidenceId)card.append(cite(n.viaEvidenceId,"Ver cita del paso"));output.append(card);}
 for(const edge of r.relations){const d=element("details");d.append(element("summary",`${edge.kind}: ${edge.targetName??"destino desconocido"}`),cite(edge.evidenceId,"Ver cita de llamada"));output.append(d);}
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)run.disabled=direction.disabled=depth.disabled=false;}}
 function cite(id,label){return codeButton(label,()=>{if(!signal.aborted)codeOpenEvidence({id,snapshotId:revision.id},params,revision,signal);},false);}
}
