# F7-H6 · Capacidad de biblioteca

**Objetivo:** que una biblioteca admita decenas de miles de documentos. Hoy admite unos 8.

## Por qué el límite actual no es un número que se pueda subir

| Restricción | Dónde | Efecto |
| --- | --- | --- |
| Todo el estado vive en un único `workspace.json` | `WorkspaceStore` | Tope de 128 MB. El archivo se reescribe entero en cada cambio, y la sincronización lo hace una vez por documento. |
| Índice vectorial dentro del estado | `DocumentHybridIndex` | Los vectores se guardan en JSON como `double`. Límite de 1.024 fragmentos y 262.144 componentes: con bge-m3 (1.024 dimensiones) caben **256 fragmentos**. |
| Selección de 1 a 8 corpus | `CollectHybridScope`, `DocumentContextProjection.Validate` | Cada documento de la biblioteca es un corpus. |
| Validación en cada pregunta | `QueryDocumentLibrary` | Cada pregunta reconstruye y revalida el índice completo y relee los originales de todos los documentos visibles. El coste crece con el tamaño de la biblioteca. |
| Topes por archivo | extractores | 1 MiB por documento. |

## Diseño

Cada biblioteca tiene un almacén **SQLite** propio: `Microsoft.Data.Sqlite`, una dependencia que el proyecto ya tenía. No hace falta ningún servicio nuevo.

- **Versiones inmutables.** Cada versión documental se guarda una sola vez como paquete. El paquete contiene la extracción, el plan, el inventario y las evidencias, es decir, lo mismo que antes guardaba el `workspace.json` de *staging*. Además, cada fragmento ocupa una fila.
  - Si se vuelve a guardar la misma versión, el contenido tiene que ser idéntico.
  - Las publicaciones comparten las filas: una publicación es solo una lista de versiones.
- **Búsqueda por palabras.** FTS5 propone los candidatos con una consulta por término. Después, el tokenizador actual decide qué términos coinciden exactamente, y el orden es el mismo de siempre:
  1. términos coincidentes;
  2. fuente;
  3. ruta;
  4. número de fragmento.
- **Búsqueda vectorial.** Los vectores unitarios se guardan en float32 y, además, cuantizados a int8. La búsqueda recorre en memoria la copia int8 con instrucciones SIMD. Después reordena los mejores candidatos con el coseno exacto calculado sobre el float32.
  - Con 1 millón de fragmentos de 1.024 dimensiones, el recorrido ocupa unos 1 GB.
- **Consulta acotada.** El ranking sale del almacén. Para construir el contexto se cargan solo las versiones de los fragmentos ancla. Con esas versiones se arma un estado mínimo en memoria y se usa la proyección de contexto existente, que añade vecinos, filas DOCX y citas.
- **Visibilidad.** Las versiones revocadas, retiradas o fuera de audiencia se excluyen antes de contar, y antes de llenar cualquier ventana.
- **Poda.** Al retirar una publicación se borran las versiones, fragmentos y vectores que ninguna otra publicación usa.

## Etapas

| Etapa | Contenido | Estado |
| --- | --- | --- |
| **1. Motor** | `LibraryIndexStore` y la extracción aislada por versión (`Workspace.ExtractLibraryVersion`, sin `workspace.json` compartido). Pruebas de equivalencia con la búsqueda actual y prueba de escala. | Construida |
| **2. Ciclo de vida** | Biblioteca con almacenamiento `sqlite-index/1`: alta, sincronización incremental y reanudable, publicación, consulta y respuesta, citas, revocación y audiencias desde el almacén. Migración de una biblioteca existente sin extraer ni vectorizar de nuevo. Comandos de CLI. | Construida |
| **3. Operación** | Ingesta en segundo plano con progreso. Pantallas web que aún leen el *staging* legado (fichas y páginas PDF, catálogo de páginas, vistas previas PDF). Mantenimiento a gran escala (historial de 128 revisiones), importaciones e historial portados. Paginación en las pantallas, solo lectura federada y topes por archivo mayores. | Pendiente |

## Etapa 2: cómo funciona

