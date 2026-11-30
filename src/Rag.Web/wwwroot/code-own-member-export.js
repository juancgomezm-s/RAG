"use strict";
function renderOwnMemberExport(host,baseline,provenance,params,revision,signal){
 const expected=provenance?.id??baseline.id,status=element("p","Exportacion opcional: relee citas fisicas; conserva desconocidos y omisiones.","compact muted");status.setAttribute("aria-live","polite");let busy=false;
 const button=codeButton(provenance?"Descargar expediente nominal /2":"Descargar expediente nominal /1",()=>void run(),false);
 async function run(){if(busy||signal.aborted)return;busy=true;button.disabled=true;
  try{
   const packet=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/own-member-references/export",params,{generation:baseline.generation,structureResultId:baseline.structureResultId,dataResultId:baseline.dataResultId,expectedReportId:expected,...(provenance?{includeMapId:provenance.includeMapId}:{})}),{signal});if(signal.aborted)return;
   if(packet.format!=="abl-own-member-evidence-package/1"||packet.reportId!==expected||JSON.stringify(packet.baseline)!==JSON.stringify(baseline)||JSON.stringify(packet.provenance)!==JSON.stringify(provenance??null)||packet.runtimeVerified!==false||packet.symbolsResolvedThroughIncludes!==false||!Array.isArray(packet.citations)||!Array.isArray(packet.omissions)||packet.requestedCitations!==packet.citations.length+packet.omissions.length||packet.evidenceReadComplete!==(packet.omissions.length===0))throw new Error("Exportacion ajena o cobertura incompatible.");
   const url=URL.createObjectURL(new Blob([JSON.stringify(packet,null,2)],{type:"application/json;charset=utf-8"}));try{const a=document.createElement("a");a.href=url;a.download=provenance?"expediente-nominal-v2.json":"expediente-nominal-v1.json";a.click();}finally{setTimeout(()=>URL.revokeObjectURL(url),1000);}
   status.textContent=`Descarga preparada: ${packet.citations.length} citas verificadas al leer; ${packet.omissions.length} omitidas. ${packet.textDecodedComplete?"Texto decodificado.":"Hay citas sin texto decodificado."} No valida semantica ni ejecucion.`;
  }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)button.disabled=false;}
 }
 host.append(button,status);
}
