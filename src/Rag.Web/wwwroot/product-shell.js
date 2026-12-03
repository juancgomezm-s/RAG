"use strict";
// F7: marco común de las pantallas de producto. El menú muestra solo lo que el rol de la persona puede usar:
// Preguntar para todos; Documentos para quien aporta; Configuración, Conectar MCP y Herramientas avanzadas para administración.
(function () {
  const pages = [
    { href: "/ask.html", label: "Preguntar", show: (p) => p.can.ask || true },
    { href: "/documents.html", label: "Documentos", show: (p) => p.can.documents },
    { href: "/settings.html", label: "Configuración", show: (p) => p.can.configure },
    { href: "/connect.html", label: "Conectar un cliente MCP", show: (p) => p.can.connect },
    { href: "/index.html", label: "Herramientas avanzadas", show: (p) => p.can.advanced }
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

  async function load() {
    const response = await fetch("/api/product", { cache: "no-store" }).catch(() => null);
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
      nav.append(el("a", { href: page.href, "aria-current": page.href === here ? "page" : null, text: page.label }));
    }
    rail.append(nav);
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
