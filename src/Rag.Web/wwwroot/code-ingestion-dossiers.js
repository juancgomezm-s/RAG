"use strict";
async function showCodeIngestionDossiers(host,params,revision,signal){
 const panel=element("section",null,"panel"),status=element("p","Leyendo expedientes…"),list=element("div"),detail=element("div");status.setAttribute("role","status");
 panel.append(element("h3","Expedientes de candidatos de ingesta"),element("p","Solo lectura de esta revisión: abrir no genera ni reanuda análisis. Candidatos estructurales, no reglas confirmadas. La generación Web permanece deshabilitada."),status,list,detail);host.replaceChildren(panel);
 const labels={Candidates:"Completo · con candidatos",NoCandidatesInScope:"Vacío en el alcance analizado",Partial:"Parcial",Failed:"Fallido",Cancelled:"Cancelado"};let serial=0;
 const url=(suffix,q={})=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/ingestion-dossiers"+suffix,params,{generation:revision.generation,...q});
 const cite=(citation,parent)=>parent.append(codeButton("Ver cita original",()=>{if(!signal.aborted)codeOpenEvidence({id:citation.evidenceId,resultId:revision.id},params,signal);},false));
 try{const catalog=await api(url(""),{signal});if(signal.aborted)return;
  if(catalog.snapshotId!==revision.id||catalog.generation!==revision.generation||catalog.profileId!==revision.profileId||catalog.readOnly!==true)throw Error("Catálogo de otra revisión o perfil.");
  status.textContent=catalog.total?`${catalog.items.length}/${catalog.total} expedientes conservados.${catalog.truncated?" Catálogo limitado a 100; no representa cobertura completa.":""}`:"No generado: no hay expediente conservado para esta revisión. No significa que no existan reglas.";
  for(const item of catalog.items){const row=element("article",null,"code-card");row.append(element("p",`${labels[item.state]??"Estado no reconocido"} · ${item.id}`),codeButton("Abrir expediente",async()=>{
   const request=++serial;detail.replaceChildren();try{const d=await api(url("/"+encodeURIComponent(item.id),{profileId:catalog.profileId}),{signal});if(signal.aborted||request!==serial)return;
    if(d.id!==item.id||d.snapshotId!==revision.id||d.profileId!==catalog.profileId||d.generation!==revision.generation||d.version!=="rule-candidate-ingestion/1"||!labels[d.state])throw Error("Expediente ajeno, obsoleto o incompatible.");
    detail.append(element("h4",labels[d.state]),element("p",`Contrato ${d.version}; revisión ${d.snapshotId}; perfil ${d.profileId}.`),element("p",(d.reasons??[]).join(", ")));
    if(!d.report){detail.append(element("p","Sin reporte de candidatos conservado; no interpretar como vacío válido."));return;}
    detail.append(element("p",d.report.scopeStatement),element("p",`Reporte ${d.report.version}; candidatos ${d.report.candidates.length}.`));
    for(const c of d.report.candidates){const card=element("article",null,"code-card");card.append(element("h4",c.unitPath),element("p",`Estado candidato: ${c.state}; guardas textuales: ${c.guards.length}.`));
     for(const [name,fact] of [["Condición",c.condition],["Acción",c.action]]){card.append(element("p",`${name} · ${fact.state}: ${fact.summary??"Desconocido"}`));for(const citation of fact.citations){card.append(element("pre",citation.text??"Texto no conservado"));cite(citation,card);}}detail.append(card);}
   }catch(e){if(!signal.aborted&&request===serial){detail.replaceChildren();detail.append(element("p",e.message));}}
  },false));list.append(row);}
 }catch(e){if(!signal.aborted)status.textContent=e.message;}
}
