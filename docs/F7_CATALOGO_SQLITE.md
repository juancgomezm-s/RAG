# Catálogo documental por filas (bloque 2)

El manifiesto de una biblioteca indexada ya no se reescribe entero en `workspace.json`: cada documento, paso completado, acceso, audiencia, dato de mantenimiento y lista del trabajo de publicación es una fila de `workspace-catalog.sqlite`, en la raíz del estado. `workspace.json` conserva los datos pequeños y un puntero con revisión, número de filas y huella.

## Cómo se confirma un cambio

1. Bajo `.workspace.lock`, las filas cambiadas se guardan como revisión siguiente en una transacción SQLite (`journal_mode=DELETE`, `synchronous=FULL`). La revisión vigente sigue legible.
2. El reemplazo atómico de `workspace.json` nombra la revisión nueva: ese es el punto de confirmación.
3. Si el proceso muere entre ambos pasos, la biblioteca sigue en la revisión anterior y la escritura siguiente descarta las filas sin confirmar.

El manifiesto pendiente guarda sólo sus diferencias con el publicado. La huella se actualiza con las filas cambiadas y se comprueba completa al leer del disco. Un catálogo ausente, alterado o de otra revisión es un error explícito; nunca se crea otro en silencio. Dentro de un proceso, todas las lecturas comparten una instancia validada e inmutable por biblioteca.

## Qué bibliotecas lo usan

- Las indexadas nuevas y las que pasan del formato legado al índice.
- Las ya indexadas conservan su manifiesto único hasta migrarlas: Administración › Almacenamiento de biblioteca, o por CLI:

```powershell
rag documents library catalog --library ID --state DIR
rag documents library migrate-catalog --library ID --preview-id ID_DE_LA_VISTA --confirm true --state DIR
```

Con `--rollback true` en ambas se vuelve al manifiesto único en cualquier momento, sin perder cambios posteriores.

**Compatibilidad.** Un binario anterior (Web, CLI o MCP) rechaza un espacio con catálogo sin modificarlo. Hay que actualizar juntos todos los que abren el mismo estado, y volver al manifiesto único antes de instalar una versión anterior.

**Respaldo.** `workspace.json` y `workspace-catalog.sqlite` son un solo estado. El respaldo integrado comprueba ambos y rechaza un paquete con sólo uno, o con el diario de SQLite sin resolver. Si se copia a mano, copiar los dos con el servicio detenido.

**Formato único.** La revisión `f8341b0` publicó en Main otro catálogo (`document-catalog/1`), sustituido por este el 28-12-2026. Los dos usan `documentCatalog` con formas distintas y no se convierten entre sí. Un espacio migrado con aquella revisión se rechaza intacto, con un mensaje que indica cómo recuperarlo: abrirlo con esa revisión o restaurar su `workspace.catalog-before-<revisión>.bak`, que no contiene los cambios posteriores.

## Listado por páginas

`ListDocumentLibraryPage` devuelve lo que puede ver el lector (revocaciones, audiencias, rutas vigentes y prefiltro), hasta 200 por página. `ListDocumentLibraryAdministrationPage` devuelve los publicados por ruta, con filtro, hasta 1.000. Ambas API proceden de `f8341b0` y también funcionan con bibliotecas sin migrar.

```powershell
rag documents library page --library ID --offset 0 --limit 50 --state DIR
```

## Medición (22-12-2026)

Mismo corpus sintético de 5.000 documentos de una línea, 20 visibles, embeddings deterministas de 32 dimensiones, Windows. «Antes» es `55e27eb`.

| Operación | Antes | Ahora |
| --- | --- | --- |
| Leer el estado de la biblioteca | 299 ms · 80 MiB asignados | 2,5 ms · 0,15 MiB |
| Cambiar un acceso | 348 ms · 162 MiB · 14.024 KiB escritos | 17 ms · 3,4 MiB · 9 KiB |
| Búsqueda léxica | 220 ms · 83 MiB | 15 ms · 3,2 MiB |
| Publicar una edición | 9,7 s · 2.324 MiB | 8,4 s · 1.237 MiB |
| `workspace.json` | 14.023 KiB | 4 KiB (catálogo: 15.960 KiB) |
| Pico de memoria del proceso | 639 MiB | 282 MiB |

Son medias de pocas repeticiones en un equipo en uso: valen como orden de magnitud. Publicar una edición sigue costando segundos porque vuelve a leer y verificar toda la carpeta; no depende del manifiesto. No se midió con embeddings reales ni con más de 5.000 documentos.

Comparación del 28-12-2026 con el catálogo de `f8341b0`, mismo corpus de 5.000 documentos y mismo equipo, proceso ya abierto:

