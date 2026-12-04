"use strict";
async function showCodeDataLineage(host, params, revision, signal) {
  const panel = element("section", null, "panel");
  panel.append(element("h2", "Linaje potencial de datos"), element("p", "Construir entradas usa el .df elegido y un presupuesto total con continuación explícita. Preparar calcula tipos nominales con los mapas; ejecutar construye el grafo. No ejecuta ABL ni modelo. Rutas potenciales, no causalidad ni valores efectivos.", "compact muted"));
  const status = element("p", "Leyendo catálogo.", "compact muted"); status.setAttribute("role", "status");
  const controls = element("div", null, "code-actions"), nodesHost = element("div"), walkHost = element("div");
  let busy = false, catalog = null, offset = 0, serial = 0, uncertain = false;
  function selection(label) { const box = element("label", label), input = element("select"); box.append(input); controls.append(box); return input; }
  const schema = selection("Esquema .df para construir entradas");
  const data = selection("Mapa de datos/esquema"), modules = selection("Mapa de módulos"), plans = selection("Plan"), results = selection("Resultado");
  function field(label, value = "") { const box = element("label", label), input = element("input"); input.value = value; box.append(input); controls.append(box); return input; }
  const taskBudget = field("Presupuesto total de tareas por continuación", "50"); taskBudget.type = "number"; taskBudget.min = "1"; taskBudget.max = "200";
  const query = field("Buscar nodo por nombre, ruta o tipo"), from = field("Nodo origen"), to = field("Nodo destino (opcional)"), depth = field("Profundidad máxima", "20");
  depth.type = "number"; depth.min = "1"; depth.max = "64"; query.maxLength = 120;
  const direction = selection("Dirección");
  for (const [value,label] of [["outgoing","Destinos potenciales"],["incoming","Orígenes potenciales"]]) { const option = element("option", label); option.value = value; direction.append(option); }
  function url(suffix = "", values = {}) { return codeApiUrl("/revisions/" + encodeURIComponent(revision.id) + "/lineage" + suffix, params, Object.fromEntries(Object.entries({generation: revision.generation, ...values}).filter(([,value]) => value !== undefined && value !== null))); }
  function sync() { workflow.disabled = busy || uncertain || !catalog || catalog.readOnly || !schema.value; buildInputs.disabled = busy || uncertain || !catalog || catalog.readOnly || !schema.value; prepare.disabled = busy || uncertain || !catalog || catalog.readOnly || !data.value || !modules.value;
    run.disabled = busy || uncertain || !catalog || catalog.readOnly || !plans.value;
    search.disabled = walk.disabled = busy || !catalog || !results.value; refresh.disabled = busy;
    for (const input of [schema,taskBudget,data,modules,plans,results,query,from,to,depth,direction]) input.disabled = busy;
    previous.disabled = busy || offset === 0; }
  function fill(select, rows, label) { const old = select.value; select.replaceChildren(element("option", "Selecciona")); select.children[0].value = "";
    for (const row of rows) { const option = element("option", label(row)); option.value = row.id; select.append(option); }
    select.value = rows.some(row => row.id === old) ? old : ""; }
  async function reload() {
    if (busy || signal.aborted) return;
    busy = true; ++serial; nodesHost.replaceChildren(); walkHost.replaceChildren(); next.disabled = true; sync();
    try { const response = await api(url(), {signal}); if(signal.aborted)return;
      if(response.snapshotId !== revision.id || response.generation !== revision.generation) throw new Error("Catálogo de otra revisión.");
      catalog = response; uncertain = false;
      fill(schema,(response.schemaPaths??[]).map(path=>({id:path})),r=>r.id);
      fill(data,response.dataMaps,r=>r.id); fill(modules,response.moduleMaps,r=>r.id);
      fill(plans,response.plans,r=>`${r.id} · ${r.state}`); fill(results,response.results,r=>`${r.id} · ${r.nodes} nodos, ${r.edges} enlaces`);
      status.textContent = response.scopeStatement + ` Esquemas mostrados: ${(response.schemaPaths??[]).length} de ${response.schemaTotal??(response.schemaPaths??[]).length}.` + (response.truncated ? " Catálogo limitado a 100 entradas por sección; no es exhaustivo." : "")
        + (!response.dataMaps.length || !response.moduleMaps.length ? " Faltan mapas actuales: selecciona el .df y usa Construir o continuar mapas antes de preparar." : "");
    } catch(error) {if(!signal.aborted){catalog=null; status.textContent=error.message;}} finally{busy=false;if(!signal.aborted)sync();}
  }
  async function write(suffix, body) {
    if(busy || uncertain || signal.aborted)return;
    busy=true;sync();status.textContent="Operación explícita en curso. No se reintentará automáticamente.";
    let message="";
    try { const response=await api(url(suffix),{method:"POST",signal,headers:{"Content-Type":"application/json"},body:JSON.stringify(body)});
      if(signal.aborted)return;
      message=response.kind === "LineageWorkflow" ? `${response.message} Etapa: ${response.stage}; tareas ${response.processed}/${response.budget}; resultado ${response.resultId??"pendiente"}.` : response.kind === "LineageInputs" ? `${response.message} Tareas procesadas: ${response.processed}/${response.budget}; módulos: ${response.moduleState}; datos: ${response.dataState}.` : response.stage === "TypesPending" ? "Tipos parciales o pendientes; no se creó un plan de linaje. Revisa su tarea antes de continuar."
        : response.plan ? "Plan preparado. Ejecutar el grafo es una acción separada."
        : `Ejecución registrada: ${response.taskState}; procesadas ${response.processed}. No es aceptación de reglas.`;
    } catch(error){if(!signal.aborted){uncertain=true;status.textContent=`No se confirmó el resultado: ${error.message}. Actualiza para comprobar lo persistido antes de otra escritura.`;}}
    finally{busy=false;if(!signal.aborted)sync();}
    if(message && !signal.aborted){await reload();if(signal.aborted)return;status.textContent=catalog ? message : "Operación confirmada, pero la relectura falló: " + status.textContent;}
  }
  function cite(id, target){if(typeof id!=="string")return;target.append(codeButton("Ver cita original",()=>{if(!signal.aborted)void codeOpenEvidence({resultId:revision.id,id},params,signal);},false));}
  function citations(ids,target){
    const list=ids??[],box=element("div"),info=element("p",null,"compact muted");let shown=0;
    const more=codeButton("Mostrar más citas",()=>{if(!signal.aborted)page();},false);
    function page(){const end=Math.min(shown+5,list.length);for(;shown<end;shown++)cite(list[shown],box);info.textContent=`Se muestran ${shown} de ${list.length} citas.`;more.disabled=shown===list.length;}
    page();target.append(box);if(list.length>5)target.append(info,more);
  }
  function nodeCard(node, selectable) {
    const card=element("section",null,"code-discovery-inputs");card.append(element("h4",`${node.label} · ${node.kind}`),element("p",`${node.unitPath} · ${node.id}`,"compact"),element("p",(node.uncertainties??[]).join(", "),"badge warning"));
    citations(node.evidenceIds,card);
    if(selectable)card.append(codeButton("Usar como origen",()=>{from.value=node.id;walkHost.replaceChildren();},false),codeButton("Usar como destino",()=>{to.value=node.id;walkHost.replaceChildren();},false));
    return card;
  }
  async function readNodes(){if(busy||!results.value||signal.aborted)return;const own=++serial, selected=results.value;busy=true;sync();next.disabled=true;nodesHost.replaceChildren();walkHost.replaceChildren();
    try{const response=await api(url("/"+encodeURIComponent(selected)+"/nodes",{q:query.value,offset,take:50}),{signal});
      if(signal.aborted||own!==serial)return;
      if(response.resultId!==selected||response.snapshotId!==revision.id||response.generation!==revision.generation||response.offset!==offset)throw new Error("Nodos de otro resultado.");
      nodesHost.append(element("p",`${response.total} coincidencias de ${response.globalTotal} nodos; desde ${offset}. Enlaces sin asociar: ${response.unassociated}; módulos pendientes: ${response.pendingModules}.`,"compact"));
      for(const node of response.items)nodesHost.append(nodeCard(node,true));next.disabled=response.hasMore!==true;
    }catch(error){if(!signal.aborted)status.textContent=error.message;}finally{busy=false;if(!signal.aborted)sync();}}
  async function readWalk(){if(busy||!results.value||!from.value||signal.aborted)return;const selected=results.value, own=++serial;
    const maxDepth=Number(depth.value);if(!Number.isInteger(maxDepth)||maxDepth<1||maxDepth>64){status.textContent="Profundidad válida: 1 a 64.";return;}
    busy=true;sync();walkHost.replaceChildren();
    try{const response=await api(url("/"+encodeURIComponent(selected)+"/walk",{from:from.value,to:to.value||undefined,direction:direction.value,maxDepth}),{signal});
      if(signal.aborted||own!==serial)return;
      if(response.resultId!==selected||response.snapshotId!==revision.id||response.generation!==revision.generation)throw new Error("Recorrido de otro resultado.");
      const route=response.route, trace=response.trace;if(!route&&!trace)throw new Error("Recorrido ausente.");
      const graph=route||trace, nodes=route?.nodes||response.nodes||[];
      walkHost.append(element("h3",route ? "Ruta entre nodos" : "Recorrido potencial"),element("p",route ? (route.reachable===true ? "Existe ruta candidata, no ejecución comprobada." : route.reachable===false ? "No existe ruta en este grafo y búsqueda completos; no prueba ausencia en runtime." : "No determinado: búsqueda limitada.") : `Recorrido ${trace.complete ? "completo en el grafo" : "limitado"}; frontera ${trace.frontier.length}.`,"badge warning"),element("p",graph.scopeStatement,"compact muted"),element("p",(graph.stopReasons??[]).join(", "),"compact"));
      for(const node of nodes)walkHost.append(nodeCard(node,false));
      for(const edge of graph.edges??[]){const line=element("details");line.append(element("summary",`${edge.kind}: ${edge.from} → ${edge.to}`),element("p",(edge.uncertainties??[]).join(", "),"badge warning"));citations(edge.evidenceIds,line);walkHost.append(line);}
    }catch(error){if(!signal.aborted)status.textContent=error.message;}finally{busy=false;if(!signal.aborted)sync();}}
  const buildInputs=codeButton("Construir o continuar mapas",()=>{
    const maxTasks=Number(taskBudget.value); if(!Number.isInteger(maxTasks)||maxTasks<1||maxTasks>200){status.textContent="Presupuesto válido: 1 a 200 tareas.";return;}
    void write("/inputs",{expectedGeneration:revision.generation,schemaPaths:[schema.value],maxTasks});
  },true);
  const workflow=codeButton("Construir o continuar pipeline completo",()=>{
    const maxTasks=Number(taskBudget.value);if(!Number.isInteger(maxTasks)||maxTasks<1||maxTasks>200){status.textContent="Presupuesto válido: 1 a 200 tareas.";return;}
    void write("/workflow",{expectedGeneration:revision.generation,schemaPaths:[schema.value],maxTasks});
  },true);
  const refresh=codeButton("Actualizar catálogo",()=>void reload(),false);
  const prepare=codeButton("Preparar tipos y plan",()=>void write("/prepare",{expectedGeneration:revision.generation,dataMapId:data.value,moduleMapId:modules.value}),true);
  const run=codeButton("Ejecutar plan seleccionado",()=>void write("/plans/"+encodeURIComponent(plans.value)+"/run",{expectedGeneration:revision.generation,budget:{maxNodes:10000,maxEdges:40000,maxEvidence:80000}}),true);
  const search=codeButton("Buscar nodos",()=>{offset=0;void readNodes();},true),walk=codeButton("Recorrer linaje",()=>void readWalk(),true);
  const previous=codeButton("Nodos anteriores",()=>{offset=Math.max(0,offset-50);void readNodes();},true),next=codeButton("Nodos siguientes",()=>{offset+=50;void readNodes();},true);
  for(const input of [schema,data,modules,plans])input.addEventListener("change",sync);
  results.addEventListener("change",()=>{++serial;offset=0;from.value=to.value="";nodesHost.replaceChildren();walkHost.replaceChildren();next.disabled=true;sync();});
  controls.append(refresh,workflow,buildInputs,prepare,run,search,walk,previous,next);panel.append(status,controls,nodesHost,walkHost);host.append(panel);await reload();
  if(catalog?.repositoryReadOnly)return; // Only the verified read routes are exposed for repository snapshots.
  if(!signal.aborted && typeof showCodeBuildJobs === "function") await showCodeBuildJobs(host,params,revision,signal);
  if(!signal.aborted) await showCodeDynamicCalls(host,params,revision,signal);
  if(!signal.aborted) await showCodeLineageRecovery(host,params,revision,signal);
  if(!signal.aborted) await showCodeLineageBatch(host,params,revision,signal);
  if(!signal.aborted) await showCodeDataOrigins(host,params,revision,signal);
}
