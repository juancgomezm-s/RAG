"use strict";
async function showCodeTextSearch(host,params,revision,signal){
 const panel=element("section",null,"panel"),controls=element("div",null,"code-actions"),status=element("p"),output=element("div");
 panel.append(element("h2","Buscar contenido literal en código"),element("p","Sin modelo: busca en bytes verificados del inventario. Cada página lee hasta 25 archivos y 8 MiB. Los archivos omitidos no cuentan como ausencia.","compact muted"));
 function field(label,type="text"){const box=element("label",label),input=element("input");input.type=type;box.append(input);controls.append(box);return input;}
 const query=field("Texto literal"),path=field("Ruta contiene (opcional)"),sensitive=field("Distinguir mayúsculas","checkbox");query.maxLength=path.maxLength=160;
 let busy=false,next=null,identity=null,found=0,omissions=0;
 function sync(){search.disabled=busy;more.disabled=busy||!next;query.disabled=path.disabled=sensitive.disabled=busy;}
 async function openContext(hit,target,button){
  if(button.disabled||signal.aborted)return;button.disabled=true;target.replaceChildren(element("p","Verificando archivo y rango originales..."));
  try{const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/physical-context",params,{generation:revision.generation,unitPath:hit.unitPath,byteOffset:hit.byteOffset,byteLength:hit.byteLength,rangeSha256:hit.rangeSha256,beforeLines:3,afterLines:5,maxChars:2048}),{signal});
   if(signal.aborted)return;
   if(r.snapshotId!==revision.id||r.generation!==revision.generation||r.unitPath!==hit.unitPath||r.sourceSha256!==hit.sourceSha256||r.matchByteOffset!==hit.byteOffset||r.matchByteLength!==hit.byteLength||r.matchSha256!==hit.rangeSha256||!r.currentAtCompletion)throw new Error("El contexto no corresponde al corte y rango seleccionados.");
   target.replaceChildren(element("p",`Desde línea ${r.firstLine}; bytes ${r.contextByteOffset}+${r.contextByteLength}. ${r.truncated?"Recortado por presupuesto de 2048 caracteres.":"Contexto solicitado completo."}`,"compact"),element("pre",r.text),element("p",`SHA-256 contexto: ${r.contextSha256}`,"compact muted"),element("p",r.scopeStatement,"compact muted"));
   button.textContent="Volver a verificar contexto";
  }catch(e){if(!signal.aborted)target.replaceChildren(element("p",e.message+" No se muestra contexto sin verificar.","badge warning"));}
  finally{if(!signal.aborted)button.disabled=false;}
 }
 async function run(continuing){if(busy||signal.aborted)return;const cursor=continuing?next:null;if(continuing&&!cursor)return;if(!query.value.trim()){status.textContent="Escribe texto para buscar.";return;}if(!continuing){output.replaceChildren();found=0;omissions=0;identity=null;next=null;}busy=true;sync();try{
 const values={generation:revision.generation,query:query.value,pathFilter:path.value,caseSensitive:!!sensitive.checked,...(cursor?{unitIndex:cursor.unitIndex,matchOffset:cursor.matchOffset,queryId:cursor.queryId}:{})};
 const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/text-search",params,values),{signal});if(signal.aborted)return;
 if(r.snapshotId!==revision.id||r.generation!==revision.generation||(identity&&identity!==r.queryId))throw new Error("Resultados de otra revisión o consulta.");identity=r.queryId;next=r.currentAtCompletion?r.next:null;
 for(const h of r.hits){const card=element("article",null,"code-card");card.append(codeLink(h.unitPath,{...params,unit:h.unitPath,textSearch:null}),element("p",`Línea ${h.line}; bytes ${h.byteOffset}+${h.byteLength}; ${h.excerptTruncated?"contexto recortado":"contexto de línea"}`,"compact"),element("pre",h.excerpt),element("p",`SHA-256 fuente: ${h.sourceSha256}; rango: ${h.rangeSha256}`,"compact muted"));const contextHost=element("div"),open=codeButton("Abrir contexto verificado",()=>void openContext(h,contextHost,open),false);card.append(open,contextHost);output.append(card);}
 for(const skipped of r.skipped)output.append(element("p",`Omitido ${skipped.unitPath}: ${skipped.reason}`,"badge warning"));found+=r.hits.length;omissions+=r.skipped.length;
 status.textContent=`${found} coincidencias; ${omissions} omisiones observadas. Esta página: ${r.unitsRead}/${r.totalUnits} archivos, ${r.bytesRead} bytes. `+(r.currentAtCompletion?(next?"Queda recorrido; continúa explícitamente. ":"Fin del recorrido de la selección. "):"La revisión cambió durante la lectura; no continúes este corte. ")+r.scopeStatement;
 }catch(e){if(!signal.aborted){next=null;status.textContent=e.message+" Inicia una nueva búsqueda; no se mezclan cortes.";}}finally{busy=false;if(!signal.aborted)sync();}}
 const search=codeButton("Buscar texto",()=>void run(false),false),more=codeButton("Continuar búsqueda",()=>void run(true),true);
 for(const input of [query,path,sensitive])input.addEventListener("change",()=>{next=null;identity=null;output.replaceChildren();found=0;omissions=0;status.textContent="Consulta modificada: inicia la búsqueda de nuevo.";sync();});
 controls.append(search,more);panel.append(controls,status,output);host.append(panel);sync();
}
