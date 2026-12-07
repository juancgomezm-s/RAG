"use strict";
window.renderSourcePageAnswer=function({area,answer,element,isCurrent,openEvidence,compact=false}){
  if(!answer||!isCurrent())return;
  if(compact&&(!answer.origin||!answer.citation))return;
  const base=answer.citation?`/api/evidence/${encodeURIComponent(answer.citation.resultId)}/${encodeURIComponent(answer.citation.id)}/`:null;
  const figures=(answer.figures??[]).filter(f=>{
    try{const url=new URL(f.imageUrl,location.origin);return base&&url.origin===location.origin&&url.pathname.startsWith(base);}catch{return false;}
  });
  if(compact&&!answer.fields?.length&&!answer.passages?.length&&!figures.length)return;
  const panel=element("section",null,"panel source-page-answer");area.append(panel);
  panel.append(element("h2",answer.label??"Ficha del documento"));
  if(!compact||!answer.origin||!answer.citation)panel.append(element("p",answer.message));
  if(!answer.origin||!answer.citation)return;
  const origin=answer.origin;
  panel.append(element("p",origin.document+" · página original "+origin.page));
  if(answer.fields?.length){
    const facts=element("dl",null,"product-facts");
    for(const field of answer.fields)facts.append(element("dt",field.label),element("dd",field.text));
    panel.append(facts);
  }else if(answer.passages?.length){
    const list=element("ul",null,"product-passages");
    for(const passage of answer.passages)list.append(element("li",passage.text));
    panel.append(list);
  }else if(!compact)panel.append(element("p","No hay una ficha breve verificada. Puedes consultar la cita.","muted"));
  const cite=element("button","Ver cita de la página "+origin.page,"secondary");cite.type="button";
  cite.addEventListener("click",()=>{if(isCurrent())openEvidence(Number.isInteger(answer.citation.page)?answer.citation:{...answer.citation,sourcePage:origin.page});});if(!compact)panel.append(cite);
  for(const f of figures){
    const figure=element("figure"),img=element("img");img.src=f.imageUrl;img.alt=f.caption+" - ilustración, página "+f.page;img.style.maxWidth="min(100%, 30rem)";img.style.height="auto";
    const note=element("p","Cargando ilustración de la ficha.","muted");
    img.addEventListener("load",()=>{if(isCurrent())note.textContent="";});
    img.addEventListener("error",()=>{img.remove();if(isCurrent())note.textContent="Ilustración no disponible; verifica permiso y versión. No se sustituye por otra imagen.";});
    const proof=element("details");proof.append(element("summary","Versión y procedencia"),element("p","PDF SHA256: "+f.sourceSha256),element("p","Figura SHA256: "+f.figureSha256),element("p","Región de la página: "+f.region.join(", ")));
    figure.append(img,element("figcaption",f.caption+" · página "+f.page),note,proof);panel.append(figure);
  }
  if(compact)panel.append(cite);
  if(compact&&!figures.length)panel.append(element("p","Ilustración no disponible para esta ficha.","muted"));
};
window.renderPdfFigures = function ({ area, citations, query, isCurrent, canIngest, api, element }) {
  const panel = element("section", null, "panel pdf-figures");
  area.append(panel);
  const seen = new Set();
  let count = 0;
  const pending = [];
  for (const citation of citations.filter(c => Number.isInteger(c.page)).slice(0, 8)) {
    const slot = element("div"); panel.append(slot);
    const base = `/api/evidence/${encodeURIComponent(citation.resultId)}/${encodeURIComponent(citation.id)}`;
    async function load() {
      try {
        const report = await api(base + "/figures?query=" + encodeURIComponent(query));
        if (!isCurrent() || !area.contains(panel)) return;
        slot.replaceChildren();
        if (report.state === "NotGenerated" && canIngest) {
          const button = element("button", "Ingerir figuras de " + citation.unitPath, "secondary");
          button.type = "button";
          button.addEventListener("click", async () => {
            if (!isCurrent()) return;
            button.disabled = true;
            try {
              await api("/api/library/maintenance/pdf-figures", { method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ resultId: citation.resultId, evidenceId: citation.id }) });
              if (isCurrent()) await load();
            } catch (error) { if (isCurrent()) slot.replaceChildren(element("p", "No se completó la ingesta visual. " + error.message, "alert")); }
          });
          slot.append(button); return;
        }
        for (const f of report.figures ?? []) {
          const key = f.sourceSha256 + ":" + f.contentVersionId + ":" + f.id;
          if (seen.has(key) || count >= 4) continue;
          seen.add(key); count++;
          const figure = element("figure"); const img = element("img");
          img.src = f.imageUrl; img.alt = f.caption || "Figura original de la página " + f.page;
          img.loading = "lazy"; img.style.maxWidth = "100%"; img.style.height = "auto";
          img.addEventListener("error", () => { img.remove(); figure.append(element("p", "Imagen no disponible; verifica acceso y versión de la fuente.")); });
          const caption = element("figcaption", citation.unitPath + " · página " + f.page + " · " + f.caption);
          caption.append(element("p", f.captionKind === "nearby-text" ? "Texto cercano, sin interpretación de la imagen." : "Pie de figura declarado."));
          const link = element("a", "Abrir página original"); link.href = f.originalUrl; link.target = "_blank"; link.rel = "noopener noreferrer";
          const details = element("details"); details.append(element("summary", "Versión y procedencia"),
            element("p", "Documento SHA256: " + f.sourceSha256), element("p", "Versión: " + f.contentVersionId),
            element("p", "Figura SHA256: " + f.figureSha256), element("p", "Región: " + f.region.join(", ")));
          figure.append(img, caption, link, details); slot.append(figure);
        }
      } catch (error) { if (isCurrent() && area.contains(panel)) slot.replaceChildren(element("p", "Evidencia visual no disponible; la respuesta textual se conserva.", "muted")); }
    }
    pending.push(load());
  }
  return Promise.all(pending);
};
