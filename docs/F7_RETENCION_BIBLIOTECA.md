# Retención: vista previa y aplicación acotada al índice

Recorrido: **Administración → Mantenimientos → Almacenamiento de biblioteca →
Retención de versiones de biblioteca → Revisar retención**. La biblioteca debe
estar configurada en ese host y tener mantenimiento habilitado. Sólo un
administrador accede; lector y contribuidor reciben rechazo del servidor.

La vista original `/preview` es una simulación de sólo lectura: **no guarda una
política, no elimina ni compacta**. Indica qué
versiones están fuera del objetivo solicitado y por qué se conservan. El objetivo
admite 1–20 versiones publicadas recientes por recurso, incluida la activa;
los empates se conservan juntos. Se usan fechas de creación de los sellos que
referencian cada versión, no un historial completo de reutilizaciones/accesos.
La publicación activa tiene prioridad incluso si reutiliza un sello más antiguo.
No añade menú principal ni administración MCP.

## Aplicación recuperable: sólo metadatos redundantes

En el mismo panel, **Revisar aplicación al índice** genera un plan separado
`library-retention-index-plan/1`. El único subconjunto aplicable retira registros
históricos de publicación cuyos miembros sean exactamente las versiones activas
y cuyo comprobante acredite contenido/acceso equivalentes. Conserva todas las
versiones, bundles, fragmentos, vectores, espacios, figuras, originales y citas.
No aplica la poda general de versiones ni devuelve espacio físico.

Se retienen la publicación activa y el objetivo de registros recientes entre
los duplicados. Un comprobante ausente o incompatible excluye esa publicación
de los candidatos. Se bloquea con pendiente/diario recuperable, paquete preparado,
biblioteca bloqueada o punto de migración/reversión, incluso si podría ser redundante.

El operador confirma aparte el plan de esa biblioteca. El servidor valida
revisión de workspace, contenido del índice, generación del diario y contexto;
usa los leases/bloqueos existentes de productor, sincronización, acceso y estado.
Conserva un respaldo SQLite consistente, verificado por SHA-256 e integridad,
antes de retirar metadatos. Cambio e informe `Applied` se confirman juntos en
una transacción SQLite. No hay migración al arrancar: el diario opcional se crea
sólo dentro de la aplicación explícita. No se reescribe `workspace.json`.

El mismo plan completado devuelve su resultado sin repetir. Antes del commit,
cancelación, fallo o interrupción no dejan metadatos parcialmente retirados ni
falso informe. Tras commit y pérdida de respuesta, un proceso nuevo puede revisar
el resultado/repetir el mismo plan sin volver a aplicar. Respaldos anteriores o
huérfanos se conservan para revisión local; no se borran automáticamente.

La reversión exige otra revisión y confirmación. Sólo reinserta los registros y
miembros retirados y marca `RolledBack` atómicamente. No reemplaza la base completa
ni restaura estado/ACL: una revocación posterior se conserva. No permite revertir
si cambió contenido, publicación, índice o trabajo; un respaldo ausente/corrupto
bloquea la reversión. Un plan ya revertido no vuelve a aplicarse por repetición.

Límites de este subconjunto: 200 versiones, 32 publicaciones, respaldo de hasta
32 MiB, 16 archivos y reserva conservadora dentro de 256 MiB. Los respaldos
contienen datos del índice y quedan bajo el estado privado con sus permisos;
no se descargan por la Web ni deben subirse a Git/instaladores. API sólo para
administrador, mantenimiento habilitado y mismo origen: `/api/library-retention/plan`,
`/apply` y `/rollback`. No acepta rutas, SQL o listas de filas del cliente.

## Protección y alcance

- Publicación activa, incluso documentos revocados: conservar datos no concede
  acceso de lectura. La consulta y los enlaces mantienen su autorización.
- Toda versión vinculada a una publicación SQLite histórica: conservar sus
  referencias, independientemente del objetivo de versiones recientes.