| Operación | Manifiesto único | `f8341b0` | Este catálogo |
| --- | --- | --- | --- |
| Página de 100 documentos | 287 ms | 184 ms | 2,4 ms |
| Leer el estado | 207 ms | 286 ms | 3 ms |
| Cambiar un acceso | 404 ms | 901 ms | 36 ms |
| Publicar una edición | 13,2 s | 15,7 s | 14,4 s |

## Memoria retenida (corregido el 28-12-2026)

La memoria no crecía con el uso, pero la primera consulta dejaba retenidos búferes vacíos. Para comprobar el identificador del manifiesto se construía su JSON completo y se volvía a escapar dentro de otro JSON; .NET guarda esos búferes hasta una recolección completa posterior, que un servidor en reposo no hace. Ahora el mismo identificador se calcula por bloques (`WireIdentity`), con bytes idénticos.

Primera consulta de un proceso nuevo, sólo metadatos sintéticos, Windows, recolector de estación de trabajo:

| Memoria privada | 15.000 documentos | 50.000 documentos |
| --- | --- | --- |
| Pico | 216 → 82 MiB | 596 → 166 MiB |
| Retenida después | 181 → 75 MiB | 560 → 139 MiB |

También se corrigió:

- Al compactar el índice o revertirlo, el almacén anterior y sus vectores seguían en memoria hasta cerrar el proceso.
- La lista de archivos verificados crecía con cada versión sustituida; ahora tiene tope.
- La copia de una biblioteca que otro proceso sacaba del catálogo no se soltaba.

Resistencia, sin crecimiento: 600 vueltas de lectura, 240 cambios de acceso, 400 búsquedas, 60 publicaciones y 2.400 peticiones HTTP a una instancia aislada. No se midió con embeddings reales ni durante días.

## Límites que siguen

- El máximo de documentos pasó de 50.000 a 100.000 con el [bloque 6](F7_OPERACION_ESCALA.md). El tope de 1 MiB por archivo lo retiró después el [bloque 3](F7_CARGA_GRAN_VOLUMEN.md).
- El manifiesto completo permanece una vez en memoria por biblioteca y proceso; la página de Documentos se obtiene de esa instancia.
- Cada publicación conserva su comprobante histórico completo, proporcional al número de documentos.
- El respaldo admitía 128 MiB por archivo, que el catálogo alcanzaría hacia 40.000 documentos. El [bloque 6](F7_OPERACION_ESCALA.md) amplió ese límite.

## Correcciones incluidas

- Volver a un contenido ya publicado fallaba con «El comprobante no acredita esa publicación» si antes se había editado un documento: se exigía el mismo orden en dos listas que podían diferir. Ya ocurría en `55e27eb`.
- Calcular los documentos visibles era cuadrático con muchos ocultos.
- El historial de mantenimiento se ampliaba sobre la instancia leída.
- Pasar de página o filtrar en Documentos ya no vuelve a examinar la carpeta.

## Pruebas

Las pruebas de `f8341b0` se conservan adaptadas a este formato en `Library.Migration`: modos `catalog` (22) y `catalog-mass-upload` (14).

```powershell
dotnet build tests/Rag.Library.Catalog.Tests -c Release /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Catalog.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/catalogo-nuevo
```

49 controles: 400 cambios al azar comparados con lo releído del disco, identidad de citas en ambos sentidos, revocación entre procesos, cuatro escritores simultáneos, muerte del proceso antes de confirmar y durante la publicación, cancelación, reanudación, respaldo, catálogo ausente o alterado, y migración desde legado con reversión. `seed SALIDA N` y `probe SALIDA` repiten la medición.

Regresión local del 22-12-2026: índice 161, migración 122 y con índice externo 143, publicación durable 75, admisión 55 y de archivos 27, retención 25 y aplicada 52, generaciones 32, 21 y 27, lote 18, MCP 38, referencias portables 21, recuperación portable 34 y de código 29, acceso 23, capacidad 29, memoria 37, fases 27, historia 15, compactación 13, carga masiva 12, F7 23 y 9 de interfaz, Wikipedia 32, XLSX 52, conectores 150, y el recorrido Edge de publicación durable.

Regresión repetida el 28-12-2026 tras integrar Main: mismos recuentos, conectores 152, más los dos modos anteriores. `Manifest.Phases` se omite sola con menos de 2.816 MiB libres: ocurrió una vez con otras suites en paralelo y pasó sus 27 controles al repetirla.

Tres pruebas se actualizaron porque describían un comportamiento ya cambiado: `Library.Index` esperaba podar una versión que hoy se conserva como historia, `Publish.Durable` creaba una biblioteca legada que hoy nace indexada, y `Workspace.Memory` mide a propósito el manifiesto único. `Library.Migration` lote vuelve al manifiesto único para abrirlo con binarios anteriores.

El recorrido Edge de migración (`edge.cjs`) falla en `admin-navigation-opens-library-panel`, igual que en `55e27eb`; los botones de catálogo se comprobaron aparte en un navegador contra un host aislado.
