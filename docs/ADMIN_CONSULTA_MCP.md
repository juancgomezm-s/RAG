# Administración, consulta y MCP

Base: Main `743a17815f182a60ae51dc3969d082bf6bde5372`. La Web activa se conserva mientras se verifica este corte. No se cambian datos, preferencias, red ni permisos del despliegue.

## Matriz de cobertura

Los permisos siguientes los decide el servidor (`WindowsIdentityAccess` / `AccessRouteClassifier`), no el enlace ni el navegador. En modo local sin identidad no se promete separación de usuarios: el host debe permanecer en loopback. A = administrador; C = contribuidor; L = lector autorizado para el espacio/fuente.

| Prioridad / opción | Ubicación y contrato actuales | Permiso y acción real | Prueba / faltante |
|---|---|---|---|
| P0 · Entrada de administración | `/admin.html`, `admin-directory.js` | Directorio común a los mantenimientos existentes; las APIs conservan sus permisos | Se elimina el callejón sin salida del modo local; no duplica formularios |
| P0 · Documentos / indexación | `/#mantenimientos?tipo=documentos`, `document-maintenance.js`, `/api/library/*` | C: contenido, actualización y publicación; A: acceso y esquema | Alta, reingesta, ilustración y citas ya implementadas; el corte preserva esos contratos |
| P0 · Fuentes e inventario | `/#fuentes`, `/api/workspace` | L: ver estado autorizado; no implica prueba de conexión | Acceso desde Consulta y Administración |
| P0 · Conectores | `/#mantenimientos?tipo=conectores`, `ConnectorEndpoints.cs` | A: alta/edición/activación; C: prueba, descubrimiento y sincronización según clasificación vigente | Hay botones reales de prueba y seguimiento de tareas. Credenciales por nombres de variables, nunca valores |
| P0 · Bases de datos | `/#mantenimientos?tipo=bases-remotas`, `Rag.RemoteData.Admin` | A: perfiles y revisión; L: lecturas/preflight autorizados | Estado habilitado no acredita conectividad. OpenEdge real requiere configuración aprobada del host |
| P0 · SQL y driver OpenEdge | `--openedge-odbc-host`, `workers/openedge_odbc/read.ps1` | Sólo operador: catálogo SELECT fijo, driver, helper/huella, TLS y referencias de credenciales | No hay SQL libre en la Web ni en MCP; no se activa una cuenta de laboratorio en el perfil normal |
| P0 · Inferencia y embeddings | `/#mantenimientos?tipo=inferencia`, `/api/inference`, `/test`, `/apply`, `/reset` | A: inspeccionar/aplicar/restaurar; C: probar según clasificación vigente | Formularios guiados y JSON avanzado ya existen. Cambiar embeddings prueba y reindexa explícitamente; no descarga ni inicia modelos implícitos |
| P0 · Consulta de usuario | `/#consulta`, `app.js` | L: fuentes y citas autorizadas | Opciones técnicas plegadas, botón principal visible. Las operaciones habilitadas se ofrecen en la misma entrada y mantienen etiqueta ficticia cuando son el fixture |
| P0 · Cero / ausencia / fallo | `operations.js`, contratos de operaciones y conector | L: lectura con ámbito, límites y frescura | Se conservan `ConfirmedZero`, `NoRecords`, `Partial`, `Unauthorized`, `Unavailable`, `Stale`; no se reutiliza el resultado de otra selección |
| P0 · Ilustración y cita | PDF / `VisualEvidenceEndpoints`, `/api/evidence/*` | L: valida origen, versión y permisos antes de entregar | Imagen pertinente; no PDF incrustado ni texto editorial añadido. Ilustración no acredita saldo ni escritura |
| P0 · MCP de otro equipo | `/mcp.html`, `ReadOnlyRagWebAdapter`, `McpProtocolServer` | Puente STDIO del cliente → origen HTTPS fijo; token de servicio con rol lector | TLS de sistema en producto, sin redirecciones. No es Streamable HTTP nativo. No se acredita acceso físico desde otra máquina con una prueba loopback |
| P0 · Distribución MCP | `tools/windows-installer/Build-WindowsInstaller.ps1` | Publica `mcp/Rag.Mcp.LocalReadOnly.exe` autocontenido | El ZIP previo de `743a178` no contenía MCP; el script de este corte sí lo añade. No se afirma que el ZIP anterior se haya actualizado |
| P1 · Código / perfil efectivo | `/#mantenimientos?tipo=codigo`, `/api/managed-code/*` | A: fuentes; C: análisis; L: resultados/citas según fuente | Perfil y revisión existentes. No se ejecuta ABL en este corte ni se cambia la aceptación F2 |
| P1 · Repositorios | `/#mantenimientos?tipo=repositorios`, `--repository-catalog` | A: registro con vista previa; sincronización habilitada por host | Reutiliza UI existente; no toca ramas o trabajo de terceros |
| P1 · Agentes, experiencias y flujos | `/studio.html`, `/flows.html` | A: configurar/publicar; L: preguntar a versiones publicadas | Accesos reunidos en Administración; se preservan sus rutas |
| P1 · Espacios e invitaciones | `/setup.html`, `/invitations-admin.html`, `/invitation` | A: altas/permisos; cada persona acepta invitaciones propias | No se inventa identidad productiva ni se modifican concesiones vigentes |
| P1 · Identidad y credenciales de servicio | `/admin.html`, `/api/admin/access-policy/*`, `/api/admin/service-credentials` | A humano: revisión previa y emisión/revocación | No concesión global automática en el formulario. Credencial nueva en campo oculto temporal, copia explícita, sólo hash persistido; sin recuperar secretos existentes |
| P1 · Auditoría, respaldo y retención | `/#mantenimientos?tipo=auditoria`, `/pilot.html`, `WorkspaceBackupEndpoints` | A: seguimiento/respaldo; restauración con procedimiento local y destino permitido | Estado no equivale a salud funcional. No restaura ni borra automáticamente |
| Operador · arranque y raíces | `--state`, `--source`, `--library`, `--index`, `--query-libraries`, `--code-root`, `--managed-code-root`, `--code-workspace-root` | Configuración del host, no editable desde una consulta | Administración identifica el límite y guía a respaldo + validación + reinicio reversible |
| Operador · extracción / evidencia | `--python`, `--worker`, `--document-page-evidence`, `--code-runtime-observations`, `--code-query-observations`, `--code-analysis-*`, `--business-package*` | Rutas y artefactos autorizados por el operador | La Web consume la evidencia existente; no inventa observaciones ni sustituye fuentes |
| Operador · red / identidad / procesos | `--bind*`, `--public-name`, `--allowed-clients`, `--https-certificate*`, `--identity`, `--access-policy`, `--activity-*`, `--enable-code-jobs`, `--enable-repository-sync`, `RAG_INFERENCE_ALLOW_REMOTE` | No se convierten en interruptores de una pantalla de lectura | No cambia firewall, confianza, exposición, secretos, GPU ni servicios externos |
| Sólo QA · fixtures | `--*-fixture`, `--points-demo*` | Estado de ensayo explícito y separado | Nunca se presentan los datos de ejemplo como reales |

