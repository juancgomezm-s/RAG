"use strict";
function renderProjectedCandidatePanel(host, report, params, revision, signal) {
 const panel=element("details"), status=element("p","Selecciona un mapa vigente; esta consulta no prepara ni publica hipótesis."), maps=element("select"), output=element("div");
 panel.append(element("summary","Guardas proyectadas y procedencia de includes"));
 maps.setAttribute("aria-label","Mapa de includes para guardas proyectadas");
 status.setAttribute("aria-live","polite");
 let busy=false, catalog=null, selected=null, page=0;
 const root="/revisions/"+encodeURIComponent(revision.id), url=(suffix,q={})=>codeApiUrl(root+suffix,params,q);
 const refresh=codeButton("Consultar mapas de includes",()=>void work(async()=>{
   selected=null;output.replaceChildren();catalog=null;maps.replaceChildren();
   const c=await api(url("/includes-profile",{generation:report.generation}),{signal});
   if(signal.aborted)return;
   if(c.snapshotId!==report.snapshotId||c.generation!==report.generation||c.profileId!==report.profileId||!Array.isArray(c.maps))throw new Error("Catálogo ajeno al reporte.");
   catalog=c;const empty=element("option","Selecciona mapa");empty.value="";maps.append(empty);
   for(const map of c.maps){const o=element("option",map.id+(map.complete?" · completo":" · parcial"));o.value=map.id;maps.append(o);}maps.value="";
   status.textContent=c.maps.length?"Elige un mapa. El perfil efectivo permanece sin verificar."+(c.limited?" Catálogo limitado a 100 mapas.":""):"No hay mapas: construye primero la procedencia de includes.";
 }),false);
 const read=codeButton("Consultar guardas proyectadas",()=>void work(async()=>{
   selected=null;output.replaceChildren();const mapId=maps.value;
   if(!catalog?.maps.some(m=>m.id===mapId))return;
   const q={expectedReportId:report.id,includeMapId:mapId};if(report.memberAssignmentMapId)q.memberAssignmentMapId=report.memberAssignmentMapId;
   const r=await api(url("/exploration/"+encodeURIComponent(report.exploreResultId)+"/rule-candidates/projected",q),{signal});
   if(signal.aborted)return;
   if(r.version!=="projected-candidate-report/1"||r.baseReportId!==report.id||r.includeMapId!==mapId||r.snapshotId!==report.snapshotId||r.profileId!==report.profileId||r.generation!==report.generation||r.effectiveContextVerified!==false||!Array.isArray(r.candidates))throw new Error("Proyección ajena o contrato no admitido.");
   selected=r;page=0;draw();
 }),false);
 function sync(){refresh.disabled=busy||!report.complete;maps.disabled=busy;read.disabled=busy||!maps.value||!catalog||!report.complete;}
 async function work(action){if(busy||signal.aborted)return;busy=true;sync();try{await action();}catch(e){selected=null;output.replaceChildren();if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)sync();}}
 maps.addEventListener("change",()=>{selected=null;output.replaceChildren();sync();});
 function draw(){
   output.replaceChildren();status.textContent=(selected.complete?"Lectura completa. ":"Lectura parcial. ")+selected.scopeStatement;
   output.append(element("p","Perfil efectivo no verificado; rangos virtuales no son citas físicas.","badge warning"));
   for(const warning of selected.warnings??[])output.append(element("p",warning,"compact muted"));
   const start=page*25;output.append(element("p",`${selected.candidates.length?start+1:0}–${Math.min(start+25,selected.candidates.length)} de ${selected.candidates.length} candidatos`));
   for(const entry of selected.candidates.slice(start,start+25)){
     const card=element("details");card.append(element("summary",entry.candidate.key+" · "+entry.candidate.unitPath));
     if(!entry.occurrences.length)card.append(element("p","Sin ocurrencias proyectadas.","badge warning"));
     for(const occurrence of entry.occurrences.slice(0,100)){
       card.append(element("p",`${occurrence.rootPath} · offset virtual ${occurrence.virtualOffset} · ${occurrence.status}`));
       if(!occurrence.guards.length)card.append(element("p","Sin guardas declaradas; no demuestra ejecución incondicional."));
       for(const guard of occurrence.guards){
         card.append(element("p",`${guard.branch} · predicado virtual ${guard.predicate.byteOffset}+${guard.predicate.byteLength} · ${guard.hasOnlyPhysicalOrigins?"origen físico":"incluye origen generado"}`));
         for(const origin of guard.origins){
           card.append(element("p",`${origin.sourceUnitPath??"Segmento generado"} · byte ${origin.sourceByteOffset??"no físico"} · longitud ${origin.virtualLength}`,"compact muted"));
           if(origin.sourceUnitPath&&origin.sourceByteOffset!==null&&origin.sourceByteOffset!==undefined&&origin.sourceEvidenceId)
             card.append(ruleCandidateEvidenceButton(origin.sourceEvidenceId,revision,params,signal,"Abrir fuente de guarda (segmento contenedor)"));
         }
       }
     }
     if(entry.occurrences.length>100)card.append(element("p",`Vista limitada a 100 de ${entry.occurrences.length} ocurrencias.`,"badge warning"));output.append(card);
   }
   const prev=codeButton("Candidatos anteriores",()=>{if(signal.aborted)return;page--;draw();},false),next=codeButton("Candidatos siguientes",()=>{if(signal.aborted)return;page++;draw();},false);
   prev.disabled=page===0;next.disabled=start+25>=selected.candidates.length;output.append(prev,next);
 }
 panel.append(refresh,maps,read,status,output);host.append(panel);sync();
}
