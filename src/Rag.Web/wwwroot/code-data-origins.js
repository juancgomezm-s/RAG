"use strict";
async function showCodeDataOrigins(host, params, revision, signal) {
  const panel=element("section",null,"panel"),status=element("p","Selecciona un mapa vigente.","compact muted"),controls=element("div",null,"code-actions"),rows=element("div"),details=element("div");
  status.setAttribute("role","status");
  panel.append(element("h2","Propagación de orígenes simbólicos"),element("p","Recorre asignaciones y enlaces entre módulos sin ejecutar ABL ni inferencia. Un cierre estable no prueba contexto completo, causalidad ni valores efectivos. Las consultas no guardan tareas.","compact muted"));
  function field(tag,label,value=""){const box=element("label",label),input=element(tag);input.value=value;box.append(input);controls.append(box);return input;}
  const modules=field("select","Mapa de módulos"),budget=field("input","Máximo de estados","10000"),relations=field("input","Máximo de relaciones","50000"),query=field("input","Filtrar por identificador o clasificación");
  budget.type=relations.type="number";budget.min=relations.min="1";budget.max="10000";relations.max="50000";query.maxLength=120;
  let busy=false,offset=0,more=false,selected=null,identity=null;
  function url(suffix,values){return codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+suffix,params,{generation:revision.generation,...values});}
  function sync(){refresh.disabled=busy;search.disabled=busy||!modules.value;previous.disabled=busy||offset===0;next.disabled=busy||!more;for(const input of [modules,budget,relations,query])input.disabled=busy;}
  function invalidate(){offset=0;more=false;selected=null;identity=null;rows.replaceChildren();details.replaceChildren();sync();}
  function scoped(value){if(value.snapshotId!==revision.id||value.generation!==revision.generation)throw new Error("La revisión cambió; vuelve a abrir el código.");}
  async function catalog(){if(busy||signal.aborted)return;busy=true;invalidate();sync();try{
    const value=await api(url("/lineage",{}),{signal});if(signal.aborted)return;scoped(value);
    const old=modules.value;modules.replaceChildren(element("option","Selecciona"));modules.children[0].value="";
    for(const m of value.moduleMaps??[]){const option=element("option",m.id);option.value=m.id;modules.append(option);}
    modules.value=(value.moduleMaps??[]).some(m=>m.id===old)?old:"";
    status.textContent=`Mapas disponibles: ${(value.moduleMaps??[]).length}/${value.counts?.moduleMaps??(value.moduleMaps??[]).length}. Construye entradas arriba si faltan.`;
  }catch(error){modules.replaceChildren();modules.value="";if(!signal.aborted)status.textContent=error.message;}finally{busy=false;if(!signal.aborted)sync();}}
  function cite(id,parent){if(!id)return;parent.append(codeButton("Ver cita original",()=>{if(!signal.aborted)codeOpenEvidence({id,snapshotId:revision.id},params,revision,signal);},false));}
  function renderWitness(w){details.replaceChildren();details.append(element("h3","Testigo de la ruta seleccionada"),element("p",w.scopeStatement,"compact muted"));
    for(const s of w.states??[]){const card=element("article",null,"code-card");card.append(element("p",`${s.hops}: ${s.nodeId} · ${s.classification}${s.contextDependent?" · depende del contexto":""}`));
      for(const id of new Set([s.nodeEvidenceId,s.relationSourceEvidenceId,s.relationTargetEvidenceId,s.relationEvidenceId,s.priorEvidenceId].filter(Boolean)))cite(id,card);details.append(card);}}
  async function read(witness=null){if(busy||signal.aborted||!modules.value)return;
    const maxStates=Number(budget.value),maxRelations=Number(relations.value);
    if(!Number.isInteger(maxStates)||maxStates<1||maxStates>10000||!Number.isInteger(maxRelations)||maxRelations<1||maxRelations>50000){status.textContent="Presupuesto inválido: estados 1–10000 y relaciones 1–50000.";return;}
    const request=witness?selected:{moduleMapId:modules.value,maxStates,maxRelations,q:query.value};
    if(!request)return;busy=true;sync();details.replaceChildren();
    try{const value=await api(url("/data-origins",{...request,offset,take:50,...(identity?{expectedId:identity}:{}),...(witness?{originId:witness.originId,targetNodeId:witness.nodeId}:{})}),{signal});
      if(signal.aborted)return;scoped(value);if(value.moduleMapId!==request.moduleMapId||(identity&&value.propagationId!==identity))throw new Error("La propagación cambió; consulta de nuevo.");
      selected=request;identity=value.propagationId;more=value.hasMore;
      status.textContent=`${value.stable?"Cierre estable":"Cierre limitado"}. Estados ${value.total}/${value.counts.states}; orígenes ${value.counts.seeds}; fronteras ${value.counts.boundaries}; pendientes ${value.counts.frontier}. ${[...(value.stopReasons??[]),...(value.coverageLimitations??[])].join("; ")}`;
      rows.replaceChildren();rows.append(element("p",value.scopeStatement,"compact muted"));
      for(const s of value.items??[]){const card=element("article",null,"code-card");card.append(element("p",`${s.originId} → ${s.nodeId} · ${s.hops} saltos · ${s.classification}${s.contextDependent?" · contexto dependiente":""}`));
        card.append(codeButton("Ver testigo",()=>void read(s),false));cite(s.nodeEvidenceId,card);rows.append(card);}
      const diagnostic=element("details");diagnostic.append(element("summary","Límites, entradas y fronteras"),element("pre",JSON.stringify({inputCoverage:value.inputCoverage,excludedSeeds:value.excludedSeeds,boundaries:value.boundaries,frontier:value.frontier,truncated:value.diagnosticsTruncated,continuation:value.continuationStatement},null,2)));rows.append(diagnostic);
      if(value.witness)renderWitness(value.witness);
    }catch(error){identity=null;selected=null;more=false;rows.replaceChildren();if(!signal.aborted)status.textContent=error.message;}finally{busy=false;if(!signal.aborted)sync();}}
  const refresh=codeButton("Actualizar mapas de orígenes",()=>void catalog(),false),search=codeButton("Propagar orígenes",()=>{invalidate();void read();},true),previous=codeButton("Estados anteriores",()=>{offset=Math.max(0,offset-50);void read();},true),next=codeButton("Estados siguientes",()=>{offset+=50;void read();},true);
  for(const input of [modules,budget,relations,query])input.addEventListener("change",invalidate);
  controls.append(refresh,search,previous,next);panel.append(status,controls,rows,details);host.append(panel);await catalog();
}
