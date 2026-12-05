"use strict";
async function renderLibraryMigrationAdmin(root) {
  const request=async(path,body)=>{const r=await fetch('/api/library-migration'+path,body===undefined?{cache:'no-store'}:{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});const value=await r.json().catch(()=>({}));return {ok:r.ok,status:r.status,value};};
  const initial=await request('');if(initial.status===403||initial.status===401)return;
  const section=document.createElement('section');section.id='library-index-migration';section.className='panel';
  const make=(tag,text)=>{const n=document.createElement(tag);if(text)n.textContent=text;return n;};
  const heading=make('h2','Almacenamiento de biblioteca');heading.tabIndex=-1;section.append(heading);root.append(section);
  const description=make('p','La migración conserva documentos, citas, ilustraciones y acceso. Sólo convierte la publicación guardada: no publica cambios pendientes de ingerir, no extrae de nuevo ni usa modelos. El respaldo es local y contiene datos: no se descarga desde esta pantalla.');
  const status=make('p');status.setAttribute('role','status');status.setAttribute('aria-live','polite');
  const migrate=make('button','Revisar migración a SQLite'),undo=make('button','Revisar reversión'),refresh=make('button','Actualizar almacenamiento');
  for(const b of [migrate,undo,refresh])b.type='button';
  const details=make('div'),label=make('label'),confirm=make('input'),confirmation=make('span');confirm.type='checkbox';label.append(confirm,confirmation);
  const apply=make('button','Aplicar operación confirmada');apply.type='button';const result=make('p');result.setAttribute('role','status');
  section.append(description,status,migrate,undo,refresh,details,label,apply,result);
  let state=null,preview=null,busy=false;
  const clear=()=>{preview=null;confirm.checked=false;details.replaceChildren();confirmation.textContent='Primero revisa la vista previa.';sync();};
  function sync(){migrate.disabled=busy||!state?.writable||['sqlite-index/1','sqlite-index-generation/1','sqlite-index-generation/2'].includes(state.storage);undo.disabled=busy||!state?.writable||!state?.rollbackAvailable;refresh.disabled=busy;confirm.disabled=busy||!preview?.canApply;apply.disabled=busy||!preview?.canApply||!confirm.checked;}
  async function load(value=null){clear();const r=value?{ok:true,value}:await request('');state=r.ok&&r.value.configured?{...r.value.status,writable:r.value.writable}:null;status.textContent=state?`Biblioteca ${state.library} · ${['sqlite-index/1','sqlite-index-generation/1','sqlite-index-generation/2'].includes(state.storage)?'Índice SQLite':state.storage==='external-index/1'?'Índice externo (external-v1)':'Formato legado'} · ${state.documents} documentos · capacidad ${state.capacity}.`+(state.writable?'':' Host de sólo lectura: el operador debe habilitar mantenimiento para migrar.'):r.ok?'Este host no tiene una biblioteca configurada.':'No se pudo verificar el almacenamiento.';sync();}
  async function review(rollback){if(busy||!state)return;clear();busy=true;sync();result.textContent='Verificando publicación, acceso y respaldo…';try{const r=await request((rollback?'/rollback':'')+'/preview',{library:state.library});if(!r.ok){result.textContent=r.value.error??'No se pudo preparar la vista previa.';return;}preview=r.value;
      details.append(make('p',`Biblioteca ${preview.library}: ${preview.origin} → ${preview.destination}. Publicación ${preview.publication}. Revisión del estado ${preview.stateRevision}.`),make('p',`${preview.documents} documentos; ${preview.visible} visibles; ${preview.audienceRestricted} con audiencia restringida. Sin reextracción ni nuevos embeddings.`));
      for(const b of preview.blockers??[])details.append(make('p',b));
      details.append(make('p','La reversión conserva el formato anterior sólo mientras la biblioteca no tenga cambios posteriores. Se verifican los originales y extracciones retenidos; no restaura otra máquina ni sustituye un respaldo integral.'));
      confirmation.textContent=`Confirmo ${rollback?'revertir':'migrar'} la biblioteca ${preview.library} y la publicación ${preview.publication} de esta vista previa.`;result.textContent=preview.canApply?'Vista previa lista. La confirmación no inicia la operación.':'Hay bloqueos; no se puede aplicar.';
    }catch{result.textContent='No se pudo verificar la operación. Actualiza el estado.';}finally{busy=false;sync();}}
  migrate.addEventListener('click',()=>void review(false));undo.addEventListener('click',()=>void review(true));confirm.addEventListener('change',sync);
  refresh.addEventListener('click',()=>{if(!busy)void load();});
  apply.addEventListener('click',async()=>{if(busy||!preview?.canApply||!confirm.checked)return;const selected=preview;busy=true;sync();result.textContent='Aplicando operación con respaldo verificado…';try{const r=await request((selected.rollback?'/rollback':'')+'/apply',{library:selected.library,previewId:selected.previewId,confirm:true});
      if(r.ok){result.textContent=`${r.value.state==='Converted'?'Migración completada':'Reversión completada'}. Respaldo local verificado · SHA-256 ${r.value.backupSha256}.`;await load();}
      else{clear();result.textContent=r.value.error??'La operación no se confirmó. Actualiza el estado y revisa otra vista previa.';}
    }catch{clear();result.textContent='Se interrumpió la respuesta. Actualiza el estado antes de decidir si reintentar; no se confirma éxito.';}finally{busy=false;sync();}});
  await load(initial.value);
  if (initial.value.configured) window.renderLibraryRetentionAdmin?.(section);
}
if(typeof window!=='undefined')window.renderLibraryMigrationAdmin=renderLibraryMigrationAdmin;
