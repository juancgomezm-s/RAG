"use strict";
// One query entry; never infer that documentary illustrations establish a transactional value.
(async () => {
  const nav = document.getElementById("common-query-sources"), documents = document.getElementById("document-query"), business = document.getElementById("operations-root");
  if (!nav || !documents || !business) return;
  try {
    const response = await fetch("/api/operations/catalog", { cache: "no-store" });
    if (!response.ok) return; // No synthetic operation is offered in an ordinary unconfigured host.
    const catalog = await response.json();
    await startOperations(business, catalog); nav.hidden = false;
    const render = () => {
      const hash = location.hash.slice(1), question = hash.indexOf("?");
      const operations = hash.startsWith("consulta?") && new URLSearchParams(hash.slice(question + 1)).get("fuente") === "operaciones";
      documents.hidden = operations; business.hidden = !operations;
      for (const [id, selected] of [["query-documents-tab", !operations], ["query-business-tab", operations]]) {
        const tab = document.getElementById(id);
        if (selected) tab.setAttribute("aria-current", "page"); else tab.removeAttribute("aria-current");
      }
      document.dispatchEvent(new Event("rag-query-source-changed"));
    };
    window.addEventListener("hashchange", render); render();
  } catch { nav.hidden = true; } // Documentary query remains usable when this optional catalogue is unavailable.
})();
