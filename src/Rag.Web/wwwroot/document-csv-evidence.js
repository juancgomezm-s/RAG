(function () {
  "use strict";

  const digest = /^[a-f0-9]{64}$/;
  const messages = Object.freeze({
    CSV_INVALID_FORMAT: "El CSV no respeta el formato admitido; no se extrajo contenido.",
    CSV_UNSUPPORTED_ENCODING: "El CSV no usa UTF-8 admitido; no se extrajo contenido.",
    CSV_BUDGET_EXCEEDED: "El CSV supera los límites del extractor; no se extrajo contenido.",
    CSV_SOURCE_HASH_MISMATCH: "La huella del original CSV no coincide; no se usó contenido."
  });

  function diagnosticMessage(code) {
    return typeof code === "string" && Object.hasOwn(messages, code) ? messages[code] : null;
  }

  function locatorOf(value) {
    if (!value || typeof value !== "object") return null;
    if (value.csv !== undefined && value.csv !== null) return value.csv;
    if (value.location && typeof value.location === "object" && value.location.csv !== undefined && value.location.csv !== null)
      return value.location.csv;
    return null;
  }

  function hasLocator(value) { return locatorOf(value) !== null; }

  function isCsvPath(value) {
    return typeof value?.unitPath === "string" && /\.csv$/i.test(value.unitPath);
  }

  function valid(locator, value = null) {
    if (!locator || typeof locator !== "object"
      || !Number.isSafeInteger(locator.rowOrdinal) || locator.rowOrdinal < 2 || locator.rowOrdinal > 5001
      || locator.columnStart !== 1
      || !Number.isSafeInteger(locator.columnEnd) || locator.columnEnd < 1 || locator.columnEnd > 64
      || !digest.test(locator.headerSha256 ?? "") || !digest.test(locator.rowSha256 ?? "")
      || locator.textUtf8Start !== 0
      || !Number.isSafeInteger(locator.textUtf8Length) || locator.textUtf8Length < 1 || locator.textUtf8Length > 8192) return false;
    if (value && typeof value === "object" && typeof value.text === "string") {
      try {
        const location = value.location && typeof value.location === "object" ? value.location : {};
        if (value.page != null || value.pdfPage != null || value.byteOffset != null || value.byteLength != null
          || location.page != null || location.pdfPage != null || location.byteOffset != null || location.byteLength != null) return false;
        return new TextEncoder().encode(value.text).length === locator.textUtf8Length;
      }
      catch { return false; }
    }
    return true;
  }

  function format(locator, value = null) {
    if (!valid(locator, value)) return "Localizador CSV derivado no disponible o inválido.";
    const columns = locator.columnStart === locator.columnEnd
      ? `columna ${locator.columnStart}` : `columnas ${locator.columnStart}–${locator.columnEnd}`;
    return `CSV · fila lógica ${locator.rowOrdinal} · ${columns}`;
  }

  function locationText(value) {
    const locator = locatorOf(value);
    if (locator !== null) return format(locator, value);
    if (isCsvPath(value)) return "Localizador CSV derivado no disponible o inválido.";
    return "Ubicación no disponible";
  }

  window.documentCsvEvidence = { locatorOf, hasLocator, isCsvPath, valid, format, locationText, diagnosticMessage };
})();
