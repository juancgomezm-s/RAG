"use strict";
async function showCodeIngestionDossiers(host,params,revision,signal){
 const panel=element("section",null,"panel"),status=element("p","Leyendo expedientes…"),list=element("div"),detail=element("div");status.setAttribute("role","status");
 panel.append(element("h3","Expedientes de candidatos de ingesta"),element("p","Solo lectura de esta revisión: abrir no genera ni reanuda análisis. Candidatos estructurales, no reglas confirmadas. La generación Web permanece deshabilitada."),status,list,detail);host.replaceChildren(panel);
 const labels={Candidates:"Completo · con candidatos",NoCandidatesInScope:"Vacío en el alcance analizado",Partial:"Parcial",Failed:"Fallido",Cancelled:"Cancelado"};let serial=0;
 const url=(suffix,q={})=>codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/ingestion-dossiers"+suffix,params,{generation:revision.generation,...q});
 const cite=(citation,parent)=>parent.append(codeButton("Ver cita original",()=>{if(!signal.aborted)codeOpenEvidence({id:citation.evidenceId,resultId:revision.id},params,signal);},false));
 try{const catalog=await api(url(""),{signal});if(signal.aborted)return;
  if(catalog.snapshotId!==revision.id||catalog.generation!==revision.generation||catalog.profileId!==revision.profileId||catalog.readOnly!==true)throw Error("Catálogo de otra revisión o perfil.");
  status.textContent=catalog.total?`${catalog.items.length}/${catalog.total} expedientes conservados.${catalog.truncated?" Catálogo limitado a 100; no representa cobertura completa.":""}`:"No generado: no hay expediente conservado para esta revisión. No significa que no existan reglas.";
  for(const item of catalog.items){const row=element("article",null,"code-card");row.append(element("p",`${labels[item.state]??"Estado no reconocido"} · ${item.id}`),codeButton("Abrir expediente",async()=>{
   const request=++serial;detail.replaceChildren();try{const d=await api(url("/"+encodeURIComponent(item.id),{profileId:catalog.profileId}),{signal});if(signal.aborted||request!==serial)return;
    if(d.id!==item.id||d.snapshotId!==revision.id||d.profileId!==catalog.profileId||d.generation!==revision.generation||!["rule-candidate-ingestion/1","rule-candidate-ingestion/2"].includes(d.version)||!labels[d.state])throw Error("Expediente ajeno, obsoleto o incompatible.");
    detail.append(element("h4",labels[d.state]),element("p",`Contrato ${d.version}; revisión ${d.snapshotId}; perfil ${d.profileId}.`),element("p",(d.reasons??[]).join(", ")));
    if(!d.report){detail.append(element("p","Sin reporte de candidatos conservado; no interpretar como vacío válido."));return;}
    detail.append(element("p",d.report.scopeStatement),element("p",`Reporte ${d.report.version}; candidatos ${d.report.candidates.length}.`));
    if(d.version==="rule-candidate-ingestion/2")renderRuleEffectPropagation(detail,d,cite);
    else detail.append(element("p","Expediente histórico v1: no acredita propagación por cambios ni punto fijo."));
    for(const c of d.report.candidates){const card=element("article",null,"code-card");card.append(element("h4",c.unitPath),element("p",`Estado candidato: ${c.state}; guardas textuales: ${c.guards.length}.`));
     for(const [name,fact] of [["Condición",c.condition],["Acción",c.action]]){card.append(element("p",`${name} · ${fact.state}: ${fact.summary??"Desconocido"}`));for(const citation of fact.citations){card.append(element("pre",citation.text??"Texto no conservado"));cite(citation,card);}}detail.append(card);}
    await showSourceMeaning(detail,url("/"+encodeURIComponent(d.id)+"/source-meaning",{profileId:catalog.profileId}),cite,signal,()=>request===serial&&!signal.aborted);
    await showConditionedRuleCandidates(detail,d,url("/"+encodeURIComponent(d.id)+"/observed-candidates",{profileId:catalog.profileId}),cite,signal,()=>request===serial&&!signal.aborted);
   }catch(e){if(!signal.aborted&&request===serial){detail.replaceChildren();detail.append(element("p",e.message));}}
  },false));list.append(row);}
 }catch(e){if(!signal.aborted)status.textContent=e.message;}
}

