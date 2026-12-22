# Migración administrada de biblioteca

`mass-upload SALIDA_NUEVA` comprueba el alta indexada por defecto, vista previa de una carpeta con más de ocho archivos, reintento idempotente de transferencia HTTP, conflicto de ID y publicación de 23 documentos ficticios con cita tras reabrir el estado. Utiliza el host de pruebas local y embeddings deterministas de la suite.

`retirement-batch SALIDA_NUEVA BINARIOS_PREVIOS` prueba intención de lote
pre-movimiento, compatibilidad con CLI/MCP anteriores, caída/reinicio, permisos
y reversión sin mover generaciones. [Contrato/receta](../../docs/F7_LOTE_GENERACIONES.md).
Los binarios de control deben conservarse antes del build en una carpeta de
ensayo, con subcarpetas cli/mcp; nunca se incluyen en el código ni en una release.

`file-admission SALIDA_NUEVA` prueba dos procesos, copia real y huellas bajo
la admisión compartida, caída/cancelación y continuidad de citas/revocación.
Su baseline se ejecuta antes de aplicar el arreglo. [Contrato](../../docs/F7_ADMISION_ARCHIVOS.md).

`portable-references SALIDA_NUEVA` verifica CLI de registro de dependencias
portables, restauración real, idempotencia, límites de versión/ACL y revisión
administrativa. `--baseline` reproduce la ausencia de registro tras crear un
paquete. [Contrato y comandos](../../docs/F7_REFERENCIAS_PORTABLES.md).

Además de la migración, el arnés incluye la vista previa de retención sin aplicación.

El modo `retention SALIDA_NUEVA` comprueba el inventario SQLite protegido,
identidad por manifiesto, historial incompleto, pendiente, repetición, ACL,
cancelación, concurrencia y dependencias de reversión. La suite de permisos
incluye `/api/library-retention/preview`; Edge revisa el panel con teclado y
conserva el PDF/figura/cita. La vista `/preview` sigue sin aplicación; el modo
`retention-action` prueba el subconjunto separado de metadatos redundantes,
respaldo/diario, confirmación, recuperación e idempotencia. Edge admite el último
argumento `retention-action` para ese recorrido sin fuentes reales.
Contrato y comandos: [retención de biblioteca](../../docs/F7_RETENCION_BIBLIOTECA.md).

Requisitos: Windows, .NET 10 SDK, Node con WebSocket, Edge y Python Docling ya instalado. No instala ni descarga dependencias, no inicia modelos y no usa documentos de usuario. Ejecutar desde la raíz, con directorios de evidencia nuevos.

```powershell
dotnet build tests/Rag.Library.Migration.Tests/Rag.Library.Migration.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/migracion-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/migracion-edge-nueva "$env:RAG_DOCLING_PYTHON"

# Aplicación puntual de metadatos redundantes, no poda de versiones/archivos:
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll retention-action artifacts/retencion-aplicacion-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/retencion-aplicacion-edge-nueva "$env:RAG_DOCLING_PYTHON" retention-action
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll history artifacts/historia-core-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/historia-edge-nueva "$env:RAG_DOCLING_PYTHON" history
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll compaction artifacts/compactacion-core-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/compactacion-edge-nueva "$env:RAG_DOCLING_PYTHON" compaction

# Promoción durable por puntero, conservando todos los archivos anteriores:
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation artifacts/generacion-core-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation-review artifacts/revision-generaciones-core-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation-references artifacts/referencias-generaciones-core-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll admission artifacts/admision-generaciones-core-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll mcp-indexed artifacts/mcp-indice-nuevo
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/generacion-edge-nueva "$env:RAG_DOCLING_PYTHON" generation
```

