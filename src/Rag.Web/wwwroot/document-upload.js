"use strict";

// Random batch identities also work on a user-selected open HTTP listener.
function documentUploadId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 15) | 64;
  bytes[8] = (bytes[8] & 63) | 128;
  const hex = Array.from(bytes, b => b.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

function makeDocumentUploadBatches(files, maxBatch) {
  if (!Number.isSafeInteger(maxBatch) || maxBatch < 1) throw new Error("Tamaño de lote inválido");
  const batches = [];
  let batch = null;
  let names = new Set();
  for (const file of files) {
    const name = file.name.toUpperCase();
    if (!batch || batch.files.length === maxBatch || names.has(name)) {
      batch = { id: documentUploadId(), files: [] };
      batches.push(batch);
      names = new Set();
    }
    batch.files.push(file);
    names.add(name);
  }
  return batches;
}

if (typeof module !== "undefined") module.exports = { makeDocumentUploadBatches };
