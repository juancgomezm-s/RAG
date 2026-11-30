"use strict";
async function showCodeLineageRecovery(host,params,revision,signal,endpoint="lineage-tasks"){
 const panel=element("section",null,"panel"),controls=element("div",null,"code-actions"),status=element("p","Consulta las tareas antes de recuperar.","compact muted"),list=element("div");status.setAttribute("role","status");
 panel.append(element("h2","Recuperar construcción interrumpida"),element("p","Revisa la causa antes de reintentar. Esta acción solo pone una tarea en pendiente; continúa mapas, tipos o grafo por separado. No cancela trabajos en curso ni sustituye dependencias.","compact muted"));
 function field(label,type="text"){const box=element("label",label),input=element("input");input.type=type;box.append(input);controls.append(box);return input;}
 const query=field("Filtrar tarea por ruta, tipo o ID"),problems=field("Solo tareas no resueltas","checkbox");problems.checked=true;query.maxLength=120;
 let busy=false,uncertain=false,offset=0,more=false,loaded=null;
 function url(suffix="",values={}){return codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/"+encodeURIComponent(endpoint)+suffix,params,{generation:revision.generation,...values});}
 function sync(){refresh.disabled=busy;previous.disabled=busy||offset===0;next.disabled=busy||!more;query.disabled=problems.disabled=busy;}
 function identity(v){if(v.snapshotId!==revision.id||v.generation!==revision.generation)throw new Error("La revisión cambió; vuelve a abrir el código.");}
 async function read(){if(busy||signal.aborted)return;busy=true;loaded=null;more=false;list.replaceChildren();sync();try{const v=await api(url("",{offset,q:query.value,onlyProblems:problems.checked}),{signal});if(signal.aborted)return;identity(v);loaded=v;uncertain=false;more=v.hasMore;render(v);status.textContent=`Tareas ${v.total}/${v.globalTotal}. ${Object.entries(v.counts??{}).map(([k,n])=>k+": "+n).join("; ")}`;
 }catch(error){if(!signal.aborted)status.textContent=error.message;}finally{busy=false;if(!signal.aborted)sync();}}
 async function retry(task,reason,addAttempt){if(busy||uncertain||signal.aborted||!loaded||loaded.readOnly)return;
   if(!reason.trim()||reason.length>500){status.textContent="Escribe la causa corregida y el motivo, hasta 500 caracteres.";return;}
   if(task.needsAdditionalAttempt&&!addAttempt){status.textContent="Presupuesto agotado: autoriza expresamente un intento adicional o deja la tarea sin cambios.";return;}
   busy=true;sync();list.replaceChildren();let confirmed=null;
   try{const v=await api(url("/"+encodeURIComponent(task.id)+"/retry"),{method:"POST",body:JSON.stringify({expectedGeneration:revision.generation,expectedAttempt:task.attempts,addAttempt,reason:reason.trim()}),signal});
     if(signal.aborted)return;identity(v);if(v.taskId!==task.id)throw new Error("Respuesta de otra tarea.");confirmed=v.message;
   }catch(error){uncertain=true;loaded=null;if(!signal.aborted)status.textContent="No se confirmó el reintento. Relee las tareas antes de actuar: "+error.message;}
   finally{busy=false;if(!signal.aborted)sync();}
   if(confirmed&&!signal.aborted){await read();if(!signal.aborted)status.textContent=loaded?confirmed:"Reintento confirmado, pero falló la relectura: "+status.textContent;}
 }
 function render(v){list.replaceChildren();for(const t of v.items??[]){const card=element("article",null,"code-card");card.append(element("h3",t.unitPath||t.kind),element("p",`${t.kind} · ${t.state} / ${t.effectiveState} · intentos ${t.attempts}/${t.maxAttempts}`),element("p",t.id,"compact muted"),element("p",t.result||"Sin resultado"));
   for(const b of t.blockers??[])card.append(element("p",b,"badge warning"));
   const details=element("details");details.append(element("summary","Dependencias e historial"),element("pre",JSON.stringify({dependencies:t.dependsOn,history:t.history,historyTotal:t.historyTotal},null,2)));card.append(details);
   if(t.canRetry&&!v.readOnly){const box=element("label","Motivo y causa corregida"),reason=element("textarea");reason.maxLength=500;box.append(reason);const addBox=element("label","Añadir exactamente un intento al presupuesto"),add=element("input");add.type="checkbox";add.checked=false;addBox.append(add);card.append(box,addBox,codeButton("Preparar reintento",()=>void retry(t,reason.value||"",add.checked),false));}
   list.append(card);}}
 const refresh=codeButton("Consultar tareas de construcción",()=>{offset=0;void read();},false),previous=codeButton("Tareas anteriores",()=>{offset=Math.max(0,offset-25);void read();},true),next=codeButton("Tareas siguientes",()=>{offset+=25;void read();},true);
 for(const input of [query,problems])input.addEventListener("change",()=>{offset=0;more=false;loaded=null;list.replaceChildren();sync();});
 controls.append(refresh,previous,next);panel.append(status,controls,list);host.append(panel);await read();
}