## MCP: configuración portable sin secretos

El puente se ejecuta en el cliente; la biblioteca se queda en el servidor. El directorio `mcp` incluye su runtime Windows x64. Para otro sistema se publica el proyecto para su RID en un entorno autorizado. Copiar el ejecutable solo, sin sus archivos vecinos, no es una instalación completa.

```json
{
  "mcpServers": {
    "rag": {
      "command": "C:\\Apps\\RAG\\mcp\\Rag.Mcp.LocalReadOnly.exe",
      "args": ["--scope", "personal-local", "--rag-web", "https://rag.example.test:5443", "--token-env", "RAG_SERVICE_TOKEN", "--protocol", "2025-11-25"]
    }
  }
}
```

La dirección de ejemplo debe reemplazarse por el origen HTTPS realmente configurado y alcanzable. La credencial llega por una variable protegida heredada por el cliente, o por su mecanismo de secretos; no se escribe en JSON, argumentos, capturas ni historial. Debe ser lectora con el espacio mínimo necesario. Una cuenta de servicio no puede emitir credenciales ni administrar. Los permisos/audiencias y la revocación se aplican en el RAG, en cada lectura.

Antes de conectar otro equipo hacen falta HTTPS con nombre/IP correcto y certificado confiable para ese cliente, acceso de red ya autorizado, identidad/credenciales habilitadas y un token lector válido. Este corte no configura esos requisitos en 5079 ni abre una interfaz nueva. Un gateway que sólo acepte cookies de navegador no acredita soporte Bearer: debe estar verificado para estas APIs.