- **Alta.** `RegisterIndexedDocumentLibrary` crea la biblioteca con `Storage = "sqlite-index/1"` antes de su primera sincronización. Una biblioteca existente se pasa con `MigrateDocumentLibraryToIndex`. Las bibliotecas sin ese campo siguen exactamente igual que antes (8 documentos).
- **Capacidad.** `LibraryCapacity` vale 50.000 documentos para una biblioteca indexada y 8 para la legada. La aplican el escaneo de la carpeta, la validación del estado, las subidas y la pantalla Documentos (`DocumentLibraryCapacity`). El tope de 1 MiB por archivo no cambia.
- **Sincronización.** Cada documento se extrae en un espacio de trabajo desechable y su paquete se guarda en el índice. Los vectores se piden por lotes de 64 textos y solo para huellas que aún no tienen vector. Un paso se anota en el estado después de guardar sus vectores, y el estado se reescribe como mucho cada 30 segundos. Si el proceso se corta, la siguiente sincronización reutiliza lo que ya está en el índice. `--max-documents` limita cuántos documentos procesa una llamada.
- **Publicación.** El identificador de la publicación es el mismo que tendría en la biblioteca legada. Antes de cambiar el estado se vuelve a escanear la carpeta y se verifican las copias de los originales. Con el bloqueo de acceso tomado, la publicación anterior se poda del índice. La caché vectorial se carga al publicar.
- **Estado.** El `workspace.json` conserva el manifiesto (documentos, accesos y audiencias) y, por documento, el resultado y el número de fragmentos (`SegmentCount`). No guarda identificadores de fragmentos ni vectores: unos 1,2 KB por documento.
- **Consulta.** El almacén ordena los fragmentos visibles. Después se cargan solo las versiones de los aciertos y se construye el contexto con la proyección de siempre: vecinos, filas DOCX y citas. `Corpora` lista solo las versiones de los aciertos, no la biblioteca entera.
- **Citas.** La evidencia se busca por su columna en el índice. Después se aplican las mismas comprobaciones que en la biblioteca legada: versión visible, bytes del original, y reextracción CSV o DOCX.
- **Comprobantes de publicación.** Se comparan por número de fragmentos en vez de por la lista de identificadores, que se deriva del resultado. El tope de su archivo sube a 64 MiB.

CLI:

```powershell
Rag.Cli documents library register-indexed --library ID --root CARPETA --state ESTADO
Rag.Cli documents library sync --library ID --root CARPETA --provider PERFIL.json --state ESTADO [--max-documents N]
Rag.Cli documents library migrate-index --library ID --state ESTADO
```

## Pruebas

`tests/Rag.Library.Index.Tests`. Se ejecutan en local, sin red ni modelos:

```powershell
dotnet build tests/Rag.Library.Index.Tests/Rag.Library.Index.Tests.csproj -c Release -p:IncludeBundledOmniIkRuntime=false
$env:RAG_TEST_INDEX_DOCS = '0'      # solo corrección
dotnet artifacts/bin/Rag.Library.Index.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/library-index-qa
$env:RAG_TEST_INDEX_DOCS = '20000'  # escala del almacén: 20.000 documentos, 200.000 fragmentos
$env:RAG_TEST_LIFECYCLE_DOCS = '5000'  # escala del ciclo completo desde una carpeta
dotnet artifacts/bin/Rag.Library.Index.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/library-index-scale
```

Los embeddings de prueba son una proyección determinista de la bolsa de palabras, con un pequeño componente por texto. Ese componente evita empates exactos entre textos distintos, que float32 y double ordenarían de forma distinta.

Ciclo de vida (etapa 2), sobre una carpeta real con Markdown, CSV y texto:

- **Equivalencia.** La misma carpeta se publica como biblioteca legada y como indexada. Tienen el mismo identificador de publicación y dan el mismo resultado en 7 consultas × 3 modos (léxico, vectorial e híbrido): aciertos, rangos, puntuación de fusión, fragmentos del contexto, número de citas y marca de limitación. También coincide la búsqueda léxica de la API.
- **Revocación.** Con un documento revocado en ambas, los 21 resultados siguen coincidiendo, el documento no aparece y sus citas se rechazan.
- **Reanudación y crecimiento.** Se sincroniza por tandas (3 documentos y luego el resto). Una resincronización sin cambios no pide vectores. Con 30 documentos y una edición, la legada se bloquea y la indexada publica, vectoriza solo lo nuevo y poda la versión reemplazada, cuya cita deja de resolverse.
- **Reapertura** en otro objeto `Workspace`.
- **Migración.** Sin extraer ni vectorizar: los 21 resultados y las citas son los mismos y el estado baja de 191 KB a 14 KB. Después se puede sincronizar con normalidad.

Las pruebas de corrección del almacén (etapa 1):

- Extraen 12 documentos con el pipeline real.
- Comparan la búsqueda por palabras con la actual, en los modos `any` y `all`: conteo y orden de la ventana.
- Comparan la búsqueda vectorial con el coseno exacto: orden y puntuación.
- Comprueban la exclusión de versiones, la reconstrucción de la versión, la poda y los rechazos:
  - contenido distinto bajo la misma versión;
  - fragmento sin evidencia;
  - publicación con fragmentos sin vector.

## Mediciones

Equipo local, sin red ni modelos.

**Almacén** (20.000 documentos sintéticos con 10 fragmentos cada uno, es decir 200.000 fragmentos, y vectores de 384 dimensiones):

