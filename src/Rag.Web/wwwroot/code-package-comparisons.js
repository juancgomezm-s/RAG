"use strict";
async function showCodePackageComparisons(host, params, revision, signal) {
  const panel = element("section", null, "panel"), controls = element("div", null, "code-actions"), details = element("div");
  panel.append(element("h2", "Comparar expedientes de código"), element("p", "Preparar y ejecutar son acciones separadas. Compara propuestas y procedencia, no comportamiento ni política; no fusiona ni acepta reglas.", "compact muted"));
  const status = element("p", "", "compact"); status.setAttribute("role", "status");
  function select(label) { const box = element("label", label), input = element("select"); box.append(input); controls.append(box); return input; }
  const before = select("Expediente anterior"), after = select("Posterior vigente"), plans = select("Plan"), results = select("Resultado");
  const beforeAudit = select("Auditoría anterior (opcional)"), afterAudit = select("Auditoría posterior (opcional)");
  const profileLabel = element("label", "Permitir cambio de perfil explícitamente"), profile = element("input"); profile.type = "checkbox"; profileLabel.append(profile); controls.append(profileLabel);
  const packages = new Map(); let catalog = null, offset = 0, pairOffset = 0, pairTotal = 0, busy = false, uncertain = false, confirmedWrite = "";
  const base = "/revisions/" + encodeURIComponent(revision.id) + "/package-comparisons";
  const url = (suffix = "", query = {}) => codeApiUrl(base + suffix, params, { generation: revision.generation, ...query });
  function fill(input, rows, label) { const old = input.value; input.replaceChildren(element("option", "Selecciona")); input.children[0].value = "";
    for (const row of rows) { const option = element("option", label(row)); option.value = row.id; input.append(option); } input.value = rows.some(row => row.id === old) ? old : ""; }
  function sync() { refresh.disabled = busy; previous.disabled = busy || offset === 0; next.disabled = busy || !catalog || offset + 50 >= catalog.total;
    prepare.disabled = busy || uncertain || !catalog || catalog.readOnly || !before.value || !after.value || before.value === after.value;
    run.disabled = busy || uncertain || !catalog || catalog.readOnly || !plans.value; read.disabled = busy || !results.value;
    pairsPrevious.disabled = busy || pairOffset === 0; pairsNext.disabled = busy || pairOffset + 20 >= pairTotal;
    for (const input of [before,after,plans,results,profile,beforeAudit,afterAudit]) input.disabled = busy; }
  async function catalogRead() { catalog = null; const data = await api(url("", {offset}), {signal}); if (signal.aborted) return;
    if (data.snapshotId !== revision.id || data.generation !== revision.generation || !Array.isArray(data.packages)) throw new Error("Catálogo fuera de revisión.");
    catalog = data; for (const row of data.packages) packages.set(row.id, row);
    const rows = [...packages.values()]; fill(before, rows, r => `${r.id} · revisión ${r.createdRevision}${r.current ? "" : " · histórico"}`);
    fill(after, rows.filter(r => r.canBeAfter), r => r.id); fill(plans, data.plans, r => `${r.id} · ${r.state}`); fill(results, data.results, r => `${r.id} · ${r.pairs} pares`);
    auditChoices();
    status.textContent = `${offset + data.packages.length} de ${data.total} expedientes recorridos. ${data.scopeStatement}` + (data.historyLimited ? " Historial de planes/resultados limitado a los últimos 100." : ""); }
  function auditChoices() {
    const rows = catalog?.audits || [];
    fill(beforeAudit, rows.filter(r=>r.packageId===before.value), r=>`${r.id} · ${r.finishedUtc} · ${r.complete ? "sin truncar" : "truncada"} · ${r.verifiedUnits ?? "?"}/${r.unitCount ?? "?"} unidades verificadas`);
    fill(afterAudit, rows.filter(r=>r.packageId===after.value), r=>`${r.id} · ${r.finishedUtc} · ${r.complete ? "sin truncar" : "truncada"} · ${r.verifiedUnits ?? "?"}/${r.unitCount ?? "?"} unidades verificadas`);
  }
  async function work(action, writing = false) { if (busy || signal.aborted || (writing && uncertain)) return; busy = true; if (writing) confirmedWrite = ""; sync();
    try { await action(); } catch(error) { if (!signal.aborted) { if(writing) uncertain = true; status.textContent = (writing && confirmedWrite ? confirmedWrite + " La actualización de pantalla falló. " : "") + (error.message || "Operación fallida.") + (writing ? " No se reintenta. Actualiza el catálogo antes de otra escritura." : ""); } }
    finally { busy = false; if (!signal.aborted) sync(); } }
  const refresh = codeButton("Actualizar catálogo", () => void work(async()=> { packages.clear(); await catalogRead(); uncertain = false; }), false);
  const previous = codeButton("Expedientes anteriores", () => void work(async()=>{offset=Math.max(0,offset-50);await catalogRead();}), true);
  const next = codeButton("Más expedientes", () => void work(async()=>{offset+=50;await catalogRead();}), true);
  const prepare = codeButton("Preparar comparación", () => void work(async()=>{
    const body = { expectedSnapshotId: revision.id, expectedGeneration: revision.generation, beforePackageId: before.value, afterPackageId: after.value,
      spec: { key: "web-" + Date.now().toString(36), pairs: [], matchUniqueConcepts: true, allowProfileChange: profile.checked, beforeAuditId: beforeAudit.value || null, afterAuditId: afterAudit.value || null } };
    const plan = await api(url("/prepare"), {method:"POST",body:JSON.stringify(body),signal}); if(signal.aborted)return; confirmedWrite="Plan preparado: " + plan.id + ".";
    await catalogRead(); plans.value=plan.id; status.textContent="Plan preparado. Aún no ejecutado.";
  },true),true);
  const run = codeButton("Ejecutar comparación", () => void work(async()=>{
    const report=await api(url("/plans/"+encodeURIComponent(plans.value)+"/run"),{method:"POST",body:JSON.stringify({expectedSnapshotId:revision.id,expectedGeneration:revision.generation}),signal});if(signal.aborted)return; confirmedWrite="Ejecución confirmada: " + (report.resultId || report.taskState) + ".";
    await catalogRead();if(report.resultId)results.value=report.resultId;status.textContent=report.scopeStatement;
  },true),true);
  async function readDetails(){ details.replaceChildren(); pairTotal = 0; const data=await api(url("/results/"+encodeURIComponent(results.value),{offset:pairOffset}),{signal});if(signal.aborted)return;
    if(data.resultId!==results.value)throw new Error("Resultado sustituido.");pairTotal=data.total;details.replaceChildren();
    details.append(element("h3",data.decision),element("p",data.scopeStatement),element("p",`${data.total} pares; ${data.addedCount} altas; ${data.removedCount} retiros; ${data.ambiguityCount} ambigüedades. Perfil cambiado: ${data.profileChanged ? "sí" : "no"}.`));
    if(data.limited)details.append(element("p","Listas de altas/retiros/ambigüedades limitadas a 100 entradas; totales completos conservados.","badge warning"));
    for(const pair of data.pairs){const card=element("article",null,"code-rule-candidate-card");card.append(element("h4",`${pair.beforeKey} → ${pair.afterKey} · ${pair.matchKind}`),element("p",`Dependencias: ${pair.dependencyStatus}`));
      for(const field of pair.fields){card.append(element("strong",`${field.kind} · ${field.status}`),element("p","Antes: "+(field.before?.proposal ?? "Desconocido")),element("p","Después: "+(field.after?.proposal ?? "Desconocido")));
        for(const evidence of field.evidence)card.append(element("p",`${evidence.locatorId}: ${evidence.status}; archivo cambiado: ${evidence.sourceFileChanged}; procedencia cambiada: ${evidence.provenanceChanged}`,"compact muted"));}details.append(card);}
    for(const key of data.added)details.append(element("p","Alta: "+key));for(const key of data.removed)details.append(element("p","Retiro: "+key));
    for(const item of data.ambiguities)details.append(element("p",`Ambigüedad ${item.concept}: ${item.reason}`)); }
  const read=codeButton("Ver resultado",()=>void work(async()=>{pairOffset=0;await readDetails();}),true);
  const pairsPrevious=codeButton("Pares anteriores",()=>void work(async()=>{pairOffset=Math.max(0,pairOffset-20);await readDetails();}),true);
  const pairsNext=codeButton("Más pares",()=>void work(async()=>{pairOffset+=20;await readDetails();}),true);
  for(const input of [before,after,plans,results])input.addEventListener("change",()=>{if(input===before||input===after)auditChoices();if(input===results){pairOffset=0;pairTotal=0;details.replaceChildren();}sync();});
  controls.append(refresh,previous,next,prepare,run,read);panel.append(controls,status,details,pairsPrevious,pairsNext);host.append(panel);sync();await work(catalogRead);
  if (!signal.aborted && typeof showCodeEvidenceAudits === "function") await showCodeEvidenceAudits(host, params, revision, signal);
}