Core: vista previa sin mutación, confirmación, mismo manifiesto/cita, público/denegado/audiencias, cambio de versión, acceso ABA, revisión intermedia, cancelación, fallo de guardado, reintento, reversión, corrupción, dos bibliotecas, host de lectura y sesiones nuevas. Usa hijos propios con barreras de archivo/evento para mantener un productor, publicar por el flujo Web y terminar un proceso antes/después del sello. Los sondeos acotan esperas; no ordenan las operaciones mediante sleeps. Los hijos tienen plazos y cierre en finally.

Permisos: middleware Windows/Negotiate real en loopback; política de ensayo del usuario actual y credenciales Bearer efímeras para lector/contribuidor. Se prueba también anónimo, origen, JSON desconocido, confirmación ausente e intento sobre otra biblioteca. No se guardan tokens en código ni se usan credenciales de laboratorio.

Edge: perfil temporal propio a 1440×1000, Documentos → añadir/publicar PDF ficticio → Preguntar con imagen/cita → Administración → vista previa/confirmación. Inyecta un fallo Core antes del sello, verifica conservación, reintenta desde proceso fresco, rechaza vista previa obsoleta, migra, reinicia y revierte. Verifica que el punto local incluye el original y el expediente visual, bloquea si falta el expediente retenido, y conserva imagen/página al reparar exactamente el fixture. Una revocación posterior bloquea reversión y enlace directo; el rol de lector no ve ni puede usar la función.

El host reducido de QA reutiliza ProductEndpoints, QuerySessionEndpoints, evidencias, figuras y archivos estáticos reales, con embeddings deterministas de dos dimensiones en memoria. El modo de fallo/rol pertenece sólo al ejecutable de ensayo, no a argumentos o rutas del producto. No mide calidad de inferencia ni es una prueba física de identidad desde otro equipo. La suite de autorización es independiente del modo local de Edge.

`retention-action` interrumpe hijos propios antes/después del commit de aplicación
y de reversión, usa barreras de archivo y observa liberación del lock del hijo con
plazo acotado. Verifica FTS5 de contenido externo (rank=1), FK, MATCH, respaldo,
replay, exclusión de publicación/migración, cancelación y revocación posterior.
Sólo retira filas de publicación redundantes: no llama a Prune ni retira versiones.
Una publicación posterior conserva la cita vigente compartida y la denegación.
El modo `history` prueba además cita fijada y figura antiguas tras cambiar el PDF:
Core sin consulta nueva y Edge Documentos/Publicar/Preguntar, huellas de original
e imagen, página/versión, conversación fría, revocación/publicación/reinicio.
La actualización del PDF propio se hace en la carpeta de la fuente existente;
otra carga por archivo crearía un inbox diferente, no una revisión del recurso.

`compaction` añade medición administrada de páginas/archivos y candidato nuevo
desde Backup API + VACUUM INTO, conservando el anterior. Verifica FTS/FK/MATCH,
filas y ROWIDs, WAL con lector nativo, corrupción/cambio lógico e interrupción.
Edge prepara el candidato y registra por qué el intercambio no está habilitado;
no lo instala, ni prueba reversión/GUI sobre un índice intercambiado. Conserva
el recorrido histórico sobre el índice anterior y deniega medición al lector.
El modo interno `compaction-stage` sólo prepara/inspecciona fixtures marcados;
no ofrece acción install/restore. [Contrato y límites](../../docs/F7_COMPACTACION_SQLITE.md).

`generation` prueba el plan operativo separado: confirmación revisión/huella,
barreras SQLite contra un escritor de otro proceso, lector concurrente, caída
antes/después del commit de puntero, reintento, cancelación, guardado fallido,
candidato incompleto y archivo seleccionado ausente sin fallback. Comprueba
publicación posterior en la generación seleccionada, reversión con ACL actual y
bloqueo si falta respaldo o cambió el contenido. Edge promueve desde Administración,
reinicia, abre cita/figura históricas y revierte tras revocar; no reemplaza archivos.
La preparación sintética `generation-fragment` requiere el marcador del fixture.
La suite de autenticación prueba los tres endpoints de generación además de los
anteriores. [Formato, compatibilidad y cuotas](../../docs/F7_GENERACIONES_SQLITE.md).

