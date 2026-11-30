"use strict";
// Muestra el acceso a Operaciones solo si el servidor tiene habilitado el catálogo de operaciones de negocio.
fetch("/api/operations/catalog", { cache: "no-store" })
  .then(response => { const link = document.getElementById("operations-nav"); if (link) link.hidden = !response.ok; })
  .catch(() => {});
