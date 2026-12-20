"use strict";
async function showCodeRuntimeObservations(host,params,revision,signal){
 const epoch=(host.runtimeEpoch??0)+1;host.runtimeEpoch=epoch;host.replaceChildren(element("h3","Ejecuciones observadas · solo lectura"));
 const status=element("p","Leyendo expediente local configurado."),output=element("div");host.append(status,output);
 const current=()=>!signal.aborted&&host.runtimeEpoch===epoch;
 const url=runId=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/runtime-observations",params,{generation:revision.generation,...(runId?{runId}:{})});
 function scope(v){if(v.snapshotId!==revision.id||v.generation!==revision.generation)throw new Error("Observaciones de otra revisión. Actualiza Código.");}
 try{
  const catalog=await api(url(),{signal});if(!current())return;scope(catalog);
  status.textContent=catalog.scopeStatement;
  if(catalog.capturePreflight){const p=catalog.capturePreflight,section=element("section");section.append(element("h4","Preflight de evidencia capturada — "+p.state));
   for(const check of p.checks??[])section.append(element("p",check.key+" · "+check.state+": "+check.detail));
   section.append(element("p","PROPATH: "+p.propathEntries+" entradas; "+p.unanalyzedPropathEntries+" adicionales no analizadas."),element("p","Manifiesto SHA256 "+(p.runtimeManifestSha256??"no disponible")),element("p","PROPATH SHA256 "+(p.effectivePropathSha256??"no disponible")),element("p","Referencia no leída. Independencia no autenticada. F2 permanece pendiente."));output.append(section);
   if(!p.runtimeConsumed)return;
  }
  if(catalog.state==="NotConfigured"){output.append(element("p","No hay expediente de ejecución configurado. Los destinos estáticos siguen siendo posibles; falta evidencia runtime."));return;}
  if(!(catalog.runs??[]).length){output.append(element("p","Sin sesiones documentadas. Evidencia insuficiente para afirmar llamadas observadas."));return;}
  if(catalog.laboratoryReceiptSha256)output.append(element("p","Recibo de laboratorio SHA256 "+catalog.laboratoryReceiptSha256));
  if(catalog.dossier){const d=catalog.dossier;output.append(element("p","Expediente sellado "+d.dossierId+" · SHA256 "+d.dossierSealSha256),element("p","Etapas estáticas: "+d.staticCompletedStages+" · invocaciones de laboratorio: "+d.laboratoryDispatches+" · vínculos DATASET observados: "+d.laboratoryDatasetReferences),element("p",d.semanticState));}
  const label=element("label",catalog.laboratoryReceiptSha256?"Sesión de laboratorio":"Sesión sintética"),select=element("select");for(const r of catalog.runs){const o=element("option",r.id+" · PID "+r.processId);o.value=r.id;select.append(o);}select.value=catalog.runs[0].id;label.append(select);
  const tree=element("div");let serial=0;
  async function load(){const request=++serial,runId=select.value;tree.replaceChildren(element("p","Leyendo sesión "+runId+"."));try{
   const v=await api(url(runId),{signal});if(!current()||request!==serial||select.value!==runId)return;scope(v);if(v.selectedRunId!==runId||v.profileId!==catalog.profileId||v.runs.length!==1||v.runs[0].id!==runId)throw new Error("Sesión o perfil de otra selección.");
   if(catalog.dossier&&(v.dossier?.dossierId!==catalog.dossier.dossierId||v.dossier?.dossierSealSha256!==catalog.dossier.dossierSealSha256))throw new Error("Observación de otro expediente sellado.");
   const run=v.runs[0];tree.replaceChildren(element("h4","Observación "+runId+" · "+run.state),element("p","Esta sesión no acredita otros selectores, ausencia global, permisos, alias efectivos o paridad con PASOE/TAS."),element("p","Runtime "+v.runtimeVersion+" · PROPATH nativo SHA256 "+v.nativePropathSha256));
   if(!run.calls.length)tree.append(element("p","No hay entradas admitidas de llamada. No significa que no se ejecutó código."));
   const list=element("ol"),rows=new Map();for(const call of run.calls){const row=element("li"),location=call.sourceAnchorState?("línea nativa expandida "+call.callerLine+(call.originalCallerLine?"; línea original acreditada "+call.originalCallerLine:"; línea original no acreditada")):"línea "+call.callerLine;row.append(element("strong",call.caller+" → "+call.targetName),element("p","Destino observado en esta sesión; llamador "+call.callerRoutine+", "+location+". "+(call.depth==null?"Nesting no corroborado.":"Nivel de árbol "+call.depth+".")),element("p",call.binding+" · "+(call.returnObserved?"Retorno nativo observado; sin inferir efectos de negocio.":"Sin retorno corroborado; no se afirma finalización.")));
    if(call.callerRepositoryId)row.append(element("p","Repositorio del llamador: "+call.callerRepositoryId+" · "+call.caller+" · SHA256 "+call.callerSourceSha256));
    if(call.targetRepositoryId)row.append(element("p","Repositorio del destino: "+call.targetRepositoryId+" · "+call.targetUnitPath+" · SHA256 "+call.targetSourceSha256));
    if(call.instance){const instance=call.instance;row.append(element("p","Instancia observada de esta ejecución: "+instance.receiverInstance),element("p","Propietario al crear: "+instance.creationOwnerInstance+" · llamador actual: "+instance.ownerInstance),element("p","Etapas acreditadas: "+instance.stages.length+" · identidad estática desconocida; contrato DATASET pendiente."));const stages=element("details");stages.append(element("summary","Correlación de instancia instrumentada"),element("p","Ejecución "+instance.executionId),element("p",instance.datasetObservation));for(const s of instance.stages)stages.append(element("p",s.kind+" · traza "+s.traceLine+" · UTF-8 "+s.utf8Offset+" + "+s.utf8Length+" · SHA256 "+s.sha256));row.append(stages);}
    const citation=element("details");citation.append(element("summary","Evidencia de la traza"),element("p","Resumen depurado, parámetros omitidos: "+call.summary),element("p","Línea "+call.traceLine+" · UTF-8 "+call.utf8Offset+" + "+call.utf8Length),element("p","SHA256 de rango "+call.rangeSha256),element("p","SHA256 de archivo "+call.traceSha256));row.append(citation);
    if(call.instance?.dataset){const d=call.instance.dataset,section=element("section");section.append(element("h5","DATASET — identidad durante esta llamada"),element("p",d.state+" · posición "+d.position+" · "+d.actualMode+" → "+d.formalMode),element("p",d.passing),element("p",d.outerBoundary),element("p",d.schemaState));for(const c of d.citations){const source=element("details");source.append(element("summary",c.unitPath+":"+c.line+" · "+c.lines+" líneas"),element("pre",c.quote),element("p","SHA256 fuente "+c.sourceSha256+" · rango "+c.rangeSha256));section.append(source);}row.append(section);}
    if(call.returnTraceLine)citation.append(element("p","Retorno: línea de traza "+call.returnTraceLine+" · SHA256 de rango "+call.returnRangeSha256));
    if(call.staticCallEvidenceId)row.append(codeButton("Ver llamada en fuente",()=>codeOpenEvidence({resultId:revision.id,id:call.staticCallEvidenceId},params,signal),false));const depth=Number.isInteger(call.depth)&&call.depth>=1&&call.depth<=64?call.depth:null;
    const parent=call.parentTraceLine==null?null:rows.get(call.parentTraceLine);
    if(depth&&depth>1&&parent&&parent.call.depth===depth-1&&parent.call.targetUnitPath===call.caller){if(!parent.row.runtimeChildren){parent.row.runtimeChildren=element("ol");parent.row.append(parent.row.runtimeChildren);}parent.row.runtimeChildren.append(row);}else {list.append(row);if(depth&&depth>1)row.append(element("p","Tramo sin padre corroborado; no se reconstruye por orden de líneas."));}
    rows.set(call.traceLine,{row,call});
   }tree.append(list);for(const gap of run.gaps??[])tree.append(element("p",gap,"badge warning"));
  }catch(e){if(current()&&request===serial)tree.replaceChildren(element("p","Evidencia de ejecución no disponible: "+e.message,"alert"));}}
  select.addEventListener("change",()=>{serial++;tree.replaceChildren(element("p","Seleccionaste otra sesión. Pulsa Mostrar sesión."));});
  output.append(label,codeButton("Mostrar sesión",()=>void load(),false),tree);
 }catch(e){if(current())output.replaceChildren(element("p","Evidencia de ejecución no disponible: "+e.message,"alert"));}
}