`generation-review` cubre inventario sin mutaciones de estado/índice/WAL, huella
y revisión obsoletas, homónimos de identificadores lógicos, archivos desconocidos,
registro durable y compatible con estado anterior sin diario, recibos duplicados
o inconsistentes, reversión, cita histórica y revocación. El modo `generation`
comprueba además que el registro se confirma una vez junto al puntero tras terminar
hijos de ensayo antes/después del commit. Edge verifica el nuevo panel por teclado,
sin botón de retiro, reinicio y revisión obsoleta. Auth prueba también `/review`,
roles, mismo origen, rechazo de ruta del cliente y ausencia de `/retire`.
No mide lectores detectados ni declara elegibilidad para mover archivos.
[Contrato y bloqueo operativo](../../docs/F7_REVISION_GENERACIONES.md).

`admission` abre conexiones reales entre procesos, retiene con barrera determinista
el intervalo selección→tenencia, cierra admisión y prueba drenaje, lector previo,
DataReader, falta de pooling, cierre async, excepción/cancelación, muerte de lector
y coordinador, reinicio, token ABA y selección obsoleta sin redirección. Comprueba
que cerrar/reabrir no escribe índice/WAL/SHM. Ejecuta CLI y MCP STDIO reales para
abrir/denegar citas y conservar revocación; distingue la entrada MCP directa sin
staging, que falla por su precondición existente. No usa motores ni red externa.
El helper `admission-control` sólo acepta el fixture marcado del arnés; no es CLI de
producto ni endpoint. Edge cierra/reabre ese fixture y comprueba cita/imagen/Ask,
sin mostrar evidencia residual. Se conservan originales, índices, WAL y backups.
[Matriz de cobertura y compatibilidad](../../docs/F7_ADMISION_GENERACIONES.md).

Los servidores/navegadores de ensayo se cierran. Los resultados, respaldos y capturas son locales y deben permanecer fuera de Git/instaladores. Se excluyen 5078, 5079 y 5197. Contrato, límites y diferencias respecto a recuperación integral: [documentación](../../docs/F7_MIGRACION_BIBLIOTECA.md).


## external-v1 → SQLite y reversión al mismo formato

```powershell
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll suite-external artifacts/migracion-external-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/migracion-external-edge-nueva "$env:RAG_DOCLING_PYTHON" external
```

Reutiliza toda la suite de legado con origen external-v1, sin cambiar límites ni
crear un importador paralelo. Añade índice de respaldo /2 con referencia/bytes
exactos, integridad y ausencia, originales/extracción faltantes, destino de
reversión, capacidad32 y diez documentos en dos lotes de ocho. Conserva versiones,
ACL, audiencias y publicación; una caída antes del sello no cambia el origen,
y una caída posterior conserva recibo/consulta y permite reversión condicionada.

Edge realiza Documentos → publicar PDF propio → Preguntar → cita/figura de página2
→ Administración → revisar/confirmar → reinicio → reversión a external-v1.
Comprueba fallo antes del sello, confirmación obsoleta, retiro de figura,
revocación posterior y rechazo al lector. El host de ingeniería delega también
los localizadores sourcePage/sourceVersion a las mismas funciones del producto;
no ignora la página solicitada ni fabrica la ficha. Los modos external/rol/fallo
sólo existen en el ejecutable de pruebas. Los embeddings son deterministas; no
hay inferencia, proveedor real, red externa, 5079 ni migración de datos activos.

El modo external del host llama a `UseExternalIndexStorage` en cada arranque,
igual que el producto con su argumento original. La regresión reproduce el
rechazo de esa opción después de migrar y verifica reconocimiento por recibo,
no escritura, raíz equivocada, recibo ausente y revocación posterior. La suite
legada verifica que su recibo /1 no permite declarar un origen externo.
