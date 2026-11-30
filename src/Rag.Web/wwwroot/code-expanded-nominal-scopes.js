"use strict";
function renderExpandedNominalScopes(host,baseline,provenance,params,revision,signal){
 const panel=element("details"),status=element("p","Opcional y de solo lectura. Solo construye ambitos candidatos si la proyeccion y el perfil declarado son completos."),output=element("div");panel.append(element("summary","Ambitos y declaraciones sobre expansion candidata"));status.setAttribute("aria-live","polite");let busy=false,report=null,scopePage=0,declarationPage=0,typedPage=0;const consumerHost=element("div");let consumerController=null,consumersMounted=false;signal.addEventListener?.("abort",()=>consumerController?.abort(),{once:true});
 const read=codeButton("Construir vista nominal expandida",()=>void run(),false);
 const readTyped=codeButton("Construir datos tipados con includes (/3)",()=>void run(true),false);
 const readRich=codeButton("Construir tablas e indices completos del subconjunto (/4)",()=>void run(true,true),false);
 const readFinally=codeButton("Construir con FINALLY terminal certificado (/5)",()=>void run(true,true,true),false);
 const readLabel=codeButton("Construir con etiqueta DO WHILE certificada (/6)",()=>void run(true,true,true,true),false);
 const readElse=codeButton("Construir ambito actual y revisar usos",()=>void run(true,true,true,true,true),false);
 async function run(typed=false,extended=false,terminalFinally=false,labeledWhile=false,availableElse=false){if(busy||signal.aborted)return;busy=true;read.disabled=true;readTyped.disabled=true;readRich.disabled=true;readFinally.disabled=true;readLabel.disabled=true;readElse.disabled=true;report=null;consumerController?.abort();consumerController=null;consumersMounted=false;consumerHost.replaceChildren();output.replaceChildren();try{
  const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/own-member-references/"+(availableElse?"expanded-available-else-scopes":labeledWhile?"expanded-labeled-while-scopes":terminalFinally?"expanded-terminal-finally-scopes":extended?"expanded-rich-data-scopes":typed?"expanded-data-scopes":"expanded-scopes"),params,{generation:baseline.generation,structureResultId:baseline.structureResultId,dataResultId:baseline.dataResultId,includeMapId:provenance.includeMapId,expectedProvenanceId:provenance.id}),{signal});if(signal.aborted)return;
  if(r.version!==(availableElse?"abl-expanded-nominal-scopes/7":labeledWhile?"abl-expanded-nominal-scopes/6":terminalFinally?"abl-expanded-nominal-scopes/5":extended?"abl-expanded-nominal-scopes/4":typed?"abl-expanded-nominal-scopes/3":"abl-expanded-nominal-scopes/2")||r.provenanceReportId!==provenance.id||r.snapshotId!==baseline.snapshotId||r.profileId!==baseline.profileId||r.generation!==baseline.generation||r.includeMapId!==provenance.includeMapId||r.rootId!==provenance.root.id||r.symbolsResolved!==false||r.effectiveExpansionVerified!==false||r.runtimeVerified!==false||!Array.isArray(r.scopes)||!Array.isArray(r.declarations)||!Array.isArray(r.blockReasons)||r.constructionComplete!==(r.blockReasons.length===0)||(!r.constructionComplete&&(r.scopes.length||r.declarations.length)))throw new Error("Ambitos ajenos o certeza incompatible.");
  if(typed&&(!Array.isArray(r.typedDeclarations)||!Array.isArray(r.useBindingBlockReasons)||!r.useBindingBlockReasons.length||(!r.constructionComplete&&r.typedDeclarations.length)))throw new Error("Datos tipados sin limites o con construccion parcial inconsistente.");
  if(terminalFinally&&(!Array.isArray(r.terminalFinallyCertificates)||(!r.constructionComplete&&r.terminalFinallyCertificates.length)))throw new Error("Certificados FINALLY ausentes o publicados en resultado bloqueado.");
  if(labeledWhile&&(!Array.isArray(r.labeledWhileCertificates)||(!r.constructionComplete&&r.labeledWhileCertificates.length)))throw new Error("Certificados de etiqueta ausentes o parciales.");
  if(availableElse&&(!Array.isArray(r.availableElseCertificates)||(!r.constructionComplete&&r.availableElseCertificates.length)))throw new Error("Certificados ELSE ausentes o parciales.");
  report=r;scopePage=0;declarationPage=0,typedPage=0;draw();
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted){read.disabled=false;readTyped.disabled=false;readRich.disabled=false;readFinally.disabled=false;readLabel.disabled=false;readElse.disabled=false;}}}
 function origins(host,slices){
  for(const slice of slices){host.append(element("p",`Virtual ${slice.virtualOffset}+${slice.virtualLength}: ${slice.kind}. ${slice.sourceUnitPath?`${slice.sourceUnitPath}, byte fisico ${slice.sourceByteOffset}`:"Generado: no son bytes fisicos"}. Invocacion: ${slice.occurrenceId??"raiz"}.`,"compact"));if(slice.sourceUnitPath&&slice.sourceEvidenceId)host.append(ruleCandidateEvidenceButton(slice.sourceEvidenceId,revision,params,signal,"Abrir segmento fuente (rango contenedor)"));}
 }
 function paged(label,items,page,setPage,row){
  const section=element("section"),start=page*25;section.append(element("h4",label),element("p",`${items.length?start+1:0}-${Math.min(start+25,items.length)} de ${items.length}`));items.slice(start,start+25).forEach(item=>section.append(row(item)));
  const prev=codeButton(label+" anteriores",()=>{if(!signal.aborted){setPage(page-1);draw();}},false),next=codeButton(label+" siguientes",()=>{if(!signal.aborted){setPage(page+1);draw();}},false);prev.disabled=page===0;next.disabled=start+25>=items.length;section.append(prev,next);output.append(section);
 }
 function draw(){output.replaceChildren();status.textContent=report.constructionComplete?"Construccion candidata completa en este subconjunto; no valida enlaces de usos.":"Construccion bloqueada: no se inventaron ambitos ni declaraciones.";
  output.append(element("p","NO resuelve usos ni herencia. No demuestra expansion efectiva o ejecucion. /1 y /2 permanecen intactos; los offsets siguientes son virtuales.","badge warning"));
  if(!report.typedDeclarations&&typeof renderExpandedDiagnostics==="function")renderExpandedDiagnostics(output,baseline,report,params,revision,signal);
  if(!report.typedDeclarations&&typeof renderOpaqueNominalNames==="function")renderOpaqueNominalNames(output,baseline,report,params,revision,signal);
  if(!report.constructionComplete){output.append(element("p",report.blockReasons.join(" · ")));return;}
  paged("Ambitos",report.scopes,scopePage,p=>scopePage=p,s=>{const d=element("details"),parent=report.scopes.find(x=>x.id===s.parentId);d.append(element("summary",`${s.kind}: ${s.name}`),element("p",`Padre nominal: ${parent?.name??"ninguno"}. Extension virtual ${s.virtualExtent.byteOffset}+${s.virtualExtent.byteLength}.`));origins(d,s.headerOrigins);return d;});
  const labels={OwnDeclarationCandidate:"Declaracion propia candidata",LocalDeclarationCandidate:"Declaracion local candidata",LocalShadowCandidate:"Sombreado local candidato",AmbiguousSameScope:"Ambigua: varias declaraciones en el mismo ambito"};
  paged("Declaraciones",report.declarations,declarationPage,p=>declarationPage=p,d=>{const node=element("details"),scope=report.scopes.find(s=>s.id===d.scopeId);node.append(element("summary",`${d.declaration.name}: ${labels[d.status]??d.status}`),element("p",`Ambito: ${scope?.name??"desconocido"}. Coincidencias en ambito: ${d.sameScopeDeclarationIds.length}. Miembros propios potencialmente ocultos: ${d.shadowedOwnDeclarationIds.length}. No enlaza accesos.`));origins(node,d.origins);return node;});
  if(report.typedDeclarations){
   output.append(element("p","Binding de usos bloqueado: "+report.useBindingBlockReasons.join("; "),"badge warning"));
   for(const c of report.terminalFinallyCertificates??[]){const node=element("details");node.append(element("summary",`FINALLY terminal: ${c.cleanupStatements} sentencias de limpieza sintactica`),element("p","No garantiza ejecucion, orden ni exito. No introduce declaraciones."));origins(node,c.origins);output.append(node);}
   for(const c of report.labeledWhileCertificates??[]){const node=element("details");node.append(element("summary",`Etiqueta de DO WHILE: ${c.label}`),element("p","Propiedad textual; no resuelve LEAVE/RETRY ni acredita ejecucion."));origins(node,c.origins);output.append(node);}
   for(const c of report.availableElseCertificates??[]){const node=element("details");node.append(element("summary",`IF AVAILABLE ${c.bufferName}: ELSE asociado textualmente`),element("p","No prueba disponibilidad, tipos, efectos ASSIGN ni ejecucion de rama."));origins(node,c.origins);output.append(node);}
   paged("Datos tipados",report.typedDeclarations,typedPage,p=>typedPage=p,d=>{const node=element("details"),scope=report.scopes.find(s=>s.id===d.scopeId);node.append(element("summary",`${d.declaration.kind}: ${d.declaration.name} (${d.status})`),element("p",`Ambito nominal: ${scope?.name??"desconocido"}. Padre de clausula: ${d.declaration.parentId??"no aplica"}. No es binding AVM.`));for(const o of d.declaration.options??[])node.append(element("p",`${o.kind}: ${o.value} (${o.valueKind}); sintaxis sin evaluar.`));for(const f of d.declaration.indexFields??[])node.append(element("p",`Campo de indice: ${f.name} ${f.order??"orden no explicitado"}.`));for(const r of d.declaration.relationFields??[])node.append(element("p",`Par de relacion: ${r.parentField} -> ${r.childField}; no demuestra binding.`));for(const t of d.targets)node.append(element("p",`${t.name}: ${t.status}, ${t.candidateDeclarationIds.length} candidatos de sintaxis ${t.expectedKind}.`));origins(node,d.origins);return node;});
   if(report.version==="abl-expanded-nominal-scopes/3")renderExplicitTypedObjectUses(output,baseline,report,params,revision,signal);
   else if(report.version==="abl-expanded-nominal-scopes/7"&&!consumersMounted){consumerController=new AbortController();consumersMounted=true;renderExpandedUseContrast(consumerHost,baseline,report,params,revision,consumerController.signal,true,true);renderRichTypedHandleUses(consumerHost,baseline,report,params,revision,consumerController.signal,true);}
   else if(report.version!=="abl-expanded-nominal-scopes/7")output.append(element("p","Este contrato conserva clausulas; consumidores de usos anteriores no se activan."));
   return; // /3 must never enter scalar-use consumers designed for /2.
  }
  if(typeof renderIncludedSimpleUses==="function")renderIncludedSimpleUses(output,baseline,report,params,revision,signal);
  if(typeof renderIncludedDependencies==="function")renderIncludedDependencies(output,baseline,report,params,revision,signal);
  if(typeof renderExpandedUseContrast==="function")renderExpandedUseContrast(output,baseline,report,params,revision,signal);
 }
 const historical=element("details");historical.append(element("summary","Contratos historicos de ambito"),read,readTyped,readRich,readFinally,readLabel);panel.append(readElse,historical,status,output,consumerHost);host.append(panel);
}

