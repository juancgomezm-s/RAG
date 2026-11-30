"use strict";
function showCodeSchemaChangeUses(host,params,revision,signal,selection,side,candidate,includeFields){
 const box=element("div"),status=element("p"),list=element("div");let busy=false,offset=0,more=false;
 function sync(){open.disabled=busy;previous.disabled=busy||offset===0;next.disabled=busy||!more;}
 async function read(){if(busy||signal.aborted)return;busy=true;more=false;list.replaceChildren();sync();try{
  const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/schemas/change-uses",params,{generation:revision.generation,...selection,side,objectId:candidate.objectId,includeFields,offset}),{signal});if(signal.aborted)return;
  if(r.snapshotId!==revision.id||r.generation!==revision.generation||r.beforeId!==selection.beforeId||r.afterId!==selection.afterId||r.side!==side||r.objectId!==candidate.objectId)throw new Error("Usos de otra comparación o extremo.");
  more=r.hasMore;status.textContent=`${r.total} usos candidatos; objetos incluidos ${r.coveredObjects}; página ${offset/25+1}. ${r.scopeStatement}`;
  for(const item of r.items){const row=element("article",null,"code-card");row.append(element("p",`${item.unitPath}: ${item.operation} ${item.targetName} (${item.status}; ${item.candidateCount} candidatos)`),element("p",item.reason??"","compact muted"));row.append(codeButton("Abrir cita del uso",()=>{if(!signal.aborted)codeOpenEvidence({id:item.sourceEvidenceId,snapshotId:r.evidenceSnapshotId},params,{...revision,id:r.evidenceSnapshotId,generation:r.evidenceGeneration},signal);},false));list.append(row);}
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)sync();}}
 const open=codeButton(includeFields?"Revisar usos de tabla y campos":"Revisar usos de este objeto",()=>{offset=0;void read();},false),previous=codeButton("Usos anteriores",()=>{offset=Math.max(0,offset-25);void read();},true),next=codeButton("Usos siguientes",()=>{offset+=25;void read();},true);
 box.append(open,previous,next,status,list);host.append(box);
}