| Medida | Etapa 1 | Etapa 2 (formato 3) |
| --- | --- | --- |
| Ingesta en el almacén | 169 s | 200 s |
| Publicación | 17 s | 3,4 s |
| Tamaño del almacén | 1,35 GB | 1,55 GB |
| Búsqueda por palabras, término raro | 41 ms | 31 ms |
| Búsqueda por palabras, término muy frecuente | 385 ms | 334 ms |
| Búsqueda vectorial | 30 ms | 24 ms |
| Búsqueda híbrida | 193 ms | 166 ms |
| Búsqueda híbrida con un 10 % de versiones excluidas | 44 ms | 36 ms |
| Primera consulta, con carga de la caché vectorial | 17,6 s | 3,8 s |

En la etapa 2 la carga en frío baja porque los vectores float32, que solo se usan para reordenar, viven en su propia tabla (`vectors_exact`). Así el recorrido que llena la caché lee solo filas int8 compactas. El almacén crece porque las dos tablas repiten la clave.

**Ciclo completo** (5.000 expedientes Markdown en una carpeta, extraídos con el pipeline real, vectores de 384 dimensiones, todo en una sola llamada de sincronización):

| Medida | Resultado |
| --- | --- |
| Sincronización y publicación | 203 s, unos 41 ms por documento |
| `workspace.json` | 6,2 MB |
| Índice SQLite | 99 MB |
| Consulta híbrida, término raro | 81 ms |
| Consulta híbrida, términos frecuentes | 363 ms |
| Consulta léxica | 316 ms |
| Resolución de una cita | 84 ms |
| Primera consulta tras reabrir el proceso | 507 ms |

**Migración de una copia del estado real de 5079** (8 documentos, entre ellos un PDF de 520 KB): tardó menos de un segundo. El `workspace.json` bajó de 1,88 MB a 23 KB, las cinco búsquedas léxicas de control dieron el mismo resultado y las citas, también las del PDF, se resolvieron con sus bytes verificados. El estado real no se tocó.

## Límites conocidos de la etapa 1

- **Conteo vectorial aproximado.** El número de fragmentos sobre el umbral de coseno se calcula sobre la copia int8. El orden y la puntuación de la ventana son exactos.
- **Tokenización.** FTS5 (`unicode61`, conservando los acentos) solo propone candidatos. Una palabra que contenga marcas combinantes sueltas, en texto no normalizado a NFC, podría no proponerse.
- **Términos muy frecuentes.** La búsqueda por palabras verifica como máximo 200.000 candidatos por consulta. Si los supera, la búsqueda se marca como limitada.

## Límites conocidos de la etapa 2

- **Pantallas web pendientes.** Las fichas y páginas de PDF, el catálogo de páginas y las vistas previas PDF leen el *staging* legado. En una biblioteca indexada no muestran nada, y la sincronización rechaza las vistas previas PDF. Por eso el servicio 5079, que las usa, **no se ha migrado**: la migración se probó sobre una copia de su estado.
- **Mantenimiento.** El historial admite 128 revisiones, así que una fuente con mantenimiento no puede registrar miles de altas una a una.
- **Importaciones y federación.** La importación de instantáneas sigue el camino legado y se rechaza en una biblioteca indexada. Las bibliotecas montadas en solo lectura (federadas) todavía no abren el índice.
- **Revisiones.** `ReadDocumentLibraryReviewScope` y el historial de revisiones verifican los bytes de todos los documentos visibles en cada llamada. Con decenas de miles de documentos, esa verificación es lenta.
- **Conteo híbrido.** En modo híbrido, `TotalCandidates` es una cota inferior: el mayor de los dos conteos. En los modos léxico y vectorial es el conteo de siempre.
- **Empates.** Dos fragmentos distintos con cosenos que difieren menos que la precisión de float32 pueden ordenarse distinto que en la biblioteca legada.
- **Respuesta generada.** No tiene prueba propia. Recibe el mismo contexto que en la biblioteca legada, y ese contexto sí se compara.

## Regresión heredada (etapa 2)

Se corrieron 22 suites heredadas relacionadas con bibliotecas, de `OneDrive\Documentos\RAG\tests` (`Run-FullRegression.ps1`, con el Python de Docling), en dos copias aisladas: la base `c6d0a37` y esta rama. Las suites fueron biblioteca, historial, almacenamiento, presupuesto, federación, CSV, DOCX, audiencias, esquema y catálogo de recursos, producto, instantáneas, exportación sellada, híbrida, contexto, respuesta, PDF y copia de seguridad. También corrieron las 63 pruebas Node de interfaz.

- **Resultado igual en las dos copias:** 20 suites correctas y todas las pruebas Node correctas.
- **Fallan en ambas por entorno:** `csv-ingestion-web` y `docx-ingestion-web`. Las dos necesitan `Rag.Mcp.LocalReadOnly`, que en la copia aislada no compila.
- **Defectos que la regresión encontró en la rama, ya corregidos:**
  - la CLI consultaba la capacidad antes de que existiera el estado;
  - el aviso de carpeta llena decía «8» en vez de «ocho», el texto que espera la prueba de producto.

No es una regresión completa: quedan fuera las suites de código ABL, F2 y OmniIk, que no tocan bibliotecas.