function renderExplicitTypedObjectUses(host,baseline,expanded,params,revision,signal){
 const section=element("section"),status=element("p","Solo ASSIGN h = DATASET nombre:HANDLE o TEMP-TABLE nombre:HANDLE. No enlaza h ni evalua handles."),output=element("div");let busy=false,report=null,page=0;
 const read=codeButton("Buscar usos explicitos de objetos tipados",()=>void run(),false);
 async function run(){if(busy||signal.aborted)return;busy=true;read.disabled=true;output.replaceChildren();try{
  const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/own-member-references/typed-object-uses",params,{generation:baseline.generation,structureResultId:baseline.structureResultId,dataResultId:baseline.dataResultId,includeMapId:expanded.includeMapId,expectedExpandedId:expanded.id}),{signal});if(signal.aborted)return;
  if(r.version!=="abl-explicit-object-uses/1"||r.expanded?.id!==expanded.id||r.effectiveBindingVerified!==false||r.runtimeVerified!==false||r.inheritanceSearched!==false||!Array.isArray(r.uses)||!Array.isArray(r.skippedStatements)||!Array.isArray(r.blockReasons)||r.scanComplete!==(r.blockReasons.length===0)||(!r.scanComplete&&r.uses.length))throw new Error("Usos tipados ajenos o certeza incompatible.");
  report=r;page=0;draw();
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)read.disabled=false;}}
 function cite(node,slices,label){for(const s of slices){node.append(element("p",`${s.sourceUnitPath??"generado"}, byte ${s.sourceByteOffset??"?"}; invocacion ${s.occurrenceId??"raiz"}.`));if(s.sourceEvidenceId)node.append(ruleCandidateEvidenceButton(s.sourceEvidenceId,revision,params,signal,label));}}
 function draw(){output.replaceChildren();status.textContent=report.scanComplete?`${report.uses.length} usos candidatos; ${report.skippedStatements.length} sentencias excluidas. No es busqueda exhaustiva ni binding AVM.`:"Busqueda bloqueada: "+report.blockReasons.join("; ");
  for(const use of report.uses.slice(page*25,page*25+25)){const row=element("details");row.append(element("summary",`${use.objectKind} ${use.name}: ${use.status}`),element("p",`Candidatos: ${use.candidateDeclarationIds.length}. Declaracion seleccionada solo nominalmente: ${use.declarationId??"ninguna"}.`));cite(row,use.origins,"Abrir fuente del uso");const declaration=expanded.typedDeclarations.find(d=>d.declaration.id===use.declarationId);if(declaration)cite(row,declaration.origins,"Abrir fuente de la declaracion candidata");output.append(row);}
  const previous=codeButton("Usos anteriores",()=>{if(!signal.aborted){page--;draw();}},false),next=codeButton("Usos siguientes",()=>{if(!signal.aborted){page++;draw();}},false);previous.disabled=page===0;next.disabled=(page+1)*25>=report.uses.length;output.append(previous,next,element("p","Exclusiones: "+[...new Set(report.skippedStatements.map(s=>s.reason))].join("; ")));
 }
 section.append(read,status,output);host.append(section);
}





