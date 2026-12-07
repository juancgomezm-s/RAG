"use strict";
// Navigation only. Every target API retains its own server-side authorization.
const adminDestinations = [
  ["fidelizacion", "Fuente de fidelización", "#points-source-readiness", "Disponibilidad declarada, cobertura y coherencia de corte antes de consultar.", "Administrador. Verificación de datos sólo para el control sintético cerrado."],
  ["documentos", "Documentos e indexación", "/index.html#mantenimientos?tipo=documentos", "Alta, metadatos, permisos, publicación y reingesta.", "Contribuidor para contenido; administrador para acceso y esquema."],
  ["indice-biblioteca", "Almacenamiento de biblioteca", "#library-index-migration", "Vista previa, respaldo local verificado y migración opcional del formato legado a SQLite.", "Sólo administración de la biblioteca. Reversión condicionada a que no haya cambios posteriores."],
  ["conectores", "Conectores y conexión", "/index.html#mantenimientos?tipo=conectores", "Fuentes documentales y OpenAPI local: revisar y aprobar lecturas HTTP.", "Administrador para configuración y lecturas HTTP; sincronización documental según permisos del servidor."],
  ["codigo", "Fuentes de código", "/index.html#mantenimientos?tipo=codigo", "Fuentes autorizadas, perfil efectivo, carga y actualización.", "Administrador para altas; contribuidor para análisis."],
  ["repositorios", "Repositorios", "/index.html#mantenimientos?tipo=repositorios", "Registrar y revisar una versión antes de incorporarla.", "Administrador para registro; sincronización habilitada por el host."],
  ["bases-remotas", "Bases y consultas aprobadas", "/index.html#mantenimientos?tipo=bases-remotas", "Perfiles, límites, preflight y catálogos de solo lectura.", "Administrador para perfiles. SQL, driver, TLS y secretos se configuran en el host."],
  ["inferencia", "Motor de respuesta y embeddings", "/index.html#mantenimientos?tipo=inferencia", "Probar, aplicar o restaurar perfiles; revisar el efecto de reindexar.", "Administrador. Las claves se referencian por nombre de variable."],
  ["fuentes", "Inventario de fuentes", "/index.html#fuentes", "Estado de las fuentes y documentos consultables.", "Lectura según permisos de cada fuente."],
  ["espacios", "Espacios y experiencias", "/setup.html", "Alta de espacios; agentes y experiencias en Estudio.", "Administrador para configuración."],
  ["estudio", "Estudio", "/studio.html", "Agentes y experiencias que usan fuentes publicadas.", "Lectura o administración según la operación."],
  ["flujos", "Flujos", "/flows.html", "Diseñar y publicar secuencias con los controles del espacio.", "Administrador para configuración."],
  ["invitaciones", "Invitaciones", "/invitations-admin.html", "Crear y cancelar invitaciones con revisión previa.", "Administrador; cada persona acepta sus propias invitaciones."],
  ["piloto", "Piloto y retención", "/pilot.html", "Objetivos, incidencias, mediciones y política de retención.", "Administrador; no cambia la red ni restaura el estado automáticamente."],
  ["auditoria", "Auditoría y recuperación", "/index.html#mantenimientos?tipo=auditoria", "Actividad de operaciones y respaldo local.", "Administrador. Restaurar requiere intervención local controlada."],
  ["estado", "Estado operativo", "/index.html#mantenimientos?tipo=estado", "Revisar disponibilidad declarada y pendientes del espacio.", "No sustituye una prueba de conexión o una consulta."],
  ["mcp", "MCP STDIO (guía del cliente)", "/mcp.html", "Configuración STDIO del cliente, origen HTTPS y credencial de lectura.", "La conexión y la confianza TLS se preparan fuera de la consulta."]
];
function renderAdminDirectory(root) {
  const section = document.createElement("section"); section.id = "admin-directory";
  const h = document.createElement("h2"); h.textContent = "Mantenimientos"; section.append(h);
  const grid = document.createElement("nav"); grid.className = "admin-directory"; grid.setAttribute("aria-label", "Mantenimientos del RAG");
  for (const [id, title, href, description, permission] of adminDestinations) {
    const a = document.createElement("a"); a.href = href; a.dataset.maintenance = id; a.className = "panel";
    const heading = document.createElement("h3"); heading.textContent = title;
    const p = document.createElement("p"); p.textContent = description;
    const small = document.createElement("p"); small.className = "compact muted"; small.textContent = permission;
    a.append(heading, p, small); grid.append(a);
  }
  section.append(grid); root.append(section);
  const advanced = document.createElement("details"); advanced.className = "panel"; advanced.id = "admin-host-settings";
  const summary = document.createElement("summary"); summary.textContent = "Opciones avanzadas reservadas al operador";
  const text = document.createElement("p"); text.textContent = "El directorio de estado, raíces autorizadas, biblioteca de arranque, Python/Docling, proveedor OpenEdge y su catálogo SQL, certificados, identidad, exposición de red, modelos instalados y política de retención se declaran al iniciar el host. Esta pantalla no cambia rutas, red, claves ni ejecutables. El operador debe respaldar el perfil, validar dependencias y reiniciar de forma reversible. No pegues contraseñas ni cadenas de conexión en formularios.";
  advanced.append(summary, text); root.append(advanced);
}
if (typeof window !== "undefined") window.renderAdminDirectory = renderAdminDirectory;
if (typeof module !== "undefined") module.exports = { adminDestinations };
