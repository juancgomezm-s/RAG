"use strict";
window.renderVisualWalkthrough = function ({area,citations,isCurrent,canIngest,api,element,compact=false}) {
  const pending=[],seen=new Set();
  for(const c of citations.filter(c=>!c.page&&!c.csv&&!c.docx).slice(0,8)){
    const key=c.resultId+":"+c.unitPath;if(seen.has(key))continue;seen.add(key);
    const section=element("section",null,"panel visual-walkthrough");area.append(section);
    const base=`/api/evidence/${encodeURIComponent(c.resultId)}/${encodeURIComponent(c.id)}/walkthrough`;
    async function load(){
      try{
        const report=await api(base);
        if(!isCurrent()||!area.contains(section))return;
        section.replaceChildren();if(report.state==="NotWalkthrough"){section.remove();return;}
        if(report.unitPath!==(c.unitPath||c.document)||(c.sourceSha256&&report.sourceSha256!==c.sourceSha256)||((c.contentVersionId||c.snapshotId)&&report.contentVersionId!==(c.contentVersionId||c.snapshotId)))throw new Error("Otra fuente o versión.");
        const local=(url,pathname)=>{try{const u=new URL(url,location.origin);return u.origin===location.origin&&u.pathname===pathname&&!u.search&&!u.hash?u.href:null;}catch{return null;}};
        section.append(element("h2",report.goal),element("p",`${report.application} · versión ${report.applicationVersion} · rol documentado: ${report.role}`));if(!compact)section.append(element("p",report.scope,"muted"));
        const list=element("ol");
        for(const step of report.steps){
          const item=element("li");item.append(element("h3",compact?step.screen:`${step.order}. ${step.screen}`),element("p",`Acción: ${step.action}`),element("p",`Condición: ${step.condition}`));
          const verification=step.verification==="RecordedBrowser"?"Transición registrada en navegador según la fuente; no ejecutada por el RAG.":step.verification==="FixtureDom"?"Verificada en fixture DOM simulado; pendiente de observación en navegador.":"Transición sin verificar; no se extrapola la ruta.";
          if(!compact||step.verification==="Unverified")item.append(element("p",verification));
          if(step.nextId&&!compact)item.append(element("p",`Siguiente paso documentado: ${step.nextId}`));
          const imageUrl=local(step.imageUrl,base+"/captures/"+encodeURIComponent(step.id));
          if(step.imageState==="Available"&&imageUrl){
            const image=element("img");image.src=imageUrl;image.alt=step.screen;image.loading="lazy";
            image.style.maxWidth="100%";image.style.height="auto";
            image.addEventListener("error",()=>{image.remove();item.append(element("p","Captura no disponible; el paso documentado se conserva."));});item.append(image);
            if(!compact)item.append(element("p",step.captureKind==="SyntheticFixture"?"Imagen sintética de ensayo; no es una captura original.":"Captura del registro autorizado de la fuente."));
          }else item.append(element("p","Sin captura disponible. Se conserva el paso y su evidencia textual.","muted"));
          const source=element("details");source.append(element("summary",`Fuente: ${report.unitPath} · línea ${step.source.line}`),element("p",step.source.quote),
            element("p",`Documento SHA256: ${report.sourceSha256}`),element("p",`Versión de contenido: ${report.contentVersionId}`),element("p",`Rango UTF-8: ${step.source.utf8Offset} + ${step.source.utf8Length}`),element("p",`SHA256 de cita: ${step.source.sha256}`));
          if(compact)source.append(element("p",verification),element("p",step.captureKind));
          const original=local(report.originalUrl,base.slice(0,-"/walkthrough".length)+"/text");if(original){const link=element("a","Abrir registro original");link.href=original;link.target="_blank";link.rel="noopener noreferrer";source.append(link);}item.append(source);
          if(canIngest&&step.imageState!=="Available"&&step.expectedCaptureSha256){
            const label=element("label","Ingerir PNG autorizado de este paso ");const input=element("input");input.type="file";input.accept="image/png";
            input.addEventListener("change",async()=>{
              if(!isCurrent()||!input.files?.length)return;
              const file=input.files[0];input.disabled=true;
              try{
                if(file.size>1048576)throw new Error("El PNG supera 1 MiB.");
                const bytes=new Uint8Array(await file.arrayBuffer());const hash=Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",bytes)),b=>b.toString(16).padStart(2,"0")).join("");
                if(hash!==step.expectedCaptureSha256)throw new Error("La imagen no coincide con la huella del registro.");
                let binary="";for(const b of bytes)binary+=String.fromCharCode(b);
                if(!isCurrent())return;
                await api("/api/library/maintenance/walkthrough-captures",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({resultId:c.resultId,evidenceId:c.id,captures:[{stepId:step.id,sha256:hash,pngBase64:btoa(binary),kind:step.captureKind}]})});
                if(isCurrent())await load();
              }catch(error){if(isCurrent())item.append(element("p",error.message,"alert"));input.disabled=false;}
            });label.append(input);item.append(label);
          }
          list.append(item);
        }
        section.append(list);
      }catch(error){if(isCurrent()&&area.contains(section))section.replaceChildren(element("p","Recorrido no disponible; no se infieren pasos o permisos.","muted"));}
    }
    pending.push(load());
  }
  return Promise.all(pending);
};