function renderRichTypedHandleUses(host,baseline,expanded,params,revision,signal,autoRead=false){
 const section=element("section"),status=element("p","Con ASSIGN opcional: h = DATASET nombre:HANDLE o TEMP-TABLE nombre:HANDLE. No enlaza h ni evalua handles."),output=element("div");let busy=false,report=null,page=0;
 const read=codeButton("Contrastar handles propios sobre nominal /7",()=>void run(),false);
 async function run(){if(busy||signal.aborted)return;busy=true;read.disabled=true;output.replaceChildren();try{
  const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/own-member-references/rich-typed-handle-uses",params,{generation:baseline.generation,structureResultId:baseline.structureResultId,dataResultId:baseline.dataResultId,includeMapId:expanded.includeMapId,expectedExpandedId:expanded.id}),{signal});if(signal.aborted)return;
  if(r.version!=="abl-own-typed-handle-uses/1"||r.expanded?.id!==expanded.id||r.effectiveBindingVerified!==false||r.runtimeVerified!==false||r.inheritanceSearched!==false||!Array.isArray(r.uses)||!Array.isArray(r.skippedStatements)||!Array.isArray(r.blockReasons)||r.scanComplete!==(r.blockReasons.length===0)||(!r.scanComplete&&r.uses.length))throw new Error("Usos tipados ajenos o certeza incompatible.");
  report=r;page=0;draw();
 }catch(e){if(!signal.aborted)status.textContent=e.message;}finally{busy=false;if(!signal.aborted)read.disabled=false;}}
 function cite(node,slices,label){for(const s of slices){node.append(element("p",`${s.sourceUnitPath??"generado"}, byte ${s.sourceByteOffset??"?"}; invocacion ${s.occurrenceId??"raiz"}.`));if(s.sourceEvidenceId)node.append(ruleCandidateEvidenceButton(s.sourceEvidenceId,revision,params,signal,label));}}
 function draw(){output.replaceChildren();status.textContent=report.scanComplete?`${report.uses.length} usos candidatos; ${report.skippedStatements.length} sentencias excluidas. No es busqueda exhaustiva ni binding AVM.`:"Busqueda bloqueada: "+report.blockReasons.join("; ");
  for(const use of report.uses.slice(page*25,page*25+25)){const row=element("details");row.append(element("summary",`${use.objectKind} ${use.name}: ${use.status}`),element("p",`Candidatos: ${use.candidateDeclarationIds.length}. Declaracion seleccionada solo nominalmente: ${use.declarationId??"ninguna"}.`));cite(row,use.origins,"Abrir fuente del uso");const declaration=expanded.typedDeclarations.find(d=>d.declaration.id===use.declarationId);if(declaration)cite(row,declaration.origins,"Abrir fuente de la declaracion candidata");output.append(row);}
  const previous=codeButton("Usos anteriores",()=>{if(!signal.aborted){page--;draw();}},false),next=codeButton("Usos siguientes",()=>{if(!signal.aborted){page++;draw();}},false);previous.disabled=page===0;next.disabled=(page+1)*25>=report.uses.length;output.append(previous,next,element("p","Exclusiones: "+[...new Set(report.skippedStatements.map(s=>s.reason))].join("; ")));
 }
 section.append(read,status,output);host.append(section);if(autoRead)void run();
}








