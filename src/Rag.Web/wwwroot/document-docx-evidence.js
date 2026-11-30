(function () {
  "use strict";

  const digest = /^[a-f0-9]{64}$/i;
  const diagnosticMessages = Object.freeze({
    DOCX_INVALID_PACKAGE: "El paquete Word no es v\u00e1lido; no se extrajo contenido.",
    DOCX_UNSUPPORTED_STRUCTURE: "El documento Word contiene elementos fuera del subconjunto admitido de p\u00e1rrafos y celdas simples; no se extrajo contenido. El c\u00f3digo no identifica qu\u00e9 elemento lo provoc\u00f3.",
    DOCX_BUDGET_EXCEEDED: "El documento Word supera los l\u00edmites del extractor; no se extrajo contenido.",
    DOCX_SOURCE_HASH_MISMATCH: "La huella del original no coincide; no se us\u00f3 contenido."
  });

  function diagnosticMessage(code) {
    return typeof code === "string" && Object.hasOwn(diagnosticMessages, code) ? diagnosticMessages[code] : null;
  }

  function locatorOf(value) {
    if (!value || typeof value !== "object") return null;
    if (value.docx !== undefined && value.docx !== null) return value.docx;
    if (value.location && typeof value.location === "object" && value.location.docx !== undefined && value.location.docx !== null)
      return value.location.docx;
    return null;
  }

  function hasLocator(value) {
    return locatorOf(value) !== null;
  }

  function validOrdinal(value) {
    return Number.isSafeInteger(value) && value >= 1;
  }

  function format(locator) {
    if (!locator || typeof locator !== "object" || locator.partPath !== "word/document.xml"
      || !Number.isSafeInteger(locator.blockOrdinal) || locator.blockOrdinal < 1
      || !validOrdinal(locator.paragraphOrdinal) || !digest.test(locator.blockSha256 ?? "")
      || !Number.isSafeInteger(locator.textUtf8Start) || locator.textUtf8Start < 0
      || !Number.isSafeInteger(locator.textUtf8Length) || locator.textUtf8Length <= 0) {
      return "Localizador DOCX derivado no disponible o inválido.";
    }
    const positions = [`bloque ${locator.blockOrdinal}`];
    if (locator.kind === "paragraph") {
      if (locator.tableOrdinal != null || locator.rowOrdinal != null || locator.cellOrdinal != null)
        return "Localizador DOCX derivado no disponible o inválido.";
      positions.push(`párrafo ${locator.paragraphOrdinal}`);
    } else if (locator.kind === "table_cell_paragraph") {
      if (!validOrdinal(locator.tableOrdinal) || !validOrdinal(locator.rowOrdinal) || !validOrdinal(locator.cellOrdinal))
        return "Localizador DOCX derivado no disponible o inválido.";
      positions.push(`tabla ${locator.tableOrdinal}`, `fila ${locator.rowOrdinal}`, `celda ${locator.cellOrdinal}`, `párrafo ${locator.paragraphOrdinal}`);
    } else return "Localizador DOCX derivado no disponible o inválido.";
    return "DOCX · " + [locator.partPath, ...positions].join(" · ");
  }

  function range(locator) {
    if (format(locator).startsWith("Localizador DOCX")) return null;
    return `Rango derivado en el texto del párrafo: inicio UTF-8 ${locator.textUtf8Start}, longitud ${locator.textUtf8Length} bytes.`;
  }

  function blockSha(locator) {
    return format(locator).startsWith("Localizador DOCX") ? null : locator.blockSha256;
  }

  function locationText(value) {
    const locator = locatorOf(value);
    if (locator !== null) return format(locator);
    const source = value && typeof value === "object" ? value : {};
    const location = source.location && typeof source.location === "object" ? source.location : source;
    const page = location.pdfPage ?? location.page ?? source.page;
    if (Number.isSafeInteger(page) && page > 0) return `Página ${page}`;
    const byteOffset = location.byteOffset ?? source.byteOffset;
    const byteLength = location.byteLength ?? source.byteLength;
    if (Number.isSafeInteger(byteOffset) && byteOffset >= 0 && Number.isSafeInteger(byteLength) && byteLength > 0)
      return `Byte ${byteOffset} · ${byteLength} bytes`;
    return "Ubicación no disponible";
  }

  window.documentDocxEvidence = { locatorOf, hasLocator, format, range, blockSha, locationText, diagnosticMessage };
})();
