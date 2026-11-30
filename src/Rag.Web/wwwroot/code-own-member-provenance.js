"use strict";
function renderOwnMemberProvenance(host,baseline,params,revision,signal){
 const panel=element("details"),select=element("select"),status=element("p","Opcional: consulta mapas existentes; no construye ni cambia el perfil."),output=element("div");
 panel.append(element("summary","Procedencia de includes /2 (opcional)"));select.setAttribute("aria-label","Mapa exacto de includes");status.setAttribute("aria-live","polite");
 let busy=false,maps=[],report=null,page=0;
 const url=(suffix,q={})=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/own-member-references/provenance"+suffix,params,{generation:baseline.generation,structureResultId:baseline.structureResultId,dataResultId:baseline.dataResultId,...q});
 const same=b=>b&&b.id===baseline.id&&b.snapshotId===baseline.snapshotId&&b.profileId===baseline.profileId&&b.generation===baseline.generation&&b.structureResultId===baseline.structureResultId&&b.dataResultId===baseline.dataResultId;
 const load=codeButton("Consultar mapas de procedencia",()=>void work(async()=>{
  maps=[];select.replaceChildren();select.value="";report=null;output.replaceChildren();
  const r=await api(url("/catalog"),{signal});if(signal.aborted)return;
  if(r.baselineId!==baseline.id||r.snapshotId!==baseline.snapshotId||r.profileId!==baseline.profileId||r.generation!==baseline.generation||!Array.isArray(r.maps)||r.maps.length>100||r.maps.some(m=>typeof m.id!=="string"))throw new Error("Catalogo de procedencia ajeno.");
  maps=r.maps;const placeholder=element("option","Selecciona un mapa");placeholder.value="";select.append(placeholder);
  maps.forEach(m=>{const o=element("option",`${m.id} · ${m.complete?"proyeccion completa":"proyeccion incompleta"}`);o.value=m.id;select.append(o);});select.value="";
  status.textContent=maps.length?`${maps.length} mapas disponibles. Seleccion explicita; ninguno demuestra perfil efectivo.`:"No hay mapas compatibles existentes. No se genero ninguno.";
 }),false);
 const read=codeButton("Consultar procedencia /2",()=>void work(async()=>{
  report=null;output.replaceChildren();const id=select.value;if(!maps.some(m=>m.id===id))return;
  const r=await api(url("",{includeMapId:id}),{signal});if(signal.aborted)return;
  if(r.version!=="abl-own-member-references/2"||r.includeMapId!==id||!same(r.baseline)||JSON.stringify(r.baseline)!==JSON.stringify(baseline)||r.symbolsResolvedThroughIncludes!==false||r.effectiveContextVerified!==false||r.runtimeVerified!==false||!r.root||!Array.isArray(r.occurrences)||r.occurrences.length>2000||!Array.isArray(r.segments)||r.segments.length>5000||!Array.isArray(r.profileUnknowns)||!Array.isArray(r.units))throw new Error("Procedencia ajena o certeza incompatible.");
  report=r;page=0;draw();
 }),false);
 function sync(){load.disabled=busy;select.disabled=busy;read.disabled=busy||!select.value;}
 async function work(action){if(busy||signal.aborted)return;busy=true;sync();try{await action();}catch(e){report=null;output.replaceChildren();if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)sync();}}
 select.addEventListener("change",()=>{report=null;output.replaceChildren();status.textContent="Mapa cambiado; consulta explicita pendiente.";sync();});
 function cite(id,label){return ruleCandidateEvidenceButton(id,revision,params,signal,label);}
 function draw(){
  output.replaceChildren();status.textContent="Procedencia /2 leida; referencias /1 sin modificar.";
  output.append(element("p","NO resuelve simbolos mediante includes. CandidateExpanded es expansion candidata, no perfil efectivo ni ejecucion verificada.","badge warning"),element("p",`Raiz: ${report.root.unitPath}. Completa: ${report.root.complete}. Mapa completo: ${report.mapComplete}. Presupuesto agotado: ${report.budgetExhausted}.`),element("p","Desconocidos del perfil: "+(report.profileUnknowns.join(" · ")||"ninguno declarado; no acredita runtime")),element("p","Incidencias de raiz: "+JSON.stringify(report.root.issues)));
  const generated=report.segments.filter(s=>s.kind==="GeneratedSpace").length;
  output.append(element("p",`${report.segments.length} segmentos; ${generated} GeneratedSpace sinteticos, no citas fisicas. La vista lista ocurrencias y sus citas, no texto expandido.`));
  const start=page*25;output.append(element("p",`${report.occurrences.length?start+1:0}-${Math.min(start+25,report.occurrences.length)} de ${report.occurrences.length} ocurrencias`));
  for(const o of report.occurrences.slice(start,start+25)){
   const d=element("details"),source=report.units.find(u=>u.id===o.unitResultId),target=report.units.find(u=>u.id===o.targetUnitResultId);
   d.append(element("summary",o.binding+" · "+(source?.unitPath??"origen desconocido")),element("p",`Destino candidato: ${target?.unitPath??"no determinado"}. Rango virtual ${o.virtualOffset}+${o.virtualLength}; no es rango fisico.`));
   if(o.markerEvidenceId)d.append(cite(o.markerEvidenceId,"Abrir marcador fisico"));if(o.targetEvidenceId)d.append(cite(o.targetEvidenceId,"Abrir destino candidato"));output.append(d);
  }
  const prev=codeButton("Includes anteriores",()=>{if(!signal.aborted){page--;draw();}},false),next=codeButton("Includes siguientes",()=>{if(!signal.aborted){page++;draw();}},false);prev.disabled=page===0;next.disabled=start+25>=report.occurrences.length;output.append(prev,next);
  if(typeof renderExpandedNominalScopes==="function")renderExpandedNominalScopes(output,baseline,report,params,revision,signal);
  if(typeof renderOwnMemberExport==="function")renderOwnMemberExport(output,baseline,report,params,revision,signal);
 }
 panel.append(load,select,read,status,output);host.append(panel);sync();
}
