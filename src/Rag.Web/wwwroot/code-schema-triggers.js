"use strict";
async function showCodeSchemaTriggers(host,params,revision,signal,getPaths){
 const panel=element("section",null,"panel"),controls=element("div",null,"code-actions"),status=element("p","Usa la selección .df de arriba; máximo ocho para esta inspección.","compact muted"),list=element("div"),preview=element("div");status.setAttribute("role","status");
 panel.append(element("h2","Triggers de tabla y campo"),element("p","Inspecciona declaraciones y destinos candidatos del PROPATH inventariado. No comprueba CRC ni esquema desplegado y no ejecuta triggers.","compact muted"));
 function field(label,value){const box=element("label",label),n=element("input");n.value=value;box.append(n);controls.append(box);return n;}
 const limit=field("Máximo de declaraciones","1000"),filter=field("Filtrar tabla, campo, evento o procedimiento","");limit.type="number";limit.min="1";limit.max="2000";filter.maxLength=120;
 let busy=false,request=null,reportId=null,offset=0,more=false;
 function sync(){inspect.disabled=busy;next.disabled=busy||!more;previous.disabled=busy||offset===0;limit.disabled=filter.disabled=busy;}
 function identity(v){if(v.snapshotId!==revision.id||v.generation!==revision.generation)throw new Error("Revisión cambiada; vuelve a abrir código.");}
 function endpoint(){return codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/schemas/triggers",params);}
 async function run(row=null){if(busy||signal.aborted||!request)return;busy=true;sync();preview.replaceChildren();try{
 const body={...request,offset,...(reportId?{expectedReportId:reportId}:{}),...(row?{unitPath:row.unitPath,findingIndex:row.findingIndex}:{})};
 const v=await api(endpoint(),{method:"POST",body:JSON.stringify(body),signal});if(signal.aborted)return;identity(v);
 if(reportId&&v.reportId!==reportId)throw new Error("Inspección cambiada; vuelve a consultar.");
 if(row){if(v.unitPath!==row.unitPath||v.findingIndex!==row.findingIndex||v.status!=="VerifiedAtRead")throw new Error("La declaración no quedó verificada.");preview.append(element("h3","Declaración física verificada"),element("p",`${v.unitPath} · SHA256 ${v.sourceSha256}`),element("pre",v.ownerText??"Codificación no disponible"),element("pre",v.declarationText??"Codificación no disponible"));return;}
 reportId=v.reportId;more=v.hasMore;list.replaceChildren();status.textContent=`Selección inspeccionada: ${request.paths.join(", ")}. Declaraciones ${v.total}/${v.globalTotal}; ${v.complete?"subconjunto completo":"inspección parcial"}.`;
 list.append(element("p",v.scopeStatement,"compact muted"));for(const u of v.units??[])if(!u.completeSubset||(u.diagnostics??[]).length)list.append(element("p",`${u.unitPath}: ${(u.diagnostics??[]).map(d=>d.code+": "+d.message).join("; ")}`,"badge warning"));
 for(const r of v.items??[]){const f=r.finding,card=element("article",null,"code-card");card.append(element("h3",`${f.table}${f.field?"."+f.field:""} · ${f.event}`),element("p",`${f.procedure??"procedimiento desconocido"} · ${f.binding}${f.searchIncomplete?" · búsqueda incompleta":""}`),element("p",`Declaraciones del evento: ${f.observedDeclarationsForEvent}; CRC declarado: ${f.declaredCrc??"desconocido"}; override declarado: ${f.overrideDeclared?"sí":"no"}`),codeButton("Ver declaración original",()=>void run(r),false));
 for(const c of f.candidates??[]){card.append(element("p",`Candidato ${c.unitPath} · ${c.sourceSha256}`));card.append(codeLink("Abrir código candidato",{...params,revision:revision.id,unit:c.unitPath,schemas:null}));}list.append(card);}
 }catch(e){reportId=null;request=null;more=false;list.replaceChildren();if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)sync();}}
 const inspect=codeButton("Inspeccionar triggers seleccionados",()=>{const paths=getPaths(),maxDeclarations=Number(limit.value);if(paths.length<1||paths.length>8||!Number.isInteger(maxDeclarations)||maxDeclarations<1||maxDeclarations>2000){status.textContent="Selecciona 1–8 archivos y un límite de 1–2000 declaraciones.";return;}request={expectedGeneration:revision.generation,paths,maxDeclarations,filter:filter.value};offset=0;reportId=null;void run();},false);
 const previous=codeButton("Triggers anteriores",()=>{offset=Math.max(0,offset-25);void run();},true),next=codeButton("Triggers siguientes",()=>{offset+=25;void run();},true);
 controls.append(inspect,previous,next);panel.append(status,controls,list,preview);host.append(panel);
}
