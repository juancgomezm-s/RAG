"use strict";
// Menú del banco de pruebas agrupado (F7). Solo se despliega el grupo que contiene la sección actual (o los que la persona abra) y se oculta si todos sus
// enlaces están ocultos (identidad desactivada, modo federado o ejemplos inactivos). Las páginas que solo funcionan con
// cuentas de Windows se ocultan cuando la identidad no está activa.
function railGroupState(links, hash, path) {
  const visible = links.filter((link) => !link.hidden);
  const current = links.some((link) => !link.hidden && (link.current || link.href === hash || link.href === path));
  return { hidden: visible.length === 0, open: current };
}

function syncRailGroups(root) {
  for (const group of root.querySelectorAll("details.rail-group")) {
    const anchors = [...group.querySelectorAll("a")];
    const state = railGroupState(anchors.map((a) => ({ hidden: a.hidden, current: a.hasAttribute("aria-current"), href: a.getAttribute("href") })),
      (location.hash || "").split("?")[0], location.pathname);
    if (group.hidden !== state.hidden) group.hidden = state.hidden; // asignar el mismo valor volvería a disparar el observador
    if (!group.dataset.userToggled && group.open !== state.open) group.open = state.open; // solo el grupo actual queda desplegado
  }
}

if (typeof document !== "undefined") (async function () {
  const nav = document.querySelector("nav.rail-groups");
  if (nav) {
    for (const group of nav.querySelectorAll("details.rail-group"))
      group.querySelector("summary")?.addEventListener("click", () => { group.dataset.userToggled = "1"; });
    syncRailGroups(nav);
    new MutationObserver(() => syncRailGroups(nav)).observe(nav, { subtree: true, attributes: true, attributeFilter: ["hidden", "aria-current"] });
    window.addEventListener("hashchange", () => {
      for (const group of nav.querySelectorAll("details.rail-group")) delete group.dataset.userToggled;
      syncRailGroups(nav);
    });
  }
  const links = document.querySelectorAll("[data-identity-only]");
  if (!links.length) return;
  const response = await fetch("/api/identity", { cache: "no-store" }).catch(() => null);
  const identity = response && response.ok ? await response.json().catch(() => null) : null;
  if (identity && identity.enabled === false) for (const link of links) link.hidden = true;
})();

if (typeof module !== "undefined") module.exports = { railGroupState };
