# H6: referencias administradas y recuperación

Administración → Mantenimientos → Almacenamiento → **Evidencia que protege las
generaciones** → **Revisar referencias y recuperación**. Verificar una revisión
guardada rechaza cambios de estado/dependencias, limpia la tabla y pide revisar
de nuevo. Dos acciones de lectura; no hay acción de retiro.

`POST /api/library-compaction/generation/references` reutiliza autorización
administrativa, mismo origen, Gate y JSON estricto. Sólo biblioteca configurada
y reviewId opcional: no rutas, SQL o biblioteca ajena. Lector, aportador y anónimo
no acceden; no se agrega administración por MCP ni se conceden permisos de lectura.

## Contrato e identidades

`library-generation-references/1` distingue publicación/versión lógica de las
copias físicas identificadas por artefacto/generación. Usa manifiesto actual y
ReadLibraryPublicationProof, validador de citas; coteja miembros, resultId, fuente
y cantidad/conjunto de evidencias de bundles validados. No reutiliza el último
resultado para inventariar historia. Una cita duplicada no prueba independencia.

IDs comunes vinculan originales administrados (longitud/hash) y expedientes PDF
validados por PdfFigureEvidenceStore, fijados a publicación/fuente/versión. Se
muestran hashes/contadores/IDs opacos: no texto, captions, imágenes, URLs, nombres
de documentos ni rutas. Las dependencias compartidas explican que varias copias
del índice pueden seguir necesitando el mismo original/figura.

La referencia revocada sigue protegida y se marca denegada o fuera del corte.
RecheckAtRead exige comprobar ACL al abrir, no concede acceso. Figura ausente o
corrupta: no verificada; nunca se sustituye por otra versión. Otros suplementos
visuales no clasificados siguen protegidos.

Recibos de promoción/reversión y hashes de sus respaldos se relacionan con
artefactos. Verificar bytes no autoriza revertir. El punto de migración registrado
reutiliza ReadMigrationBackup. Otros archivos en migrations/retention se observan
sólo por metadata opaca: no se deserializa un respaldo no atribuible ni se deduce
su biblioteca por el nombre. Lo desconocido protege todas las generaciones.

## Revisión sin cambios de archivos

Es una revisión separada: el inventario previo de metadata sigue sin abrir SQLite.
sync/access compartidos y estado validado excluyen al productor administrado.
La inspección interna es readonly, sin pooling: fija el archivo principal con
FileShare.Read y rechaza WAL/journal no vacío. Sólo Windows local fijo fuera de
raíces sincronizadas conocidas. Si no acredita las precondiciones, conserva sin
clasificar; no fuerza checkpoint, limpia auxiliares, crea staging ni repara.

La URI interna immutable=1 evita crear WAL/SHM. SQLite omite locks/detección de
cambios en ese modo, por eso se exige el pin y las precondiciones; no se usa en
consultas ordinarias. URI, modo y pin se revalidan por conexión, que conserva su
pin tras cerrar el store. Se mantiene admisión /2 y su cierre durable. Sólo una
generación anterior exacta, acreditada por recibos, obtiene el contexto interno
de inspección. [Semántica SQLite](https://www.sqlite.org/uri.html).

El pin del principal **no excluye globalmente productores WAL externos**. Se
comparan hash/digest y familia física (incluida aparición de auxiliares) antes y
después. Herramientas directas y carreras externas no se acreditan para retiro.
No se mueven/eliminan índices, originales, figuras, respaldos o WAL/SHM.

## Presupuestos y siguiente requisito

Un [registro separado de exportaciones portables](F7_REFERENCIAS_PORTABLES.md)
incorpora procedencia de un productor controlado y sus dependencias exactas.
Administración lo presenta protegido; no lo considera una copia autónoma.

Hasta ocho índices/respaldos, 32 MiB por principal, 200 versiones/32 publicaciones
por índice, 256 referencias, 32 comprobantes y 32 entradas por carpeta de
recuperación. Comprobantes hasta 512 KiB y otras dependencias hasta 8 MiB;
observaciones/hash acumulados, incluidas relecturas, hasta 256 MiB. Formato
incompatible, corrupción, truncamiento o dependencia no verificada se conserva.

CanRetire, IndependentCopyProven e HistoryRegistryComplete son siempre false.
Movimiento/ahorro: cero. InventoryComplete describe sólo el subconjunto observado,
no el registro global de referencias. Quedan sin acreditar citas exportadas,
conversaciones/clientes externos, otros productores visuales, puntos de retención
sin recibo atribuible, respaldos fuera del estado y herramientas no participantes.

Antes de custodia faltan registro obligatorio/completo de referencias y recuperación,
coordinación de productores/operaciones de archivo/WAL no cubiertos y diario de
intención/restitución con ACL actuales. Duplicación o ausencia momentánea de
lectores no lo suplen. No habilita retiro ni acepta H6/F2.

## Reproducción

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation-references artifacts/referencias-core-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll admission artifacts/referencias-admision-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/referencias-edge-nueva <Python-Docling-instalado> generation
```

Fixtures: dos generaciones/publicaciones, historia/duplicados, readonly/reinicio,
citas, revocación, reversión, índice/comprobante corruptos, original ausente,
puntos no atribuibles y truncamiento. Hijos independientes comprueban escritura
del principal y exclusión del productor administrado. Edge recorre Administración
y PDF/figura/cita histórica, versión correcta, revisión obsoleta sin tabla residual
y lector rechazado. Host reducido con handlers/componentes de producto y vectores
deterministas. No acredita inferencia, ThinkPad, Server 2016, red/sync ni biblioteca
real. No cambia 5079 u Ollama.
