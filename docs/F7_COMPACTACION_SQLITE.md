# H6: medición y ensayo de compactación SQLite

**Administración -> Mantenimientos -> Almacenamiento de biblioteca -> Espacio
del índice SQLite -> Medir espacio SQLite**. Requiere administración y el
mantenimiento existente de la biblioteca configurada. Lector y contribuidor
reciben rechazo; no acepta una ruta o SQL aportados por cliente.

`POST /api/library-compaction/preview` recibe sólo `{ "library": "identidad" }`
y devuelve `library-compaction-preview/1`, con `CanApply=false` y
`ReclaimedBytes=0`. No existe `/api/library-compaction/apply`, intercambio de archivos abiertos, VACUUM sobre el
índice servido ni limpieza al arrancar. En formatos no SQLite lo indica y conserva
el origen. El endpoint exige mismo origen y JSON sin campos desconocidos.

## Qué se mide

- Tamaño de página, número de páginas y freelist desde una lectura SQLite.
- Bytes lógicos (páginas por tamaño) y bytes internos reutilizables.
- Longitud observada de los archivos SQLite principal, WAL y SHM, por separado.
  Son longitudes de archivo, no bloques asignados del sistema de archivos ni
  espacio neto devuelto al volumen. Un archivo principal pequeño puede tener
  datos confirmados todavía en WAL. No se suman páginas libres como ahorro.
- Versión SQLite efectiva. No lee ni devuelve documentos, vectores o rutas.

La lectura usa los bloqueos existentes sync/acceso/estado y conexión sin pooling.
No fuerza checkpoint ni vacía pools de otras bibliotecas. Las longitudes físicas
pueden variar con conexiones/checkpoints y no son una autorización para actuar.
Si un escritor impide observar, se informa el rechazo sin modificar el índice.

## Ensayo reproducible, no ruta de mantenimiento operativo

El arnés propio reutiliza el proyecto de migración y una biblioteca nueva:

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll compaction artifacts/compactacion-core-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/compactacion-edge-nueva "$env:RAG_DOCLING_PYTHON" compaction
```

Sólo fixtures propios, salidas nuevas, Docling/Edge ya instalados, loopback y
proveedor determinista; no instala ni inicia modelos. Se crean dos versiones
del documento y una tabla desconocida que debe conservarse. El espacio libre
se fabrica con una tabla scratch propia de 2 MiB que se retira antes de medir:
no elimina ninguna versión, segmento, vector, original ni figura del producto.
No es una medición de beneficio en una biblioteca de usuario ni de escala.

La Backup API crea una instantánea consistente, incluyendo commits en WAL.
`VACUUM INTO` trabaja sobre esa instantánea y escribe un archivo candidato nuevo.
El anterior queda intacto. El candidato pasa integridad, FK, FTS5 de contenido
externo rank=1, MATCH y comparación de esquema/filas/ROWIDs de todas las tablas,
incluidas las no clasificadas. La comprobación FTS se revierte dentro de una
transacción para conservar las huellas de los archivos verificados.

Un lector nativo mantiene su snapshot anterior mientras la copia incorpora el
commit posterior en WAL. Se rechazan candidato corrupto o con una fila desconocida
retirada. Un hijo propio se termina después de escribir el candidato y antes de
verificarlo: no aparece recibo válido ni se instala la salida. Esto no es una
prueba de corte eléctrico ni de interrupción dentro de la llamada nativa.

Edge prueba medición administrativa, permisos, Documentos/Publicar/Preguntar,
dos revisiones del PDF, citas/figuras históricas y revocación tras publicar y
reiniciar. Se prepara el candidato con el host propio detenido, pero **no se
instala**: el reinicio sigue usando el índice anterior. Las figuras/citas se
comprueban en esa biblioteca preservada; no equivale a validar su GUI sobre un
índice intercambiado. Los archivos de evidencia permanecen fuera de Git.

## Intercambio de archivo abierto y promoción por generación

En el ensayo, con el host detenido, quedaron WAL/SHM, incluso un WAL vacío.
Una sonda exclusiva de archivo o ausencia momentánea de escritores no acredita
que no llegue otro lector. El cierre existente de pools es global; no demuestra
quiescencia durable del índice seleccionado entre procesos/MCP.

Por ello no se reemplaza un archivo abierto. El siguiente corte implementa una
[promoción separada por generación durable](F7_GENERACIONES_SQLITE.md), con
barreras de escritores y estado/puntero/recibo conjuntos, sin detener lectores
previos ni retirar sus archivos. Tiene plan y confirmación independientes,
límites e incompatibilidad explícita con clientes anteriores. Su reversión
rechaza publicaciones desplazadas y conserva revocaciones posteriores. No se
borran WAL/SHM. Una salida interrumpida no es una generación seleccionada válida.

No se habilita poda general ni compactación física de la biblioteca real; las
referencias desconocidas se conservan. Se mantiene abierto H6 memoria: 15k con
fixture, no 20k/50k. No se reconstruye historia previamente eliminada.

Referencias: [VACUUM y VACUUM INTO](https://www.sqlite.org/lang_vacuum.html),
[Backup API](https://www.sqlite.org/backup.html). VACUUM puede cambiar ROWIDs
implícitos; por eso el ensayo los compara y rechaza diferencias, sin asumir que
un integrity_check general acredita referencias o paridad FTS externa.
