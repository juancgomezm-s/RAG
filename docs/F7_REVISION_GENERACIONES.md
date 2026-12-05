# H6: revisión de generaciones conservadas

La [revisión separada de referencias administradas](F7_REFERENCIAS_GENERACIONES.md)
añade manifiestos/bundles, originales/figuras y recuperación al mismo destino de
Administración. Conserva esta vista de metadata; ninguna autoriza retiro.

Administración → Mantenimientos → Almacenamiento de biblioteca → **Generaciones
conservadas y protecciones** → **Revisar generaciones conservadas**. Se puede
volver a verificar una revisión guardada; si cambió el estado o la observación
de archivos, se rechaza y pide revisar de nuevo. No hay botón ni endpoint de retiro.

`POST /api/library-compaction/generation/review` admite sólo biblioteca y,
opcionalmente, `reviewId`. Usa mantenimiento y autorización administrativa
existentes, JSON estricto y mismo origen. Lector, contribuidor y anónimo no
acceden al inventario. No acepta rutas, SQL, nombres de archivo ni instrucciones
de movimiento del cliente; tampoco expone administración por MCP.

## Qué distingue y qué no acredita

- **Activa:** archivo seleccionado por el estado, y sus WAL/SHM presentes.
- **Dependencia de reversión/respaldo:** generación anterior y respaldo del
  recibo vigente. Es una dependencia, no una afirmación de que pueda revertirse
  ahora: la promoción tiene su propia validación de contenido, revisión y acceso.
- **Promoción registrada; conservar:** artefactos ligados al registro conocido.
  Una promoción posterior no acredita que sus lectores o referencias hayan cesado.
- **Sin clasificar; conservar:** artefactos sin recibo, candidatos de trabajos
  interrumpidos, nombres desconocidos o dependencias no acreditadas. No se infiere
  validez ni redundancia por extensión, antigüedad, tamaño o ausencia de un PID.

Las referencias a evidencia histórica **no tienen hoy un inventario exhaustivo
por archivo físico de generación**. Una misma versión puede estar en varios
índices, y una cita guardada se refiere a publicación/evidencia/versiones, no a la
vida útil de una conexión SQLite. Su ausencia en un resultado reciente no prueba
que pueda retirarse una generación. Todas las clases conservan explícitamente
las referencias históricas y lectores no clasificados; no se afirma un conteo
completo de ninguno. Los puntos de migración/reversión se señalan y conservan.

La revisión no abre SQLite ni ejecuta SQL, no crea WAL/SHM, no escribe el estado,
no mueve archivos y no limpia pools. Lee estado y metadatos bajo los locks
existentes, observa longitudes y huellas acotadas sin seguir enlaces. Hasta 64
entradas de la carpeta por revisión y 64 recibos; huella sólo de artefactos conocidos
de hasta 64 MiB, presupuesto total de 256 MiB. Omisión, cambio durante la lectura,
ausencia o acceso imposible se presentan conservadoramente. Un nombre no reconocido
no se devuelve en bruto ni se usa como ruta fuera de la carpeta administrada.
La huella/revisión es una observación revalidable, **no autorización de retiro**.

El tamaño del último candidato es el que consta al crearlo, separado de los bytes
observados de cada índice/WAL/SHM/respaldo. **Espacio movido: 0; ahorro neto: 0**.
No es una medición de bloques del volumen, pico transitorio ni ahorro futuro.

## Registro durable de promociones conocidas

`IndexGenerationJournal` conserva recibos por operación en el mismo estado
checksummed que selecciona el índice. Promover confirma puntero, recibo actual y
registro conjuntamente; revertir actualiza el recibo de esa operación conservando
ACL vigentes. Replay no duplica registros. El registro rechaza duplicados, recibos
inválidos o desacuerdo con el recibo actual. Su ausencia en estados anteriores es
compatible y **no se rellena con una historia supuesta**. Al completar otra
operación se conserva también el último recibo anterior que el estado ya
acreditaba; no reconstruye recibos perdidos. No se registra nada al revisar ni
al arrancar.

El registro cubre sólo recibos conocidos por este flujo; no descubre retrospectivamente
generaciones, respaldos externos, lectores o citas. `HistoryRegistryComplete` y
`ReaderRegistryComplete` permanecen false, igual que `CanRetire`. Todos los procesos
que escriban deben ser compatibles con la versión del estado; no se promete conservar
esta metadata al escribir desde un binario antiguo que ignore propiedades nuevas.
Esa incertidumbre tampoco habilita retirar archivos.

## Protocolo inspeccionado y bloqueo operativo

- Web resuelve desde LocalWorkbench mediante Core y la biblioteca seleccionada.
  Su Gate HTTP no es un registro de lectores entre procesos.
- CLI crea Workspace y llama a las mismas funciones de consulta/cita.
- MCP de biblioteca local usa Workspace.OpenReadOnly, valida locks y vuelve a
  aplicar permisos actuales. El puente MCP Web consulta las APIs de lectura.
- Core selecciona por snapshot y mantiene caché/pools por ruta de índice. Los
  locks de acceso y sincronización protegen operaciones; BEGIN IMMEDIATE excluye
  escritores para promover, pero permite lectores. Por sí solos no son una admisión durable
  por generación que cubra todas las conexiones/cachés y procesos.

Referencias de implementación revisadas: `Workspace.DocumentLibraryIndexed.cs`,
`Workspace.DocumentLibraryAccess.cs`, `Workspace.DocumentLibraries.cs`,
`DocumentLibraryCommands.cs`, `ReadOnlyDocumentLibraryAdapter.cs`,
`ReadOnlyProjectAdapter.cs` y `ReadOnlyRagWebAdapter.cs`.

El [siguiente corte implementa admisión para participantes /2](F7_ADMISION_GENERACIONES.md):
fábrica compartida, tenencia hasta cierre efectivo y barrera durable local Windows.
No habilita retiro ni acredita todos los clientes/referencias. Las clases de este
inventario siguen conservando lo no clasificado.

Antes de retirar a custodia falta completar un protocolo obligatorio por generación: cerrar
nuevas admisiones antes de seleccionar/abrir, acreditar el fin de lectores ya
admitidos y conexiones conservadas en Web/CLI/MCP, coordinar escritores y WAL,
persistir intención/resultado recuperables y verificar dependencias de citas y
puntos de recuperación. Debe rechazarse un cliente no participante y conservar
lo no clasificado. Un instante sin lectores detectados no sustituye esa prueba.
Después podrá probarse movimiento reversible sin borrado, interrupción/reinicio
y restitución con ACL actuales; **este corte no lo habilita**.

## Reproducción local

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation-review artifacts/revision-generaciones-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation artifacts/generacion-registro-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/revision-generaciones-edge-nueva "$env:RAG_DOCLING_PYTHON" generation
```

Sólo fixtures y perfiles nuevos, Docling/Edge instalados y embeddings deterministas.
Core verifica árbol sin cambios al revisar, estado readonly, nombres desconocidos,
huella/revisión obsoleta, procedencia conservada y registro atómico tras terminar
hijos antes/después de promoción. La revisión durante una promoción falla cerrada;
el lector nativo previo conserva su snapshot exacto. Edge recorre Documentos,
dos PDFs/versiones, Preguntar/cita/imagen histórica, Administración, revisión,
promoción y reinicio, reversión y revocación. No afirma MCP físico, apagado eléctrico,
red/OneDrive, Server 2016 ni inventario completo de conexiones. No toca 5079 o
datos de usuario. [Promoción por generación](F7_GENERACIONES_SQLITE.md).
