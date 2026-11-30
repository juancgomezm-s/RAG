"use strict";
function showCodeRecoveryPlan(host,params,revision,signal,getSelection,getExtra,getReason){
 const panel=element("section",null,"panel"),status=element("p"),list=element("div");let busy=false,plan=null,selection=null;
 function url(suffix=""){return codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/lineage-tasks/recovery-plan"+suffix,params);}
 function input(){return{expectedGeneration:revision.generation,roots:getSelection().sort(),addExhaustedAttempt:getExtra()};}
 function scope(r){if(r.snapshotId!==revision.id||r.generation!==revision.generation)throw new Error("Plan de otra activación.");}
 function sync(){preview.disabled=busy;apply.disabled=busy||!plan?.canApply;}
 async function prepare(){if(busy||signal.aborted)return;const request=input();if(!request.roots.length){status.textContent="Selecciona objetivos recuperables en el lote.";return;}busy=true;plan=null;list.replaceChildren();sync();try{
 const r=await api(url(),{method:"POST",body:JSON.stringify(request),signal});if(signal.aborted)return;scope(r);plan=r.plan;selection=request;
 status.textContent=`${plan.items.length} tareas examinadas; ${plan.selections.length} a recuperar. ${plan.canApply?"Revisa causas y aplica explícitamente.":"No aplicable: "+plan.blockers.join("; ")}`;
 for(const t of plan.items.filter(t=>t.recoverable).slice(0,50))list.append(element("p",`${t.unitPath??t.kind}: ${t.state}, intentos ${t.attempts}/${t.maxAttempts}; ${t.result??"sin detalle"}`,"compact"));
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)sync();}}
 async function commit(){if(busy||signal.aborted||!plan?.canApply)return;if(JSON.stringify(input())!==JSON.stringify(selection)){plan=null;status.textContent="Cambió la selección o ampliación; genera otra vista previa.";sync();return;}
 const reason=getReason().trim();if(!reason||reason.length>500){status.textContent="Indica causa corregida y motivo del lote.";return;}busy=true;sync();const expected=plan.selections.map(t=>t.id);try{
 const r=await api(url("/apply"),{method:"POST",body:JSON.stringify({...selection,planId:plan.id,reason}),signal});if(signal.aborted)return;scope(r);
 if(r.count!==expected.length||r.items?.length!==expected.length||new Set(r.items.map(t=>t.id)).size!==expected.length||r.items.some(t=>!expected.includes(t.id)||t.state!=="Pendiente"))throw new Error("Resultado no confirma el conjunto completo.");
 status.textContent=r.message+" Relee la lista antes de continuar.";
 }catch(e){if(!signal.aborted)status.textContent="Aplicación sin confirmar. Relee tareas y genera nueva vista previa: "+e.message;}finally{plan=null;busy=false;if(!signal.aborted)sync();}}
 const preview=codeButton("Planificar dependencias de la selección",()=>void prepare(),false),apply=codeButton("Aplicar plan de recuperación revisado",()=>void commit(),true);
 panel.append(element("h3","Recuperación por dependencias"),preview,apply,status,list);host.append(panel);
}
