"use strict";
async function showCodeParameterFiles(host,params,revision,signal){
 const panel=element("section",null,"panel"),list=element("div"),status=element("p"),output=element("div"),actions=element("div",null,"code-actions");
 panel.append(element("h2","Inspeccionar configuración .pf"),element("p","Selecciona hasta 32 archivos del inventario. Se verifican bytes y referencias -pf; los valores (incluidas credenciales) no se muestran. No ejecuta parámetros ni demuestra configuración efectiva.","compact muted"));
 let busy=false,offset=0,hasMore=false;const chosen=new Set(),boxes=[];
 const base="/revisions/"+encodeURIComponent(revision.id)+"/parameter-files";
 function sync(){inspect.disabled=busy||chosen.size===0;more.disabled=busy||!hasMore;for(const box of boxes)box.disabled=busy;}
 async function load(){if(busy||signal.aborted)return;busy=true;sync();try{const r=await api(codeApiUrl(base,params,{generation:revision.generation,offset}),{signal});if(signal.aborted)return;
  if(r.snapshotId!==revision.id||r.generation!==revision.generation||r.offset!==offset)throw new Error("Catálogo de otra revisión.");
  for(const path of r.paths){const label=element("label",null,"code-card"),box=element("input");box.type="checkbox";box.addEventListener("change",()=>{if(box.checked&&chosen.size>=32){box.checked=false;status.textContent="Máximo 32 archivos por inspección.";return;}if(box.checked)chosen.add(path);else chosen.delete(path);output.replaceChildren();status.textContent=`${chosen.size} archivos seleccionados; vuelve a inspeccionar tras cambiar selección.`;sync();});label.append(box,element("span",path));boxes.push(box);list.append(label);}
  offset+=r.paths.length;hasMore=r.hasMore;status.textContent=`${offset}/${r.total} archivos disponibles. ${chosen.size} seleccionados. `+r.scopeStatement;
 }catch(e){if(!signal.aborted){hasMore=false;status.textContent=e.message;}}finally{busy=false;if(!signal.aborted)sync();}}
 async function run(){if(busy||signal.aborted||!chosen.size)return;busy=true;sync();output.replaceChildren();const selected=[...chosen];try{
  const r=await api(codeApiUrl(base+"/inspect",params),{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({expectedGeneration:revision.generation,paths:selected}),signal});if(signal.aborted)return;
  if(r.snapshotId!==revision.id||r.generation!==revision.generation||!r.currentAtCompletion||r.units.length!==selected.length||new Set(r.units.map(u=>u.unitPath)).size!==selected.length||r.units.some(u=>!chosen.has(u.unitPath)))throw new Error("Informe de otro corte o selección.");
  status.textContent=`${r.units.length} archivos; ${r.bytesRead} bytes leídos. `+r.scopeStatement;
  for(const unit of r.units){const card=element("article",null,"code-card");card.append(element("h3",unit.unitPath),element("p",`Lectura ${unit.readStatus}; cobertura ${unit.coverage}; ${unit.diagnosticCode||"sin diagnóstico"}`,"compact"),element("p","SHA-256: "+unit.sourceSha256,"compact muted"));
   for(const f of unit.findings)card.append(element("p",`Línea ${f.line}: ${f.option||"No clasificada"} · ${f.status}; bytes ${f.location.byteOffset}+${f.location.byteLength}. Candidatos: ${(f.selectedCandidates||[]).join(", ")||"ninguno"}`,"compact"));output.append(card);}
  output.append(element("p",r.candidateCycles.length?"Ciclos candidatos (no ejecución): "+r.candidateCycles.map(c=>c.join(" → ")).join("; "):"Sin ciclos candidatos en la selección. Esto no prueba ausencia fuera de ella.","compact"));
 }catch(e){if(!signal.aborted)status.textContent=e.message+" No se presenta un informe sin verificar.";}finally{busy=false;if(!signal.aborted)sync();}}
 const inspect=codeButton("Inspeccionar selección",()=>void run(),true),more=codeButton("Más archivos .pf",()=>void load(),true);actions.append(inspect,more);panel.append(actions,status,list,output);host.append(panel);await load();
}
