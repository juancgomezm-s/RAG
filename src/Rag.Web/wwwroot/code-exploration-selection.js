"use strict";
async function createExplorationSelector(host,params,revision,generation,kind,limit,signal){
 const chosen=new Set(),controls=element("div",null,"code-actions"),query=element("input"),list=element("div"),summary=element("p"),status=element("p");query.maxLength=160;query.setAttribute("aria-label",kind==="schemas"?"Filtrar esquema":"Filtrar unidad");
 let loading=false,locked=false,offset=0,more=false,total=0,globalTotal=0;const boxes=[];
 function sync(){search.disabled=loading||locked;next.disabled=loading||locked||!more;previous.disabled=loading||locked||offset===0;clear.disabled=loading||locked||chosen.size===0;query.disabled=loading||locked;for(const box of boxes)box.disabled=loading||locked;summary.textContent=`${chosen.size}/${limit} seleccionados en todas las páginas. ${total} coincidencias de ${globalTotal} rutas globales.`;}
 function toggle(path,checked,box){if(checked&&chosen.size>=limit){box.checked=false;status.textContent=`Máximo ${limit} rutas por recorrido.`;return;}if(checked)chosen.add(path);else chosen.delete(path);sync();}
 async function load(position){if(loading||locked||signal.aborted)return;loading=true;sync();const expectedQuery=query.value;
  try{const r=await api(codeApiUrl("/revisions/"+encodeURIComponent(revision.id)+"/exploration/selection",params,{generation,kind,q:expectedQuery,offset:position}),{signal});if(signal.aborted)return;
   if(r.snapshotId!==revision.id||r.generation!==generation||r.kind!==kind||r.query!==expectedQuery||r.offset!==position)throw new Error("Catálogo de otro corte o filtro.");
   list.replaceChildren();boxes.length=0;offset=r.offset;more=r.hasMore;total=r.total;globalTotal=r.globalTotal;
   for(const path of r.paths){const label=element("label",null,"check-label"),box=element("input");box.type="checkbox";box.checked=chosen.has(path);box.addEventListener("change",()=>toggle(path,box.checked,box));label.append(box,element("span",path));list.append(label);boxes.push(box);}
   status.textContent=`Mostrando ${r.paths.length} rutas desde ${offset}. Las selecciones fuera de esta página permanecen incluidas.`;
  }catch(e){if(!signal.aborted){more=false;status.textContent=e.message;}}finally{loading=false;if(!signal.aborted)sync();}}
 const search=codeButton("Buscar rutas",()=>void load(0),false),previous=codeButton("Página anterior",()=>void load(Math.max(0,offset-100)),true),next=codeButton("Página siguiente",()=>void load(offset+100),true),clear=codeButton("Vaciar selección",()=>{chosen.clear();for(const box of boxes)box.checked=false;sync();},true);
 query.addEventListener("change",()=>{offset=0;more=false;list.replaceChildren();boxes.length=0;status.textContent="Filtro modificado; busca de nuevo. La selección se conserva.";sync();});
 for(const button of [search,previous,next,clear])button.type="button";controls.append(query,search,previous,next,clear);host.append(controls,summary,status,list);await load(0);
 return {values:()=>[...chosen].sort(),setLocked:value=>{locked=value;sync();},busy:()=>loading};
}
