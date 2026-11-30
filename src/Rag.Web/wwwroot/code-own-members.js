"use strict";
function renderOwnMemberPanel(host,context,params,revision,signal){
 const panel=element("details",null,"code-own-member-panel code-discovery-section"),status=element("p","Consulta explícita de solo lectura; no prepara hipótesis.","compact muted"),units=element("select"),output=element("div");
 panel.append(element("summary","Miembros propios: referencias nominales"),element("p","No demuestra ejecución ni perfil efectivo. No busca miembros heredados; los casos inciertos conservan su incertidumbre.","badge warning"));
 status.setAttribute("aria-live","polite");units.setAttribute("aria-label","Unidad con miembros propios");
 let busy=false,catalog=null,report=null,page=0;
 const url=(suffix,q={})=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/own-member-references"+suffix,params,{generation:context.generation,...q});
 const identity=r=>r.snapshotId===context.snapshotId&&r.profileId===context.profileId&&r.generation===context.generation;
 const load=codeButton("Consultar unidades con miembros",()=>void work(()=>loadCatalog(0)),false);
 const back=codeButton("Unidades anteriores",()=>void work(()=>loadCatalog(catalog.offset-100)),false);
 const more=codeButton("Unidades siguientes",()=>void work(()=>loadCatalog(catalog.offset+100)),false);
 const read=codeButton("Consultar referencias nominales",()=>void work(async()=>{
   report=null;output.replaceChildren();const entry=catalog?.units.find(x=>x.dataResultId===units.value);if(!entry)return;
   const r=await api(url("",{structureResultId:entry.structureResultId,dataResultId:entry.dataResultId}),{signal});if(signal.aborted)return;
   if(!identity(r)||r.version!=="abl-own-member-references/1"||r.structureResultId!==entry.structureResultId||r.dataResultId!==entry.dataResultId
     ||r.runtimeVerified!==false||r.effectiveContextVerified!==false||!Array.isArray(r.scopes)||!Array.isArray(r.references)
     ||!Number.isSafeInteger(r.sourceAccesses)||!Number.isSafeInteger(r.excludedAccesses)||r.excludedAccesses<0||r.excludedAccesses+r.references.length!==r.sourceAccesses)throw new Error("Reporte ajeno o cobertura incompatible.");
   report=r;page=0;draw();
 }),false);
 async function loadCatalog(offset){
   catalog=null;report=null;units.replaceChildren();units.value="";output.replaceChildren();
   const r=await api(url("/catalog",{offset}),{signal});if(signal.aborted)return;
   if(!identity(r)||r.offset!==offset||r.take!==100||!Number.isSafeInteger(r.total)||r.total<0||!Array.isArray(r.units)||r.units.length>100
     ||r.units.some(x=>typeof x.unitPath!=="string"||typeof x.structureResultId!=="string"||typeof x.dataResultId!=="string"))throw new Error("Catálogo ajeno o inválido.");
   catalog=r;const placeholder=element("option","Selecciona unidad");placeholder.value="";units.append(placeholder);
   for(const entry of r.units){const option=element("option",entry.unitPath);option.value=entry.dataResultId;units.append(option);}units.value="";
   status.textContent=r.total?`Unidades ${r.units.length?offset+1:0}–${offset+r.units.length} de ${r.total}. Selecciona una unidad.`:"No hay pares actuales de estructura/datos completos con miembros propios. Esta vista no los construye.";
 }
 function sync(){load.disabled=busy;units.disabled=busy;back.disabled=busy||!catalog||catalog.offset===0;more.disabled=busy||!catalog||catalog.offset+100>=catalog.total;read.disabled=busy||!catalog||!units.value;}
 async function work(action){if(busy||signal.aborted)return;busy=true;sync();try{await action();}catch(e){report=null;output.replaceChildren();if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)sync();}}
 units.addEventListener("change",()=>{report=null;output.replaceChildren();status.textContent="Unidad cambiada; consulta sus referencias explícitamente.";sync();});
 const labels={OwnMemberCandidate:"Candidato a miembro propio",LocalShadowCandidate:"Candidato local: oculta el miembro",Ambiguous:"Ambiguo: no se eligió declaración",Unresolved:"Sin declaración propia/local",ContextUnknown:"Contexto desconocido: sin enlace confirmado"};
 function cite(id,label){return ruleCandidateEvidenceButton(id,revision,params,signal,label);}
 function draw(){
   output.replaceChildren();status.textContent=`${report.references.length} referencias simples de ${report.sourceAccesses} accesos; ${report.excludedAccesses} excluidos de esta cobertura. No es un inventario exhaustivo.`;
   output.append(element("p","Candidatos textuales, no enlaces de ejecución confirmados. CATCH, STATIC, includes o perfil desconocido pueden impedir el enlace.","badge warning"));
   const start=page*25;output.append(element("p",`${report.references.length?start+1:0}–${Math.min(start+25,report.references.length)} de ${report.references.length} referencias`,"compact"));
   for(const ref of report.references.slice(start,start+25)){
     const item=element("details"),scope=report.scopes.find(s=>s.id===ref.scopeId),owner=report.scopes.find(s=>s.id===scope?.parentId);
     item.append(element("summary",ref.name+" · "+(labels[ref.status]??"Estado no reconocido")),element("p",`${owner?.name??"Clase no determinada"} → ${scope?.name??"Ámbito desconocido"}`,"compact"),element("p",`Uso físico: byte ${ref.location.byteOffset}, longitud ${ref.location.byteLength}.`,"compact"),cite(ref.accessEvidenceId,"Abrir cita del uso"));
     if(scope?.headerEvidenceId)item.append(cite(scope.headerEvidenceId,"Abrir cabecera del método"));if(owner?.headerEvidenceId)item.append(cite(owner.headerEvidenceId,"Abrir cabecera de clase"));
     const declarations=ref.declarationEvidenceIds??[];
     if(!declarations.length)item.append(element("p","No hay enlace a una declaración confirmado por este reporte.","compact muted"));
     declarations.slice(0,20).forEach((id,i)=>item.append(cite(id,`Abrir declaración candidata ${i+1}`)));
     if(declarations.length>20)item.append(element("p",`Vista limitada a 20 de ${declarations.length} citas de declaraciones; ninguna elegida.`,"badge warning"));
     item.append(element("p",(ref.reasons??[]).join(" · "),"compact muted"));output.append(item);
   }
   const prev=codeButton("Referencias anteriores",()=>{if(signal.aborted)return;page--;draw();},false),next=codeButton("Referencias siguientes",()=>{if(signal.aborted)return;page++;draw();},false);
   prev.disabled=page===0;next.disabled=start+25>=report.references.length;output.append(prev,next);
   if(typeof renderOwnMemberExport==="function")renderOwnMemberExport(output,report,null,params,revision,signal);
   if(typeof renderOwnMemberProvenance==="function")renderOwnMemberProvenance(output,report,params,revision,signal);
 }
 panel.append(load,units,read,back,more,status,output);host.append(panel);sync();
}
