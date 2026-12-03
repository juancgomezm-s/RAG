"use strict";
// Bounded transactional intent. Facts always use the existing authorized reader, never document retrieval.
window.pointsQuery = (() => {
  const node = (tag, text, cls) => {
    const n = document.createElement(tag);
    if (text != null) n.textContent = text;
    if (cls) n.className = cls;
    return n;
  };
  // Mirrors the bounded server parser; manuals/general subjects/code stay documentary.
  const parse = question => {
    if (question.length < 1 || question.length > 2048) return null;
    const text = question.normalize("NFD").replace(/\p{Mn}/gu, "").toLowerCase()
      .split(/[\u0009-\u000D\u0085\p{Zs}\p{Zl}\p{Zp}]+/u).filter(Boolean).join(" ").replace(/^[¿? ]+|[¿? ]+$/g, "");
    if (text.includes('`') || /\b[a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*\b/.test(text)) return null;
    const forms = [
      [/^cuantos puntos tiene ([^,]+),\s*como los (?:consiguio|gano) y cual fue su ultimo pedido$/, ["balance", "movements", "lastOrder"]],
      [/^como (?:gano|consiguio) sus puntos (.+)$/, ["movements"]],
      [/^como (?:gano|consiguio) (.+) sus puntos$/, ["movements"]],
      [/^cuantos puntos tiene (.+)$/, ["balance"]]
    ];
    for (const [pattern, requestedFacts] of forms) {
      const match = pattern.exec(text); if (!match) continue;
      let name = match[1].replace(/^ +| +$/g, "");
      if (/^(?:el|la|los|las|un|una|unos|unas|cada|manual|criterio|criterios|codigo|documento|guia|regla|reglas)\b/.test(name)) return null;
      if (question.length > 240 || !name.length || name.length > 80 || !name.split("").every(c => /\p{L}/u.test(c) || " -'".includes(c))
        || /\b(?:segun|en|sobre) (?:el |la |los |las )?(?:manual|criterios?|codigo|documento|guia|reglas?)\b/.test(name)) name = null;
      return { name, requestedFacts };
    }
    return null;
  };
  const matches = question => parse(question) !== null;
  async function read(question, choice, signal) {
    if (parse(question)?.name === null) return { question, disposition: "NeedsQuestionClarification",
      message: "Indica sólo el nombre exacto y el dato que necesitas. Esta pregunta no se envía a inferencia ni se responde con documentos." };
    const params = new URLSearchParams({ question });
    if (choice) params.set("choice", choice);
    const response = await fetch("/api/points-example/by-name?" + params, { cache: "no-store", signal });
    const value = response.headers.get("content-type")?.includes("application/json") ? await response.json() : null;
    if (value?.version === "points-name/1") return value; // 404/503 are meaningful reader states.
    return { question, disposition: response.status === 403 ? "PermissionDenied" : "SourceUnavailable",
      message: response.status === 403 ? "No tienes permiso para consultar esta fuente."
        : "Fuente de puntos no disponible. No puedo determinar la información solicitada." };
  }
  function render(value, host, evidence, current, choose) {
    host.replaceChildren(); evidence.replaceChildren();
    const card = node("article", null, "panel points-answer");
    card.dataset.disposition = value.disposition;
    if (value.version === "points-name/1") card.append(node("p", "Ejemplo ficticio · no son datos de clientes reales", "badge warning"));
    const labels = { Available: "Respuesta con fuentes", Partial: "Información parcial", NeedsClarification: "Aclara la identidad",
      NotFound: "Persona no encontrada", SourceUnavailable: "Fuente no disponible", IncompleteSource: "Fuente incompleta",
      SourceChanged: "Cambió la versión o el corte", PermissionDenied: "Acceso no permitido", UnsupportedQuestion: "Pregunta no admitida", InvalidSelection: "Selección no vigente", NeedsQuestionClarification: "Aclara la pregunta" };
    const facts = value.business?.facts;
    const requested = new Set(value.business?.requestedFacts ?? parse(value.question ?? "")?.requestedFacts ?? ["balance", "movements", "lastOrder"]);
    const unavailable = ["SourceChanged", "SourceUnavailable", "IncompleteSource"].includes(value.disposition);
    card.append(node("h2", facts && value.identity && !unavailable ? value.identity.name : labels[value.disposition] ?? "Información no disponible"));
    if (!facts) card.append(node("p", value.message));
    else if (unavailable) {
      if (value.identity) card.append(node("p", "Nombre resuelto: " + value.identity.name + ". La lectura de los datos no se completó."));
      if (requested.has("balance")) card.append(node("p", facts.balanceBasis || value.message));
      if (requested.has("movements")) card.append(node("p", "No se pueden determinar los movimientos solicitados con esta lectura."));
      if (requested.has("lastOrder") && facts.missingOrderReason) card.append(node("p", facts.missingOrderReason));
    }
    function cite(citations, label, parent = card) {
      if (!citations?.length) return;
      const button = node("button", "Ver cita de " + label, "secondary points-citation"); button.type = "button";
      button.addEventListener("click", () => {
        if (!current()) return;
        evidence.replaceChildren(node("h3", "Cita de " + label));
        for (const c of citations) {
          const item = node("section");
          item.append(node("p", c.column + ": " + String(c.value)), node("p", "Consulta " + c.queryId + " · fila " + c.rowKey, "compact"));
          const source = c.source;
          item.append(node("p", source ? "Fuente " + source.sourceId + " · versión/corte " + source.sourceVersion + " · " + (source.complete ? "completa" : "parcial") : "Fixture local cerrada; sin corte externo declarado.", "compact"));
          const hashes = node("details"); hashes.append(node("summary", "Huellas de la evidencia"), node("p", "Consulta SHA-256: " + c.queryFingerprint, "compact"));
          if (source) hashes.append(node("p", "Respuesta SHA-256: " + source.responseSha256, "compact"));
          item.append(hashes); evidence.append(item);
        }
        document.getElementById("evidence-title")?.focus();
      });
      parent.append(button);
    }
    if (value.disposition === "NeedsClarification") {
      for (const choice of value.choices ?? []) {
        const button = node("button", choice.name + " · " + choice.reference, "secondary points-choice"); button.type = "button";
        button.addEventListener("click", () => { if (current()) choose(choice.customer); }); card.append(button);
      }
    }
    if (facts && !unavailable) {
      if (requested.has("balance")) {
      if (facts.balance != null) {
        card.append(node("p", "Saldo documentado: " + new Intl.NumberFormat("es-MX").format(facts.balance) + " puntos.", "points-balance"));
        cite(facts.movements.flatMap(m => m.citations), "saldo");
      } else card.append(node("p", "Saldo desconocido. " + facts.balanceBasis));
      }
      if (requested.has("movements")) {
      card.append(node("h3", "Movimientos documentados"));
      if (facts.movementsComplete === false) card.append(node("p", "Lista parcial; no se suma ni se infiere saldo cero."));
      if (!facts.movements.length) card.append(node("p", "Sin movimientos documentados; no equivale a saldo cero."));
      for (const m of facts.movements) {
        const row = node("p", new Intl.NumberFormat("es-MX").format(m.points) + " puntos · " + m.origin);
        cite(m.citations, "movimiento", row); card.append(row);
      }
      }
      if (requested.has("lastOrder")) {
      card.append(node("h3", "Último pedido"));
      const order = facts.lastOrder;
      if (order) {
        card.append(node("p", order.id + " · " + order.at + " · " + new Intl.NumberFormat("es-MX", { style: "currency", currency: order.currency }).format(order.amountCents / 100)));
        cite(order.citations, "último pedido");
      } else card.append(node("p", facts.missingOrderReason));
      }
      const explanation = node("details"); explanation.append(node("summary", "Cálculo y procedencia"));
      if (requested.has("balance")) explanation.append(node("p", facts.balanceBasis));
      if (requested.has("movements")) explanation.append(node("p", "Los orígenes son declaraciones de movimientos de la fuente; no una inferencia causal."));
      if (requested.has("lastOrder")) explanation.append(node("p", "El último pedido tiene evidencia propia; no establece cómo se generó el saldo."));
      cite(value.identity?.citations, "identidad", explanation); card.append(explanation);
      const cuts = [...new Set(Object.values(facts.sources ?? {}).map(s => s.sourceId + " · " + s.sourceVersion))];
      card.append(node("p", cuts.length ? "Fuente y versión/corte: " + cuts.join("; ") : "Fixture local cerrada; sin corte externo declarado.", "compact"));
    }
    host.append(card);
    if (!evidence.childNodes.length) evidence.textContent = card.querySelector(".points-citation")
      ? "Abre una cita de esta respuesta para ver el dato y su procedencia."
      : "No hay citas de los datos solicitados disponibles para esta consulta.";
    return labels[value.disposition] ?? "Información no disponible";
  }
  return { matches, parse, read, render };
})();
