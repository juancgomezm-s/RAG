# H6: admisión de archivos de una generación

## Brecha reproducida y alcance

Antes de este corte, dos procesos independientes pudieron completar
`LocalWorkspaceBackup.Inspect` y `LibraryIndexStore.GenerationFileSha` con la
admisión de la generación cerrada. Connect ya rechazaba lectores SQLite nuevos;
esas aperturas directas de archivos no pasaban por él. Se reprodujo con estado
offline sintético, sin conexiones nativas residuales, antes de editar producto.

`LibraryGenerationAdmission.OpenFamilyRead` es el punto compartido para esas
lecturas. Reconoce el nombre administrado de la generación, sus sufijos
`-wal`, `-shm`, `-journal` y el respaldo hermano `.before.sqlite`. Adquiere
admisión antes de abrir contenido y retiene la tenencia hasta cerrar el handle,
incluido DisposeAsync. No crea locks o identidades faltantes. Un fallo después de
adquirir la tenencia la libera; terminar el proceso libera los handles del SO.

Puede revisar una generación histórica **exacta y acreditada por recibo**, sin
redireccionar al índice seleccionado. Esto no cambia el requisito de selección
de las conexiones SQLite ordinarias. Mantenimiento conserva su sello y también
respeta el cierre. Un candidato sin publicar o formato legado no adquiere por
este helper un contrato de custodia: sigue fuera del ámbito elegible.

## Matriz de aperturas auditadas

| Entrada / operación | Protección comprobada |
| --- | --- |
| Web/CLI/MCP: consulta, cita, lector/conexión SQLite | Connect mantiene la admisión existente; selección vigente, sin pooling. |
| Administración: huellas de generaciones/referencias/respaldos, comprobación de promoción/reversión | GenerationFileSha usa el stream coordinado. Si se cierra la familia, no muestra una huella acreditada ni reutiliza una revisión vieja. |
| Inspección readonly de bundles de referencias | El pin del archivo usa el mismo stream, antes de abrir el archivo; conexión y pin retienen cada uno su tenencia. Continúan límites/WAL e immutable del contrato anterior. |
| backup inspect/create/verify y estado interior de portable-create/register | HashFile, OpenRegularRead y OpenPackage usan la apertura compartida. El stream de copia está protegido, no sólo la primera huella. Un cierre a mitad bloquea la siguiente apertura y no publica un ZIP parcial válido. |
| Copia/hash del exportador portable y Fingerprint de continuidad | Mismo helper si el nombre pertenece a la familia administrada; otros archivos conservan su comportamiento. |
| RetentionBackup / VACUUM INTO / validación de candidato | La fuente usa conexiones SQLite con tenencia. Flush directo ocurre en un candidato no publicado y bajo el productor; no se habilita custodia de candidatos. |
| Restauración/migración: salidas CreateNew | Destino nuevo validado, sin sustituir uno existente. No son una autorización para modificar una generación viva o custodiar respaldos. |
| Respaldos de retención/migración en otros nombres, originales/figuras, metadatos y directorios | Se conservan sus controles y dependencias; no se afirma exclusión por generación para cualquier operación de archivo. Fuera de limpieza/custodia en este corte. |

## Orden, plazo y recuperación

Orden: guardas de workspace/biblioteca que ya tiene el llamador, gate de
admisión, lectura atómica validada de identidad/estado, readers.lock compartido,
liberación del gate y handle de contenido. La consulta de admisión no toma otro
workspace lock. No se crea un mutex invertido entre estado y admisión.

Los locks de admisión fallan inmediatamente por conflicto: **0 reintentos y sin
espera de lock**. No se cancela un lector anterior ni se fuerza WAL/checkpoint.
La duración del handle es la de su operación acotada/cancelable; las pruebas
usan eventos deterministas con 15 s de espera y 30 s de barrera del hijo. No se
promete deadline de disco frente a un fallo del sistema de archivos.

El cierre durable no desaparece al morir un proceso. Drenar exige que se hayan
cerrado todos los handles participantes; reabrir requiere operación/sello
vigentes y drenaje. Otros índices usan otros archivos de control y siguen
accesibles. La copia completa mantiene también sus guardas previas de estado;
no es un snapshot transaccional contra herramientas que las ignoren.

## Compatibilidad y condición para custodia

No cambia formato, configuración o esquema al arrancar. El ámbito soportado es
Windows local fijo, rutas administradas sin enlaces y **todos los participantes
actualizados a este código**, incluidos CLI, MCP y utilidades. Un binario /2
anterior puede tener admisión nativa pero carecer de la admisión de archivos:
la etiqueta /2 por sí sola no acredita cobertura para retiro.

No se persiguen herramientas ajenas. Clientes antiguos, accesos directos,
aliases físicos no acreditados, red/sync y productores externos siguen fuera de
la garantía y bloquean custodia. Tampoco se infiere independencia de una copia,
de referencias no clasificadas ni del registro incompleto de respaldos.

Siguiente requisito exacto: delimitar y acreditar todos los productores/clientes
del ámbito que se quiera custodiar, completar referencias/recuperación y unirlo
a un diario de intención/restitución con ACL vigente. Sólo después podría
proponerse un plan conservador; aquí no hay movimiento, borrado ni limpieza.

## Reproducción

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll file-admission artifacts/archivos-core-nuevo
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/archivos-edge-nuevo $pythonDocling generation
```

`--baseline` se ejecuta antes del arreglo para acreditar ambas rutas abiertas.
El arnés final retiene una huella y la copia real del archivo en backup-create,
comprueba drenaje, nuevo acceso denegado, otro índice, muerte, cancelación,
excepción, DisposeAsync, reinicio, cita histórica, revocación y reversión.
Los hashes de inmutabilidad del arnés son un oráculo independiente sobre el
fixture, no otra ruta del producto. Edge usa handlers/assets reales en host
reducido, roles/embeddings sintéticos y PDFs propios. No acredita otro equipo,
biblioteca real, inferencia o aceptación H6. No cambia 5079 ni Ollama.
