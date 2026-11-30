"use strict";
function renderExpandedDiagnosticExport(host,baseline,expanded,report,params,revision,signal){
 let busy=false;const status=element("p","Exporta diagnosticos y citas fisicas verificadas, con omisiones explicitas.","compact muted");status.setAttribute("aria-live","polite");const button=codeButton("Descargar diagnosticos con fuentes",()=>void run(),false);
 async function run(){if(busy||signal.aborted)return;busy=true;button.disabled=true;
 try{const packet=await api(codeApiUrl(`/revisions/${revision.id}/own-member-references/expanded-diagnostics/export`,params,{generation:baseline.generation,structureResultId:baseline.structureResultId,dataResultId:baseline.dataResultId,includeMapId:expanded.includeMapId,expectedExpandedId:expanded.id,expectedReportId:report.id}),{signal});if(signal.aborted)return;
 if(packet.format!=="abl-expanded-diagnostic-package/1"||packet.reportId!==report.id||JSON.stringify(packet.report)!==JSON.stringify(report)||packet.bindingMayProceed!==false||packet.runtimeVerified!==false||!Array.isArray(packet.citations)||!Array.isArray(packet.omissions)||packet.requestedCitations!==packet.citations.length+packet.omissions.length||packet.evidenceReadComplete!==(packet.omissions.length===0)||packet.textDecodedComplete!==packet.citations.every(c=>c.text!==null&&c.text!==undefined))throw new Error("Expediente ajeno o cobertura incompatible.");
 const url=URL.createObjectURL(new Blob([JSON.stringify(packet,null,2)],{type:"application/json;charset=utf-8"}));try{const a=document.createElement("a");a.href=url;a.download="diagnosticos-con-fuentes.json";a.click();}finally{setTimeout(()=>URL.revokeObjectURL(url),1000);}
 status.textContent=`Descarga preparada: ${packet.citations.length} citas; ${packet.omissions.length} omitidas. ${report.diagnosticsComplete?"Diagnosticos sin truncamiento detectado.":"Diagnosticos ausentes o parciales."} La cobertura de citas no valida semantica ni elimina bloqueos.`;
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)button.disabled=false;}}
 host.append(button,status);
}
