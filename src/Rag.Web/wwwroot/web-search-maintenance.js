"use strict";
// F8-W: Mantenimientos › Búsqueda web. Estado, miniguía de Brave, comprobación de la variable y búsqueda de prueba.
const webSearchApi = "/api/web-search";
let webSearchController = null;

function clearWebSearchMaintenance() {
  webSearchController?.abort();
  webSearchController = null;
  document.getElementById("web-search-maintenance")?.replaceChildren();
}

async function loadWebSearchMaintenance(variable) {
  webSearchController?.abort();
  const controller = new AbortController();
  webSearchController = controller;
  const host = document.getElementById("web-search-maintenance");
  if (!host) return;
  if (!host.childElementCount) host.replaceChildren(element("p", "Cargando la búsqueda web…", "muted"));
  try {
    const query = variable ? "?variable=" + encodeURIComponent(variable) : "";
    const data = await api(webSearchApi + query, { signal: controller.signal });
    if (!controller.signal.aborted) renderWebSearchMaintenance(host, data, variable);
  } catch (error) {
    if (controller.signal.aborted) return;
    host.replaceChildren(element("p", error.status === 403 ? "Solo un administrador ve esta sección."
      : "No se pudo cargar la búsqueda web. " + (error.message ?? ""), "results-status"));
  }
}

function renderWebSearchMaintenance(host, data, variable) {
  const root = element("div", null, "web-search-maintenance");
  const status = webSearchStatus(data);
  const state = element("section", null, "panel web-search-state");
  state.append(element("h3", "Estado"), element("p", status.title, "web-search-state-title " + status.tone), element("p", status.detail, "compact muted"));
  root.append(state);

  // Prueba real con la configuración activa.
  const test = element("section", null, "panel web-search-test");
  test.append(element("h3", "Probar búsqueda"));
  const form = document.createElement("form");
  const input = document.createElement("input");
  input.type = "search"; input.id = "web-search-test-question"; input.maxLength = 400; input.value = "OpenEdge ABL temp-table";
  input.setAttribute("aria-label", "Búsqueda de prueba");
  const run = element("button", "Probar búsqueda");
  run.type = "submit"; run.disabled = !status.ready;
  const output = element("div", null, "web-search-test-output");
  output.setAttribute("role", "status"); output.setAttribute("aria-live", "polite");
  form.append(input, run);
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    run.disabled = true;
    output.replaceChildren(element("p", "Buscando…", "muted"));
    try {
      const outcome = await api(webSearchApi + "/test", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ question: input.value }) });
      renderWebSearchTest(output, webSearchTestView(outcome));
    } catch (error) {
      output.replaceChildren(element("p", error.message ?? "La prueba no pudo completarse.", "results-status"));
    } finally { run.disabled = !status.ready; }
  });
  test.append(form, element("p", status.ready ? "La prueba consulta el proveedor de verdad y no toca tus documentos ni las conversaciones."
    : "Activa y configura la búsqueda web para poder probarla.", "compact muted"), output);
  root.append(test);

  // Miniguía de Brave.
  const guide = element("section", null, "panel web-search-guide");
  guide.append(element("h3", "Miniguía: configurar Brave Search"));
  const list = element("ol", null, "web-search-steps");
  for (const step of webSearchBraveGuide(data, variable)) {
    const item = element("li", null, step.done ? "done" : "");
    const heading = element("strong", step.title + (step.done ? " ✓" : ""));
    item.append(heading, element("p", step.text, "compact"));
    if (step.command) {
      const code = element("pre", null, "web-search-command");
      code.append(element("code", step.command));
      const copy = element("button", "Copiar orden", "secondary");
      copy.type = "button";
      copy.addEventListener("click", () => { void navigator.clipboard?.writeText(step.command).then(() => { copy.textContent = "Copiada"; }); });
      item.append(code, copy);
    }
    if (step.after) item.append(element("p", step.after, "compact muted"));
    if (step.variable) {
      const check = document.createElement("form");
      check.className = "web-search-variable";
      const name = document.createElement("input");
      name.value = step.variable; name.id = "web-search-variable"; name.setAttribute("aria-label", "Nombre de la variable de entorno");
      name.pattern = "[A-Za-z0-9_]{1,128}"; name.autocomplete = "off"; name.spellcheck = false;
      const button = element("button", "Comprobar variable", "secondary");
      button.type = "submit";
      const result = data.probe && data.probe.name === step.variable
        ? element("span", data.probe.defined ? "Este servidor ve " + data.probe.name + "." : data.probe.name + " no está definida para este servidor (¿reiniciaste el RAG?).",
          data.probe.defined ? "ok" : "warn")
        : element("span", "");
      result.setAttribute("role", "status");
      check.append(name, button, result);
      check.addEventListener("submit", (event) => { event.preventDefault(); void loadWebSearchMaintenance(name.value.trim()); });
      item.append(check);
    }
    if (step.link) {
      const link = element("a", step.link.startsWith("http") ? "Abrir el panel de Brave Search API" : "Abrir Configuración");
      link.href = step.link;
      if (step.link.startsWith("http")) { link.target = "_blank"; link.rel = "noopener noreferrer"; }
      item.append(link);
    }
    list.append(item);
  }
  guide.append(list, element("p", "Con Brave, las preguntas que no encuentran respuesta en tus documentos salen a api.search.brave.com. Si eso no es aceptable, usa SearXNG interno, instalado en tu propia red, con el formato JSON habilitado.", "compact muted"));
  root.append(guide);
  host.replaceChildren(root);
}

function renderWebSearchTest(output, view) {
  const box = element("div", null, view.ok ? "" : "results-status");
  box.append(element("p", view.title, "web-search-state-title " + (view.ok ? "ok" : "warn")));
  if (view.message) box.append(element("p", view.message, "compact muted"));
  if (view.results.length) {
    const list = element("ol", null, "web-search-results");
    for (const r of view.results) {
      const item = element("li");
      const link = element("a", r.title);
      link.href = r.url; link.target = "_blank"; link.rel = "noopener noreferrer nofollow";
      item.append(link, element("span", " · " + r.host, "muted"));
      if (r.snippet) item.append(element("p", r.snippet, "compact muted"));
      list.append(item);
    }
    box.append(list);
  }
  output.replaceChildren(box);
}