async function showSourceMeaning(host,url,cite,signal,current){
 const section=element("section",null,"source-meaning");host.append(section);let serial=0;
 try{const value=await api(url,{signal});if(!current())return;section.append(element("h4","Relaciones por etiquetas de fuente · propuestas"));
  if(!value.packages.length){section.append(element("p","Sin significado propuesto y congelado respaldado por etiquetas en este corte. No se deduce del nombre técnico."));return;}
  for(const p of value.packages){const card=element("article",null,"code-card");for(const c of p.model.candidates)card.append(element("p",c.concept+" · pendiente de revisión"));
   const input=element("input");input.maxLength=240;const label=element("label","Pregunta de negocio sobre la acumulación");label.append(input);const answer=element("div");answer.setAttribute("role","status");
   card.append(label,codeButton("Consultar significado propuesto",async()=>{const request=++serial;answer.replaceChildren();try{const result=await api(url+"&packageId="+encodeURIComponent(p.id)+"&question="+encodeURIComponent(input.value),{signal});if(!current()||request!==serial)return;const a=result.answer;answer.append(element("p",a.state+" · "+a.reason),element("p",a.scopeStatement));
    if(a.state==="Partial")for(const c of a.candidates)for(const f of c.fields.filter(f=>f.kind==="Effect"))answer.append(element("p",f.proposal));
    if(a.state==="Conflict")answer.append(element("p","Hay significados o propuestas en conflicto; se requiere revisión, sin elegir una definición."));
    for(const citation of a.citations)cite(citation,answer);
   }catch(e){if(current()&&request===serial)answer.replaceChildren(element("p","Significado no disponible: "+e.message));}},false),answer);section.append(card);}
 }catch(e){if(current())section.replaceChildren(element("p","Significado no disponible: "+e.message));}
}

async function showConditionedRuleCandidates(host,d,url,cite,signal,current){
 const section=element("section",null,"conditioned-rule-candidates");host.append(section);
 try{const catalog=await api(url,{signal});if(!current())return;
  if(catalog.snapshotId!==d.snapshotId||catalog.profileId!==d.profileId||catalog.generation!==d.generation||catalog.dossierId!==d.id||catalog.readOnly!==true)throw Error("Registro condicionado de otro ámbito.");
  section.append(element("h4","Candidatos condicionados por evidencia admitida"),element("p","Registro previo a preguntas. No transforma una activación observada en una regla general ni adjudica concepto, alias o conflictos."));
  if(!catalog.total)section.append(element("p","No hay registro condicionado. Abrir esta vista no lo crea ni demuestra ausencia de reglas."));
  let serial=0;const body=element("div");
  for(const item of catalog.items){const row=element("article",null,"code-card");row.append(element("p",item.id+" · "+item.state+" · candidatos "+item.candidates),codeButton("Abrir candidatos condicionados",async()=>{
   const request=++serial;body.replaceChildren();try{const a=await api(url+"&admissionId="+encodeURIComponent(item.id),{signal});if(!current()||request!==serial)return;
    if(a.id!==item.id||a.dossierId!==d.id||a.snapshotId!==d.snapshotId||a.profileId!==d.profileId||a.generation!==d.generation||a.version!=="conditioned-rule-admission/1"||a.state!=="Partial")throw Error("Candidato condicionado incompatible/obsoleto.");
    if(!a.candidates.length)body.append(element("p","Sin activación admitida para proponer este subconjunto. Estado parcial; no ausencia global."));
    for(const c of a.candidates){const box=element("article",null,"code-card");box.append(element("h5",c.form),element("p",`Estado ${c.state}; concepto ${c.conceptState}.`));
     for(const [name,f] of [["Condición",c.condition],["Efecto",c.effect],["Alcance",c.scope],["Validez",c.validity]]){box.append(element("p",`${name} · ${f.state}: ${f.summary??"Desconocido"}`));for(const citation of f.citations){box.append(element("pre",citation.text??"Texto no conservado"));cite(citation,box);}}
     const activations=element("details");activations.append(element("summary","Activaciones observadas · "+c.activations.length));for(const x of c.activations)activations.append(element("p",`Sesión ${x.sessionId}; padre ${x.parentTraceLine}; entrada ${x.entryTraceLine}; retorno ${x.returnTraceLine}; términos ${x.terms}. No acredita otros caminos.`));box.append(activations,element("p",c.unknowns.join(", ")));body.append(box);
    }
    const relationUrl=url.replace("/observed-candidates?","/observed-hypotheses?")+"&admissionId="+encodeURIComponent(item.id);
    const relations=await api(relationUrl,{signal});if(!current()||request!==serial)return;
    for(const p of relations.packages){const view=element("section",null,"observed-hypothesis");
     view.append(element("h5","Relación propuesta · revisión pendiente"));
     for(const candidate of p.model.candidates)view.append(element("p",candidate.concept+" · alias: "+candidate.aliases.join(", ")),element("p",candidate.summary));
     const input=element("input");input.type="text";input.maxLength=240;const label=element("label","Pregunta sobre la acumulación de un concepto propuesto");label.append(input);
     const answer=element("div");answer.setAttribute("role","status");let querySerial=0;
     const ask=codeButton("Consultar relación propuesta",async()=>{const q=++querySerial;answer.replaceChildren();try{const r=await api(relationUrl+"&packageId="+encodeURIComponent(p.id)+"&question="+encodeURIComponent(input.value),{signal});if(!current()||request!==serial||q!==querySerial)return;
      answer.append(element("p",r.state+" · "+r.reason),element("p",r.scopeStatement));
      if(r.state==="Partial")for(const c of r.candidates)for(const f of c.fields.filter(f=>f.kind==="Effect"||f.kind==="Scope"))answer.append(element("p",f.proposal??"Desconocido"));
      if(r.state==="Conflict")answer.append(element("p","Hay propuestas incompatibles o un contraste pendiente; no se elige una definición."));
      for(const citation of r.citations)cite(citation,answer);
     }catch(e){if(current()&&request===serial&&q===querySerial)answer.replaceChildren(element("p","Relación no disponible: "+e.message));}},false);
     view.append(label,ask,answer);body.append(view);
    }
   }catch(e){if(current()&&request===serial)body.replaceChildren(element("p","Candidato no disponible: "+e.message));}
  },false));section.append(row);}section.append(body);if(catalog.truncated)section.append(element("p","Vista limitada a 32 registros; no representa cobertura completa."));
 }catch(e){if(current())section.replaceChildren(element("p","Registro condicionado no disponible: "+e.message));}
}

