# Retención de versiones: vista previa administrada

Recorrido: **Administración → Mantenimientos → Almacenamiento de biblioteca →
Retención de versiones de biblioteca → Revisar retención**. La biblioteca debe
estar configurada en ese host y tener mantenimiento habilitado. Sólo un
administrador accede; lector y contribuidor reciben rechazo del servidor.

Este primer corte es una simulación de sólo lectura: **no guarda una política,
no elimina ni compacta, no tiene botón o endpoint de aplicación**. Indica qué
versiones están fuera del objetivo solicitado y por qué se conservan. El objetivo
admite 1–20 versiones publicadas recientes por recurso, incluida la activa;
los empates se conservan juntos. Se usan fechas de creación de los sellos que
referencian cada versión, no un historial completo de reutilizaciones/accesos.
La publicación activa tiene prioridad incluso si reutiliza un sello más antiguo.
No añade menú principal ni administración MCP.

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

La conexión SQLite es de sólo lectura, sin pooling: no inicializa el índice ni
vacía pools de otras bibliotecas. Los bloqueos existentes de sincronización y
acceso protegen la observación; si cambia el estado, se pide actualizarla.
La huella incluye revisión, política e inventario: es informativa, **no una
autorización o confirmación de borrado**. No devuelve rutas físicas ni documentos.

`InventoryComplete` describe la enumeración de metadatos, no el descubrimiento
exhaustivo de dependencias. `CanApply=false`, `WouldRemove=0` y
`ReclaimableBytes=0` siempre. No se inventa ahorro de disco.

Existe una poda técnica `LibraryIndexStore.Prune` al terminar una publicación
SQLite. Esta vista no cambia ese comportamiento ni promete una política durable
para publicaciones futuras. La primitiva SQL transaccional no resuelve por sí
sola la coordinación de índice, estado, figuras, originales y recuperación.

## Verificación reproducible

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll retention artifacts/retencion-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/retencion-regresion-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/retencion-edge-nueva "$env:RAG_DOCLING_PYTHON"
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/retencion-historial-nuevo "$env:RAG_DOCLING_PYTHON" retention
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
ausencia de endpoint de aplicación. Edge usa perfil propio, loopback y PDF
ficticio: Documentos → Publicar → Preguntar con figura/cita → Administración →
Retención, teclado y lector rechazado. Volver a Preguntar conserva imagen/página.
El modo Edge `retention` añade cuatro versiones, objetivo alternativo, comprobante
ausente, índice no disponible/recuperado, revocación y móvil emulado de 390×844.
El host reducido y proveedor determinista no equivalen a identidad desde otro
equipo o inferencia real. Los resultados y capturas quedan locales.

## Pendiente para aplicar y compactar

Antes de añadir confirmación o retirar algo faltan un cierre verificable de
referencias y protocolo idempotente/recuperable de índice + estado + archivos,
con revisión/generación vinculadas al plan, revocación, concurrencia,
interrupción, repetición y reversión. Una dependencia no clasificada deberá
seguir protegida. Retirar filas no demuestra espacio devuelto al disco.

Control reservado para esa futura aplicación, **no ejecutado ni necesario para
esta vista previa**: `foreign_key_check`, MATCH/cita de una versión compartida
entre dos publicaciones tras retirar sólo una y comprobación FTS5 de contenido
externo:

```sql
INSERT INTO segments_fts(segments_fts, rank) VALUES('integrity-check', 1);
```

Referencia del control solicitado: [integrity-check de FTS5](https://www.sqlite.org/fts5.html#the_integrity_check_command).
Un `integrity_check` general no sustituye ese control de aceptación.
H6 memoria sigue abierto: 15k verificados con fixture; no 20k ni 50k.