- Manifiesto pendiente, checkpoints y diario recuperable: conservar.
- Originales, extracciones, figuras, recorridos y comprobantes históricos:
  conservar íntegramente; no se borran ni se calcula su espacio libre.
- Punto de migración registrado: verificar con los controles existentes el
  respaldo y sus dependencias retenidas. Si falta o falla, conservar y pedir
  revisión local. Verificar dependencias no permite una reversión tras cambios.
- Puntos no registrados, respaldos externos y referencias no clasificadas:
  conservar; no se escanean archivos ajenos ni se supone que no existen.

Las versiones se agrupan sólo por identidad de biblioteca acreditada en
manifiestos actuales, pendientes o comprobantes históricos verificados. El
`resource_id` de SQLite identifica la extracción y puede cambiar entre versiones;
no es la identidad estable. Tampoco se agrupa por el nombre del archivo. Si falta
el comprobante, queda identidad/objetivo no clasificado y motivo de conservación.

El inventario lee sólo metadatos, sin inflar paquetes, vectores, texto o imágenes.
Muestra hasta 200 versiones; informa el total y si el inventario es parcial.
Inspecciona hasta 32 comprobantes enlazados desde el índice seleccionado,
con 512 KiB por comprobante y 2 MiB en total. Fuera de presupuesto o ante
incompatibilidad conserva sin clasificar, sin ampliar límites globales.
La consulta SQL tiene timeout de cinco segundos y admite cancelación.
El respaldo de migración conserva su límite existente de 64 MiB.

La conexión SQLite de `/preview` es de sólo lectura, sin pooling: no inicializa el índice ni
vacía pools de otras bibliotecas. Los bloqueos existentes de sincronización y
acceso protegen la observación; si cambia el estado, se pide actualizarla.
La huella incluye revisión, política e inventario: es informativa, **no una
autorización o confirmación de borrado**. No devuelve rutas físicas ni documentos.

En `/preview`, `InventoryComplete` describe metadatos, no descubrimiento
exhaustivo de dependencias. `CanApply=false`, `WouldRemove=0` y
`ReclaimableBytes=0` siguen invariantes. La aplicación separada cuenta registros
de publicación, nunca versiones retiradas o ahorro de disco.

Existe la primitiva técnica `LibraryIndexStore.Prune`, pero la publicación normal
SQLite y la importación de snapshots ya no la invocan: conservan datos históricos
y no clasificados. La primitiva SQL transaccional no resuelve por sí
sola la coordinación de índice, estado, figuras, originales y recuperación.