function renderRuleEffectPropagation(host,d,cite){
 const p=d.effectPropagation;
 if(!p||p.version!=="rule-guarded-effects/1"||p.snapshotId!==d.snapshotId||p.profileId!==d.profileId||p.generation!==d.generation||p.candidateReportId!==d.report.id)throw Error("Propagación de otro contrato/revisión/perfil.");
 const panel=element("section",null,"code-effect-propagation"),states={ConvergedInScope:"Punto fijo del dominio acotado",Partial:"Propagación parcial",Cancelled:"Propagación cancelada"};
 if(!states[p.state]||p.converged!==(p.state==="ConvergedInScope"))throw Error("Estado de propagación incompatible.");
 panel.append(element("h4",states[p.state]),element("p",p.scopeStatement),element("p",`Pasos ${p.steps}; transferencias examinadas ${p.transfers}; reprocesamientos ${p.revisits}; hechos ${p.facts.length}; contextos ${p.arrivals.length}.`),element("p",p.stopReasons.join(", ")));
 const arrivals=new Map(p.arrivals.map(a=>[a.id,a])),facts=new Map(p.facts.map(f=>[f.id,f])),hops=new Map(p.hops.map(h=>[h.edgeId,h]));
 let shownContexts=0,shownCitations=0;
 for(const u of p.units.slice(0,50)){
  const box=element("details",null,"code-effect-unit");box.dataset.unit=u.unitPath;
  box.append(element("summary",`${u.unitPath} · ${u.arrivalIds.length} contextos potenciales; procesado ${u.processed} veces`));
  for(const id of u.arrivalIds.slice(0,50)){
   if(shownContexts>=100)break;shownContexts++;
   const arrival=arrivals.get(id),fact=facts.get(arrival?.factId);if(!arrival||!fact||arrival.unitPath!==u.unitPath)throw Error("Contexto sin procedencia.");
   const row=element("article",null,"code-card");row.append(element("h5",`Asignación con guarda en ${fact.unitPath}: ${fact.target}`),element("p","Posible contexto de llamada; no es una escritura atribuida a esta unidad ni prueba de ejecución o del valor."));
   const chain=[];let current=arrival;const seen=new Set();
   while(current&&chain.length<64){if(seen.has(current.id))throw Error("Ciclo en comprobantes de propagación.");seen.add(current.id);const hop=hops.get(current.viaEdgeId),parent=current.parentArrivalId?arrivals.get(current.parentArrivalId):null;
    if(!hop||hop.to!==current.unitPath||hop.from!==(parent?.unitPath??fact.unitPath)||current.parentArrivalId&&!parent)throw Error("Salto de procedencia inconsistente.");chain.unshift(hop);current=parent;}
   row.append(element("p",`Camino candidato: ${chain.length?chain[0].from:fact.unitPath} → ${chain.map(h=>h.to).join(" → ")}`));
   if(current)row.append(element("p","Camino limitado a 64 saltos en esta vista; el expediente conserva los comprobantes completos."));
   const citations=[...fact.condition.citations,...fact.action.citations,fact.schemaCitation,...chain.map(h=>h.citation)],unique=new Map(citations.map(c=>[c.evidenceId,c]));
   for(const c of unique.values()){if(shownCitations>=200)break;shownCitations++;row.append(element("p",c.unitPath),element("pre",c.text??"Texto original no conservado: contexto parcial, no confirmado."));cite(c,row);}box.append(row);
  }
  if(u.arrivalIds.length>50)box.append(element("p",`Vista limitada a 50 de ${u.arrivalIds.length} contextos; no representa ausencia de los demás.`));
  panel.append(box);
 }
 if(p.units.length>50)panel.append(element("p",`Vista limitada a 50 de ${p.units.length} unidades.`));
 if(shownContexts>=100||shownCitations>=200)panel.append(element("p","Vista limitada a 100 contextos y 200 citas en total; el expediente conserva el resto. No significa ausencia ni modifica la convergencia."));host.append(panel);
}