Se mantiene el protocolo stateless `2026-07-28` por omisión (`server/discover`, metadatos por petición). La opción explícita `--protocol 2025-11-25` usa `initialize`, `notifications/initialized`, `tools/list` y `tools/call`, para clientes con ese ciclo. Referencias: [ciclo 2025-11-25](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle), [cambios 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/changelog).

Sólo hay cuatro herramientas Web: `rag_operations_catalog`, `rag_route_question`, `rag_execute_operation`, `rag_search_library`. El origen se fija al arrancar, no se acepta una URL en los argumentos de una herramienta. HTTP sólo se admite en `127.0.0.1`; HTTPS usa la confianza normal del sistema y verifica el nombre. No hay opción de omitir TLS ni de seguir redirecciones. La búsqueda documental devuelve citas; el modo Web no ofrece aún una herramienta separada para abrir una cita, aunque ésta se pueda abrir desde la Web según permisos.

## Reproducción focalizada

```powershell
dotnet build tests/Rag.Mcp.Bridge.Tests/Rag.Mcp.Bridge.Tests.csproj -c Release /p:IncludeBundledOmniIkRuntime=false
dotnet publish src/Rag.Mcp.LocalReadOnly/Rag.Mcp.LocalReadOnly.csproj -c Release -r win-x64 --self-contained true -o $env:RAG_MCP_TEST_APP /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Mcp.Bridge.Tests/Release/net10.0/Rag.IntegrationTests.dll $env:RAG_MCP_TEST_EVIDENCE "$env:RAG_MCP_TEST_APP/Rag.Mcp.LocalReadOnly.exe"
node tests/Rag.Mcp.Bridge.Tests/web-contracts.cjs
```

El cliente de regresión .NET prueba protocolo/STDIO; no se presenta como prueba de Claude Desktop, Codex u otro cliente de escritorio. En HTTPS el arnés usa una CA sintética confiada sólo dentro de su cliente de ensayo, nunca instalada en el sistema. Schannel usa un contenedor temporal de clave del usuario, liberado al disponer el certificado (sin `PersistKeySet`); la clave CA permanece en memoria. El producto usa la confianza del sistema sin callbacks de omisión. Se prueban por separado cadena no confiable, nombre incorrecto, anónimo, espacio no autorizado, administración con lector, redirección y revocación. Todos los listeners del arnés son loopback y se cierran al terminar.

No se declara listo el acceso físico desde otro equipo hasta probar allí TLS, credencial, consulta permitida y rechazo. No se declara aceptada F2 ni compatibilidad con Windows Server 2016.

## Resultado del corte

- MCP: 28/28, incluyendo proceso STDIO autocontenido real, middleware Windows real con datos sintéticos, protocolo anterior y stateless, permisos y TLS. Cliente: arnés propio .NET; no cliente de escritorio externo.
- Contratos Web: 11/11; carrera de respuesta tardía, cero, ausencia y caída: 5/5 en DOM determinista (no navegador).
- Edge instalado: 14/14 de administración/consulta, con alta y prueba de conexión de un conector ficticio, perfiles, configuración MCP y operaciones sintéticas. Pantalla 1440×1000 y emulación móvil 390×844, sin teléfono físico.
- Regresión de guía autorizada en snapshot privado: 23/23 en Edge, tres fichas con imagen y cita original. No se incluyen documentos ni capturas en el código público.
- OpenEdge 11.7 real en copia Sports2000 desechable: 15/15 API/Edge, 2/2 de fuente caída y rechazo nativo por nombre TLS incorrecto. Usa el ejecutable y el auxiliar publicados del candidato. Se cerraron sus procesos; no se activó la fuente en el perfil normal.

El primer arnés TLS no pudo usar una clave efímera con Schannel; se corrigió el certificado de ensayo, sin modificar TLS del producto. La primera regresión Sports2000 pasó las 12 comprobaciones API y se detuvo por su selector del enlace antiguo de Mantenimientos; el arnés se adaptó a Administración → Bases y la repetición completó las 15. Ambos intentos preservaron evidencia y cerraron procesos. No se atribuyen estos fallos del arnés a un fallo del motor o a una denegación de permisos.