## Verificación reproducible

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll retention artifacts/retencion-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll retention-action artifacts/retencion-indice-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/retencion-regresion-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/retencion-edge-nueva "$env:RAG_DOCLING_PYTHON"
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/retencion-historial-nuevo "$env:RAG_DOCLING_PYTHON" retention
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/retencion-aplicacion-nueva "$env:RAG_DOCLING_PYTHON" retention-action
```

El modo `retention` usa TXT propios, SQLite y embeddings deterministas. Retiene
historia con la barrera existente después del sello y antes de la poda técnica;
no cambia el producto para fabricar ese escenario. Comprueba identidad,
comprobante ausente, repetición, bytes persistentes, revocación, pendiente,
cancelación, contención de sincronización, lector fresco, publicación reutilizada,
límite de 200, respaldo
ausente y reversión existente. El fixture de 201 documentos sólo verifica el
truncamiento de esta pantalla, no la capacidad de publicación.

La suite de migración incluye permisos Windows/Bearer de ensayo, rechazo
anónimo/lector/contribuidor, origen, campos desconocidos, otra biblioteca y
confirmación separada de aplicación/reversión. Edge usa perfil propio, loopback y PDF
ficticio: Documentos → Publicar → Preguntar con figura/cita → Administración →
Retención, teclado y lector rechazado. Volver a Preguntar conserva imagen/página.
El modo Edge `retention` añade cuatro versiones, objetivo alternativo, comprobante
ausente, índice no disponible/recuperado, revocación y móvil emulado de 390×844.
El host reducido y proveedor determinista no equivalen a identidad desde otro
equipo o inferencia real. Los resultados y capturas quedan locales.

## Pendiente: versiones, publicaciones posteriores y compactación

Antes de retirar versiones o archivos faltan un cierre verificable de
referencias y protocolo idempotente/recuperable de índice + estado + archivos,
con revisión/generación vinculadas al plan, revocación, concurrencia,
interrupción, repetición y reversión. Una dependencia no clasificada deberá
seguir protegida. Retirar filas no demuestra espacio devuelto al disco.

La aplicación acotada ejecuta `foreign_key_check`, integridad general y FTS5 de
contenido externo tanto en el respaldo como en la transacción. Los controles
prueban MATCH/cita de una versión compartida por dos publicaciones tras retirar
sólo una, e inyectan inconsistencia FTS en un fixture para rechazarla antes de aplicar:

```sql
INSERT INTO segments_fts(segments_fts, rank) VALUES('integrity-check', 1);
```

Referencia del control solicitado: [integrity-check de FTS5](https://www.sqlite.org/fts5.html#the_integrity_check_command).
Un `integrity_check` general no sustituye ese control de aceptación.

## Continuidad histórica SQLite al actualizar una fuente

Una cita guardada conserva publicación, evidencia y versión exactas. Para abrir
una publicación anterior se exige su comprobante validado, extracción completa
y original archivado con huella correcta. El mismo recurso/ruta debe seguir
publicado y legible según mantenimiento, revocaciones, audiencias y alcance
vigentes. No se aplican los permisos antiguos ni se reemplaza la evidencia por
la versión nueva. Si falta una dependencia se rechaza, sin reconstruirla por nombre.
La búsqueda normal sigue usando sólo la publicación actual.

Preguntar revalida las citas fijadas al leer la conversación; el original y la
figura usan la publicación/huella/versión citadas. No se regeneran al abrir una
cita. Una figura nueva no sustituye los bytes antiguos, incluso si el extractor
repite un ID local. Un retiro/revocación niega los enlaces directos y oculta la
respuesta/citas/figuras guardadas, también tras publicar y reiniciar.

El fixture actualiza la misma fuente PDF y publica desde Documentos: rojo ZX30
en página 2, luego azul ZX45 en página 3. Cargar otro archivo con el mismo nombre
crea otra identidad de inbox, por lo que el arnes actualiza su fuente local propia
y usa la vista previa/Publicar de Documentos para la revisión. No promete un
botón nuevo de reemplazo de archivos. Core también publica con un comprobante
histórico temporalmente ausente y comprueba que sus datos no se podan.

La conservación es deliberadamente amplia: no hay caducidad automática, recolección
de archivos ni espacio recuperado prometido; el índice puede crecer. No reconstruye
historia ya eliminada por versiones anteriores. El plan aplicado de metadatos
sigue sin ser una política futura; cambiar el corte bloquea su reversión anterior.
No amplía el contrato de revisiones/campañas, formatos legado ni dependencias
externas; requiere otro control antes de habilitar poda general o compactación.

Los recuentos anteriores 76/97 y 28/30/12 correspondían a suites distintas que
pasaron (legado/external y tres recorridos Edge); no eran fracciones de éxito ni
fallos pendientes.

El fixture de aplicación precarga vectores deterministas para dos espacios y
retiene dos sellos mediante la barrera posterior al sello. No valida cambio de
modelo real: el Sync actual no completa los vectores de un espacio nuevo si
reutiliza checkpoints anteriores sin esa caché. Ese diagnóstico queda separado.
H6 memoria sigue abierto: 15k verificados con fixture; no 20k ni 50k.
