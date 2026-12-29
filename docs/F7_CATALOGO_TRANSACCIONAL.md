# Catálogo documental transaccional (bloque 2)

> **Sustituido.** Describe el formato `document-catalog/1` de la revisión `f8341b0`, que ya no está en el código. El vigente es el [catálogo por filas](F7_CATALOGO_SQLITE.md). Se conserva como registro del diseño y de su medición; sus comandos no sirven con la versión actual.

## Operación y compatibilidad

El catálogo documental completo se puede migrar explícitamente, sin reextraer ni regenerar embeddings. Las bibliotecas que no han migrado conservan el formato anterior; se mantienen las APIs existentes y la pantalla Documentos usa una consulta paginada en ambos formatos.

```powershell
# Usar la compilación nueva y un directorio de estado existente (no la raíz de documentos).
Rag.Cli.exe documents library migrate-catalog --state C:\ruta\estado
Rag.Cli.exe documents library page --state C:\ruta\estado --library biblioteca --offset 0 --limit 100
```

La migración conserva un respaldo exacto `workspace.catalog-before-<revision>.bak`, comprueba la reconstrucción y cambia la referencia en `workspace.json` solamente tras hacer el commit durable de SQLite. Es idempotente: si ya está migrado, informa la revisión vigente. Hay que utilizar la versión nueva del ejecutable en todos los procesos que abran ese espacio. Las versiones anteriores rechazan la propiedad desconocida, en vez de omitir la información. El respaldo previo permite recuperar el estado anterior **antes** de nuevas escrituras; restaurarlo después requiere reconciliar cambios posteriores de publicación y acceso, y no es una reversión automática.

## Contrato de persistencia

- El catálogo se encuentra en `document-library/catalog/<id>.sqlite` dentro del estado, no dentro de la fuente. El sobre JSON checksummed contiene la referencia de id, revisión, número de filas y checksum; la revisión publicada es la única fuente de verdad.
- Filas separadas para cabeceras de biblioteca, manifestaciones pendientes/publicadas, checkpoints, revocaciones, audiencias y mantenimiento (documentos, rutas e historial). Los identificadores de recursos, versiones, manifiestos, citas y generaciones del índice existente se conservan. Las revisiones de acceso, mantenimiento y publicación siguen su contrato previo.
- Cambio de estado bajo el mismo lock del workspace: la transacción SQLite escribe solo versiones de filas modificadas; filas retiradas cierran su intervalo. La referencia se publica mediante reemplazo atómico del JSON. Si se interrumpe entre ambos pasos, la revisión futura no se lee y el siguiente guardado descarta sus filas especulativas. Se conservan revisiones históricas para lectores de admisión que ya capturaron la referencia anterior.
- Paginación SQL `LIMIT/OFFSET`, total y filtrado consistente con el orden ordinal de la pantalla Documentos. La lista para lectores respeta revocaciones, ruta vigente, retiro de documentos/biblioteca, audiencias y prefiltro; la lista administrativa conserva la distinción entre visible y oculto. El checksum de todas las filas se comprueba antes de devolver la página y no se materializa el manifiesto completo en ese camino.
- Respaldo local: inventario y verificación del ZIP comprueban la referencia y reconstrucción del catálogo; el archivo SQLite debe viajar con el sobre. Se mantienen los límites anteriores de respaldo. No se toca ningún modo de autenticación ni se publica la instalación de pruebas.

## Evidencia de capacidad, no de inferencia

Prueba reproducible con 15.000 documentos **sintéticos en el manifiesto** (30.001 filas, sin texto extraído ni vectores). Misma página administrativa de 100 documentos con offset 500, mismos extremos, total y estado, tres procesos nuevos por formato, Linux, .NET SDK 10.0.403, Release:

| Métrica (mediana) | JSON legado | SQLite | Reducción |
| --- | ---: | ---: | ---: |
| Pico de memoria residente del proceso (MiB) | 274,4 | 99,2 | 63,9 % |
| Asignaciones gestionadas (MiB) | 334,0 | 98,1 | 70,6 % |
| Tiempo de consulta (ms) | 1.554 | 921 | 40,7 % |
| Tamaño de `workspace.json` (bytes) | 18.723.694 | 3.023 | 99,98 % |

El SQLite ocupa 16.896.000 bytes en la primera revisión; el respaldo previo se conserva. No se afirma ahorro total de disco. La lectura genérica del workspace todavía reconstruye el estado documental para conservar los algoritmos existentes; el ahorro medido corresponde a la consulta paginada, no a todo el pipeline de publicación o recuperación. Las escrituras comparan las filas completas y guardan solo los cambios; el historial requiere una futura política de compactación segura. Los controles de capacidad 20k/50k, la eliminación de límites de archivos o fragmentos, los modelos y la recuperación vectorial siguen fuera de esta medición.

### Reproducción

```bash
dotnet build tests/Rag.Library.Migration.Tests/Rag.Library.Migration.Tests.csproj -c Release -p:IncludeBundledOmniIkRuntime=false
# El repo usa su cache NuGet configurada; preparar Microsoft.Data.Sqlite 10.0.12 antes de compilar.
DLL=artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll
dotnet "$DLL" catalog /tmp/rag-catalog-functional
dotnet "$DLL" catalog-mass-upload /tmp/rag-catalog-http
dotnet "$DLL" mass-upload /tmp/rag-catalog-legacy-http
dotnet "$DLL" suite /tmp/rag-catalog-existing-migration
dotnet "$DLL" catalog-bench-seed /tmp/rag-catalog-bench 15000
for i in 1 2 3; do dotnet "$DLL" catalog-bench-read /tmp/rag-catalog-bench; done
dotnet "$DLL" catalog-bench-migrate /tmp/rag-catalog-bench
for i in 1 2 3; do dotnet "$DLL" catalog-bench-read /tmp/rag-catalog-bench; done
```

Usar rutas nuevas y dedicadas en las pruebas. Las pruebas HTTP usan embeddings sintéticos, 23 documentos reales de texto ficticio, transferencia por lotes, repetición con pérdida de respuesta, rechazo de otro contenido con el mismo ID, publicación y cita tras reapertura. Resultados: 21 controles funcionales del catálogo, 14 controles HTTP con catálogo, 12 controles HTTP en el formato anterior y 51 del recorrido previo de migración de índice. Compilación Release con 0 advertencias y 0 errores. La prueba funcional usa un proceso nuevo, registro de audiencias, revocaciones, cancelación, fallo tras un commit no publicado, concurrencia con reintento de lock, continuidad de publicación pendiente, respaldo verificado y rechazo de corrupción.
