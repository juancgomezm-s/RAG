"use strict";
async function showCodeReverseImpact(host,params,revision,target,signal){
 const panel=element("section",null,"panel"),status=element("p","Leyendo mapas vigentes…","compact muted"),controls=element("div",null,"code-actions"),output=element("div");
 status.setAttribute("role","status");panel.append(element("h3","Recorrido inverso · "+target.name),element("p","Entradas y operaciones candidatas por unidad; no ejecución ni ausencia global."),status,controls,output);host.replaceChildren(panel);
 const maps=element("select"),entries=element("select");maps.setAttribute("aria-label","Mapa de datos");entries.setAttribute("aria-label","Entradas candidatas");entries.multiple=true;entries.size=8;
 controls.append(element("label","Mapa de datos"),maps,element("label","Entradas (selección múltiple, máximo 100)"),entries);
 let catalog=null,epoch=0,busy=false;
 const url=(suffix,q)=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/reverse-impact"+suffix,params,{generation:revision.generation,schemaMapId:params.schemaMap,...q});
 function clear(){epoch++;output.replaceChildren();busy=false;run.disabled=!catalog?.maps.length;}
 function selectMap(){clear();entries.replaceChildren();const m=catalog.maps.find(m=>m.id===maps.value);for(const unit of m?.entries??[]){const o=element("option",unit);o.value=unit;entries.append(o);}status.textContent=`Unidades disponibles ${m?.entries.length??0}/${m?.entryTotal??0}. Seleccione entradas explícitas. ${catalog.scopeStatement}`;}
 function cite(id,parent,label="Ver cita original"){if(id)parent.append(codeButton(label,()=>{if(!signal.aborted)codeOpenEvidence({id,resultId:revision.id},params,signal);},false));}
 const run=codeButton("Consultar recorrido inverso",async()=>{
  if(busy||signal.aborted)return;const selected=Array.from(entries.selectedOptions).map(o=>o.value);if(!selected.length||selected.length>100){status.textContent="Seleccione entre 1 y 100 entradas.";return;}
  const request=++epoch,map=catalog.maps.find(m=>m.id===maps.value);busy=true;run.disabled=true;output.replaceChildren();status.textContent="Consultando…";
  try{const r=await api(url("",{dataMapId:map.id,profileId:catalog.profileId,targetId:target.id,entries:selected.join("\n")}),{signal});if(signal.aborted||request!==epoch)return;
   if(r.version!=="reverse-data-impact/1"||r.snapshotId!==revision.id||r.generation!==revision.generation||r.profileId!==catalog.profileId||r.dataMapId!==map.id||r.graphId!==map.graphId||r.targetId!==target.id)throw Error("Respuesta ajena a la revisión, perfil o selección.");
   status.textContent=r.candidates.length?`${r.candidates.length} operaciones candidatas. Cobertura global no demostrada.`:"Sin testigos para las entradas seleccionadas; cobertura insuficiente para afirmar ausencia.";
   output.append(element("p",r.scopeStatement,"compact muted"));if(r.truncated)output.append(element("p","Recorrido incompleto por presupuesto.","warning"));
   for(const p of r.candidates){const card=element("article",null,"code-card");card.append(element("h4",`${p.entryUnit} → ${p.accessUnit} · ${p.statement.operation} / ${p.access.role}`),element("p",`Certeza: ${p.certainty}; asociación: ${p.access.status}.`));
    cite(p.access.sourceEvidenceId,card,"Ver cita del acceso");cite(p.access.statementEvidenceId,card,"Ver cita de sentencia");
    if(!p.path.length)card.append(element("p","Acceso en la propia entrada (0 saltos)."));
    for(const edge of p.path){const step=element("div");step.append(element("p",`${edge.from} → ${edge.to} · ${edge.kind} · ${edge.binding}${edge.contextDependent?" · contexto incierto":""}`));cite(edge.evidenceId,step);card.append(step);}
    for(const guard of p.control.guards){card.append(element("p","Guarda textual: "+guard.branch));cite(guard.evidenceId,card,"Ver cita de guarda");}
    if(p.control.contextUnknown||p.control.truncated)card.append(element("p","Contexto de control desconocido o parcial."));output.append(card);}
   output.append(element("h4","Huecos de cobertura y vínculos no resueltos"));
   for(const gap of r.gaps){const row=element("div");row.append(element("p",`${gap.code}${gap.unitPath?" · "+gap.unitPath:""}`));cite(gap.evidenceId,row);output.append(row);}
   output.append(element("p","Entradas sin testigo (no ausencia): "+(r.entriesWithoutWitness.join(", ")||"ninguna")),element("p",`Ciclos registrados: ${r.knownCycles.length}.`));
  }catch(e){if(!signal.aborted&&request===epoch){output.replaceChildren();status.textContent=e.message;}}finally{if(request===epoch){busy=false;run.disabled=false;}}
 },true);controls.append(run);maps.addEventListener("change",selectMap);entries.addEventListener("change",clear);
 try{catalog=await api(url("/catalog",{}),{signal});if(signal.aborted)return;if(catalog.snapshotId!==revision.id||catalog.generation!==revision.generation||catalog.schemaMapId!==params.schemaMap||(revision.profileId&&catalog.profileId!==revision.profileId))throw Error("Catálogo ajeno a revisión/perfil.");
  if(!catalog.maps.length){status.textContent="Sin mapa de datos vigente para este esquema; cobertura no disponible. Prepare los datos en el flujo existente de Código.";return;}
  for(const m of catalog.maps){const o=element("option",m.id);o.value=m.id;maps.append(o);}maps.value=catalog.maps[0].id;selectMap();
 }catch(e){if(!signal.aborted){catalog=null;run.disabled=true;status.textContent=e.message;}}
}
