"use strict";
// F7: marco común de las pantallas de producto. El menú muestra solo lo que el rol de la persona puede usar:
// Preguntar, Documentos, Memoria del equipo y Administración; cada acceso interno conserva su capacidad independiente.
(function () {
  const management = [
    { href: "/settings.html", label: "Configuración", capability: "configure", description: "Ajustar la aplicación y revisar los cambios antes de guardarlos." },
    { href: "/upkeep.html", label: "Uso y mantenimiento", capability: "maintain", description: "Ver el espacio y la memoria que se usan, comprobar la biblioteca y preparar respaldos." },
    { href: "/quality.html", label: "Calidad", capability: "quality", description: "Comprobar si las respuestas mejoran o empeoran y qué documentos conviene revisar." },
    { href: "/connect.html", label: "Conectar un cliente MCP", capability: "connect", description: "Consultar la conexión MCP y emitir una credencial de lectura cuando esté habilitada." },
    { href: "/index.html", label: "Herramientas avanzadas", capability: "advanced", description: "Revisar Código, fuentes, mantenimientos, automatizaciones y operación." }
  ];
  const permitted = (p, item) => p?.can?.[item.capability] === true;
  const hasAdministration = (p) => management.some(item => permitted(p, item));
  const pages = [
    { href: "/ask.html", label: "Preguntar", show: () => true },
    { href: "/documents.html", label: "Documentos", show: (p) => p?.can?.documents === true },
    { href: "/memory.html", label: "Memoria del equipo", show: (p) => p?.can?.memory === true },
    { href: "/admin.html", label: "Administración", show: hasAdministration }
  ];

  function el(tag, attrs, ...children) {
    const node = document.createElement(tag);
    for (const [key, value] of Object.entries(attrs || {})) {
      if (value === undefined || value === null || value === false) continue;
      if (key === "class") node.className = value;
      else if (key === "text") node.textContent = value;
      else node.setAttribute(key, value === true ? "" : value);
    }
    for (const child of children) if (child !== null && child !== undefined) node.append(child);
    return node;
  }

  /** Junto a un acceso, cuántas cosas esperan a la persona. */
  function counted(link, count, title, one, many) {
    link?.querySelector(".rail-count")?.remove();
    if (link && count > 0) link.append(el("span", { class: "rail-count", title }, String(count), el("span", { class: "visually-hidden", text: " " + (count === 1 ? one : many) })));
  }
  const waiting = (count) => counted(document.querySelector('#product-rail [data-page="/memory.html"]'), count, "Propuestas por decidir", "propuesta por decidir", "propuestas por decidir");
  const reviewing = (count) => { for (const link of document.querySelectorAll('#product-rail [data-page="/admin.html"], .admin-directory [href="/quality.html"] h2')) counted(link, count, "Avisos de Calidad", "aviso de Calidad", "avisos de Calidad"); };
  document.addEventListener("rag:waiting", (event) => waiting(event.detail));
  document.addEventListener("rag:reviewing", (event) => reviewing(event.detail));

  async function load() {
    const ask = () => fetch("/api/product", { cache: "no-store" });
    // Sin esta respuesta la página diría que faltan permisos: un corte de red se reintenta una vez.
    const response = await ask().catch(() => new Promise((done) => setTimeout(done, 500)).then(ask)).catch(() => null);
    if (!response || !response.ok) return null;
    return response.json();
  }

  function render(product) {
    const rail = document.getElementById("product-rail");
    if (!rail) return;
    rail.replaceChildren();
    rail.append(el("div", { class: "brand" }, el("span", { class: "brand-mark", "aria-hidden": "true", text: "R" }),
      el("span", {}, "RAG", el("small", { text: "Documentos de la organización" }))));
    const nav = el("nav", { "aria-label": "Secciones" });
    const here = location.pathname === "/" ? "/ask.html" : location.pathname;
    for (const page of pages) {
      if (product && !page.show(product)) continue;
      if (!product && page.href !== "/ask.html") continue;
      nav.append(el("a", { href: page.href, "aria-current": (page.href === here || page.href === "/admin.html" && management.some(item => item.href === here)) ? "page" : null, "data-page": page.href, text: page.label }));
    }
    rail.append(nav);
    waiting(product?.waiting?.proposals ?? 0);
    const options = document.getElementById("administration-options");
    if (options) {
      options.replaceChildren();
      const links = el("nav", { class: "admin-directory", "aria-label": "Opciones de administración" });
      for (const item of management.filter(item => permitted(product, item)))
        links.append(el("a", { href: item.href, class: "panel" }, el("h2", { text: item.label }), el("p", { text: item.description })));
      if (links.children.length) options.append(links);
      else options.append(el("p", { class: "product-notice", role: "status", text: product ? "No tienes opciones de administración habilitadas. Puedes volver a Preguntar." : "No se pudo comprobar el acceso. Vuelve a Preguntar e inténtalo de nuevo." }));
    }
    reviewing(product?.waiting?.quality ?? 0);
    const footer = el("div", { class: "rail-footer" });
    if (product?.user?.identity && product.user.name) footer.append(el("p", { text: product.user.name }));
    footer.append(el("p", {}, el("span", { class: "local-dot", "aria-hidden": "true" }), product?.user?.identity ? "Acceso con tu cuenta de Windows" : "Solo en este equipo"));
    rail.append(footer);
    const notices = document.getElementById("product-notices");
    if (notices && product?.settings?.pendingRestart && product.can.configure)
      notices.append(el("p", { class: "product-notice", role: "status" }, "Hay cambios de configuración guardados que se aplicarán al reiniciar RAG. ",
        el("a", { href: "/settings.html", text: "Ver configuración" })));
    if (notices && product?.settings?.issues?.length)
      notices.append(el("p", { class: "product-notice warning", role: "alert", text: "Parte de la configuración guardada no se aplicó: " + product.settings.issues.map((i) => i.message).join(" ") }));
  }

  window.ragEl = el;
  window.ragProduct = load().then((product) => { render(product); return product; });
})();
