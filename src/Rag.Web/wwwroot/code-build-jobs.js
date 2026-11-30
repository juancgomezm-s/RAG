"use strict";
async function showCodeBuildJobs(host,params,revision,signal){
 if(!params?.source||params.source.includes(":"))return;
 const panel=element("section",null,"panel"),status=element("p",null,"compact muted"),rows=element("div"),actions=element("div",null,"code-actions");
 panel.append(element("h2","Construcción en segundo plano"),element("p","Opt-in del host. Solo linaje local: no ejecuta ABL ni modelos. Cerrar esta pantalla no cancela el trabajo. Reiniciar el servidor exige reanudar explícitamente.","compact muted"));
 function field(label,value){const box=element("label",label),input=element("input");input.value=value;box.append(input);actions.append(box);return input;}
 const schemas=field("Esquemas .df (uno por línea; rutas exactas)",""),windowBudget=field("Tareas por ventana","10"),totalBudget=field("Presupuesto total","200"),additional=field("Presupuesto adicional al reanudar","0");
 for(const input of [windowBudget,totalBudget,additional])input.type="number";
 let busy=false,enabled=false,uncertain=false,operationId=null;
 const url=suffix=>codeApiUrl("/build-jobs"+suffix,params);
 function sync(){enqueue.disabled=busy||!enabled||uncertain;refresh.disabled=busy;for(const input of [schemas,windowBudget,totalBudget,additional])input.disabled=busy;}
 async function load(){if(busy||signal.aborted)return;busy=true;sync();try{const data=await api(url(""),{signal});if(signal.aborted)return;enabled=data.enabled&&!data.fatal;rows.replaceChildren();status.textContent=data.fatal??data.scopeStatement??"Cola no habilitada. El host requiere --enable-code-jobs true; esta pantalla no la activa.";
  for(const job of data.jobs??[]){const card=element("section",null,"code-discovery-inputs");card.append(element("h3",job.state),element("p",`${job.id} · ${job.snapshotId} · generación ${job.generation}`,"compact"),element("p",`Procesadas ${job.processed}; presupuesto consumido/reservado ${job.budgetSpent}/${job.totalBudget}. ${job.message??""}`,"compact"));
   if(["Queued","Running","Paused","Blocked","BudgetExhausted"].includes(job.state))card.append(codeButton("Cancelar después de ventana actual",()=>void write("/"+job.id+"/cancel",{expectedRevision:job.revision}),!enabled));
   if(["Paused","Blocked","BudgetExhausted","Cancelled"].includes(job.state))card.append(codeButton("Reanudar explícitamente",()=>void write("/"+job.id+"/resume",{expectedRevision:job.revision,additionalBudget:Number(additional.value)}),!enabled));rows.append(card);}
  uncertain=false;
 }catch(error){if(!signal.aborted)status.textContent=error.message;}finally{busy=false;if(!signal.aborted)sync();}}
 async function write(suffix,body){if(busy||!enabled||uncertain||signal.aborted)return;busy=true;sync();let confirmed=false;try{await api(url(suffix),{method:"POST",signal,headers:{"Content-Type":"application/json"},body:JSON.stringify(body)});confirmed=true;if(!suffix)operationId=null;}catch(error){uncertain=true;if(!signal.aborted)status.textContent="Resultado no confirmado. Actualiza la cola antes de otra escritura: "+error.message;}finally{busy=false;if(!signal.aborted)sync();}if(confirmed&&!signal.aborted)await load();}
 const enqueue=codeButton("Encolar construcción",()=>{operationId??=crypto.randomUUID();void write("",{operationId,snapshotId:revision.id,generation:revision.generation,configuration:Number(params.configuration),schemaPaths:schemas.value.split(/[,\n]/).map(x=>x.trim()).filter(Boolean),windowBudget:Number(windowBudget.value),totalBudget:Number(totalBudget.value)});},true);
 const refresh=codeButton("Actualizar trabajos",()=>void load(),false);actions.append(enqueue,refresh);panel.append(actions,status,rows);host.append(panel);await load();
}
