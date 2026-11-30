"use strict";
async function showCodeQueryObservations(host,params,revision,signal){
 const epoch=(host.queryEpoch??0)+1;host.queryEpoch=epoch;host.replaceChildren(element("h3","Consultas observadas QryInfo · solo lectura"));
 state.evidenceRequest?.abort();byId("code-evidence-body").replaceChildren(element("p","Selecciona una cita de la captura vigente."));
 const status=element("p","Leyendo expediente QryInfo configurado."),output=element("div");host.append(status,output);
 const current=()=>!signal.aborted&&host.queryEpoch===epoch;
 const url=id=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/query-observations",params,{generation:revision.generation,...(id?{captureId:id}:{})});
 const labels={PreparedOnly:"Solo preparada · sin apertura observada",OpenedClosedWithAblRecords:"Abierta y cerrada · con registros ABL",OpenedClosedZeroAblRecords:"Abierta y cerrada · cero registros ABL",Incomplete:"Captura incompleta · resultado desconocido"};
 function scope(v){if(v.snapshotId!==revision.id||v.generation!==revision.generation)throw Error("QryInfo de otra revisión.");}
 try{
  const catalog=await api(url(),{signal});if(!current())return;scope(catalog);status.textContent=catalog.scopeStatement;if(catalog.nativeProfileState==="Simulated")host.firstChild.textContent="QryInfo · simulación de ingeniería";
  if(catalog.state==="NotConfigured"){output.append(element("p","No hay expediente QryInfo configurado. No equivale a cero filas ni ausencia de consulta."));return;}
  const label=element("label","Captura QryInfo"),select=element("select");for(const c of catalog.captures){const o=element("option",c.id);o.value=c.id;select.append(o);}label.append(select);const detail=element("article",null,"code-card query-observation-detail");let serial=0;
  const clear=()=>{serial++;detail.replaceChildren();state.evidenceRequest?.abort();byId("code-evidence-body").replaceChildren(element("p","Selecciona una cita de la captura vigente."));};
  async function load(){clear();const request=serial,id=select.value;detail.append(element("p","Leyendo captura "+id));try{
   const v=await api(url(id),{signal});if(!current()||request!==serial||select.value!==id)return;scope(v);if(v.profileId!==catalog.profileId||v.selectedCaptureId!==id||v.captures.length!==1||v.captures[0].id!==id)throw Error("Captura o perfil de otra selección.");
   const c=v.captures[0];if(c.captureKey!==catalog.captures.find(x=>x.id===id)?.captureKey)throw Error("El expediente QryInfo cambió; vuelve a cargarlo.");detail.replaceChildren(element("h4",labels[c.state]??c.state),element("p",c.table+" · QueryId "+c.queryId),element("p","Sesión "+c.sessionKey),element("p","Ejecución "+c.executionId),element("p","Revisión "+v.snapshotId+" · perfil "+v.profileId),element("p","Traza SHA-256 "+c.traceSha256));
   if(c.effectiveProfile){const p=c.effectiveProfile,a=c.mapAttribution;detail.append(element("h4",p.state==="Simulated"?"SIMULACIÓN DE INGENIERÍA · sin ejecución nativa acreditada":"Perfil capturado en esta sesión"),element("p","Perfil nativo: "+p.id),element("p","PROPATH: "+p.propathEntries+" entradas · SHA-256 "+p.propathSha256),element("p","Conexiones: "+p.connections.map(d=>d.ordinal+" · "+d.logicalName).join(" → ")),element("p","Alias: "+p.aliases.map(d=>d.name+" → "+d.logicalName).join("; ")),element("p","Buffer DBNAME/TABLE: "+p.bufferDatabase+" / "+p.bufferTable));
    detail.append(element("p","Atribución al mapa: "+(a?.state??"Unattributed")+" · "+(a?.reason??"Sin vínculo")));
    if(a?.logicalDatabase)detail.append(element("p",(a.state==="SimulatedLink"?"Origen simulado: ":"Origen de buffer vinculado: ")+a.logicalDatabase+"."+a.table));
    if(a?.targetEvidenceId)detail.append(codeButton("Ver tabla exacta en el mapa",()=>{if(current()&&select.value===id)codeOpenEvidence({resultId:revision.id,id:a.targetEvidenceId},params,signal);},false));
   }
   detail.append(element("p","Aperturas: "+(c.timesOpened??"desconocidas")),element("p","4GL Records (contador ABL): "+(c.ablRecords??"desconocido")),element("p","Records from server (contador independiente): "+(c.recordsFromServer??"desconocido")));
   if(c.state==="PreparedOnly")detail.append(element("p","Sin apertura: el contador cero no es el resultado de una consulta ejecutada."));
   if(c.state==="OpenedClosedZeroAblRecords")detail.append(element("p","Cero en esta consulta cerrada; no demuestra ausencia global de registros."));
   for(const gap of c.gaps)detail.append(element("p",gap));
   const anchor=c.planAnchor;detail.append(element("p",anchor.unitPath+":"+anchor.sourceLine+" → DEBUG-LIST:"+anchor.debugLine));
   for(const [kind,title] of [["source","Ver fuente de consulta"],["debug","Ver DEBUG-LIST"],["trace","Ver traza QryInfo"],...(c.statisticsAnchor?[["statistics-source","Ver ancla de estadísticas"]]:[])])detail.append(codeButton(title,()=>{if(current()&&select.value===id)codeOpenEvidence({resultId:revision.id,queryCaptureId:id,queryKind:kind,queryCaptureKey:c.captureKey,generation:revision.generation},params,signal);},false));
  }catch(e){if(current()&&request===serial)detail.replaceChildren(element("p",e.message,"alert"));}}
  select.addEventListener("change",clear);output.append(label,codeButton("Mostrar consulta observada",()=>void load(),false),detail);
 }catch(e){if(current())status.textContent=e.message;}
}
