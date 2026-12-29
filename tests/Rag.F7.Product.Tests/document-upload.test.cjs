"use strict";
// Bloque 3: selección de archivos y envío reanudable en el navegador.
const test = require("node:test"), assert = require("node:assert/strict"), path = require("node:path");
const { uploadSelection, uploadLimitsText, sendUploadFile, uploadResultText } = require(path.join(__dirname, "../../src/Rag.Web/wwwroot/document-upload.js"));
const MiB = 1048576;
const limits = { extensions: [".txt", ".md", ".pdf"], fileBytes: { ".txt": 192 * MiB, ".md": 192 * MiB, ".pdf": 256 * MiB }, excludedFolders: ["node_modules", ".git"] };
const item = (name, size = 10) => ({ path: name, file: { size } });

test("una carpeta mezclada separa lo admitido, lo de otro formato y lo que no cabe", () => {
  const s = uploadSelection([item("P/a.txt"), item("P/B.MD"), item("P/foto.png"), item("P/~$b.txt"), item("P/sinextension"), item("P/Node_Modules/x/readme.md"), item("P/vacio.txt", 0), item("P/enorme.pdf", 257 * MiB)], limits);
  assert.deepEqual(s.accepted.map((x) => x.path), ["P/a.txt", "P/B.MD"]);
  assert.equal(s.otherFormats, 3);
  assert.equal(s.excluded, 1);
  assert.equal(s.bytes, 20);
  assert.match(s.refused[0].reason, /vacío/);
  assert.match(s.refused[1].reason, /257 MiB y el máximo de \.pdf es 256 MiB/);
});
test("los límites se agrupan por tamaño", () => assert.equal(uploadLimitsText(limits), ".txt y .md 192 MiB; .pdf 256 MiB"));

function server(bytes, faults = {}) {
  const state = { received: 0, calls: 0, data: [] };
  const put = async (number, offset, body) => {
    const fault = faults[state.calls++];
    if (fault === "offline") return { status: null, value: {}, outcome: { kind: "uncertain", message: "sin red" } };
    if (offset === state.received) { state.data.push(Buffer.from(body)); state.received += body.byteLength; }
    if (fault === "lost") return { status: null, value: {}, outcome: { kind: "uncertain", message: "respuesta perdida" } };
    if (typeof fault === "number") return { status: fault, value: {}, outcome: { kind: "otro", message: "fallo " + fault } };
    return { status: 200, outcome: { kind: "ok" }, value: { number, bytes, received: state.received, state: state.received === bytes ? "Ready" : "Waiting" } };
  };
  return { state, put };
}
const send = (s, file, extra = {}) => sendUploadFile({ file, item: { number: 1, bytes: file.size, received: s.state.received, state: "Waiting" }, pieceBytes: 4, put: s.put, wait: async () => {}, stopped: () => false, progress: () => {}, ...extra });
const content = Buffer.from("contenido ficticio");

test("los fragmentos llegan en orden y una sola vez aunque se pierdan respuestas", async () => {
  const s = server(content.length, { 1: "lost", 3: "offline", 4: "offline" });
  const result = await send(s, new Blob([content]));
  assert.equal(result.item.state, "Ready");
  assert.equal(Buffer.concat(s.state.data).toString(), "contenido ficticio");
});
test("continúa en el byte que el servidor espera", async () => {
  const s = server(content.length); s.state.received = 8;
  await send(s, new Blob([content]));
  assert.equal(Buffer.concat(s.state.data).toString(), "o ficticio");
});
test("sin red se detiene tras varios intentos y conserva lo recibido", async () => {
  const waits = [], s = server(content.length, Object.fromEntries(Array.from({ length: 20 }, (_, i) => [i + 1, "offline"])));
  const result = await send(s, new Blob([content]), { wait: async (ms) => { waits.push(ms); } });
  assert.equal(result.fatal, true);
  assert.equal(result.item.received, 4);
  assert.deepEqual(waits, [1000, 2000, 4000, 8000, 16000, 30000]);
});
test("una carga descartada en otra pestaña no se reintenta", async () => {
  const s = server(content.length, { 0: 404 });
  const result = await send(s, new Blob([content]));
  assert.equal(result.fatal, true);
  assert.equal(s.state.calls, 1);
});
test("un archivo que cambió durante el envío se distingue de un fallo de red", async () => {
  const s = server(content.length);
  const gone = { size: content.length, slice: () => ({ arrayBuffer: async () => { throw new Error("NotReadable"); } }) };
  assert.equal((await send(s, gone)).unreadable, true);
});
test("pausar detiene entre fragmentos", async () => {
  const s = server(content.length); let calls = 0;
  const result = await send(s, new Blob([content]), { stopped: () => ++calls > 2 });
  assert.equal(result.stopped, true);
  assert.equal(result.item.received, 8);
});
test("el resumen cuenta solo lo de esta carga", () => {
  assert.equal(uploadResultText({ Stored: 2 }, { Stored: 15 }, 0), "Subidos 13 archivos.");
  assert.match(uploadResultText({}, { Stored: 1, Duplicate: 2, Conflict: 1 }, 3), /^Subido 1 archivo\. 2 archivos ya estaban .* 3 archivos no se cargaron.* 1 archivo ya tiene otra versión/);
  assert.equal(uploadResultText({}, {}, 0), "No había archivos nuevos que guardar.");
});
