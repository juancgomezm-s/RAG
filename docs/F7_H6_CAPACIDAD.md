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
| **2. Ciclo de vida** | Biblioteca con almacenamiento `sqlite/1`. Comprende la sincronización incremental desde la carpeta, que guarda en el almacén cada documento ya procesado, y la publicación. La consulta y la respuesta, las citas, el estado, la revocación y las audiencias también pasan por el almacén. El `workspace.json` guarda solo un puntero y los contadores. Incluye la migración de la biblioteca actual sin recalcular vectores. | Pendiente |
| **3. Operación** | Ingesta en segundo plano con progreso y reanudación. Mantenimiento (mover, retirar y títulos), historial e importaciones portados. Paginación en las pantallas y topes por archivo mayores. | Pendiente |

## Pruebas

`tests/Rag.Library.Index.Tests`. Se ejecutan en local, sin red ni modelos:

```powershell
dotnet build tests/Rag.Library.Index.Tests/Rag.Library.Index.Tests.csproj -c Release -p:IncludeBundledOmniIkRuntime=false
$env:RAG_TEST_INDEX_DOCS = '0'      # solo corrección
dotnet artifacts/bin/Rag.Library.Index.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/library-index-qa
$env:RAG_TEST_INDEX_DOCS = '20000'  # escala: 20.000 documentos, 200.000 fragmentos
dotnet artifacts/bin/Rag.Library.Index.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/library-index-scale
```

Las pruebas de corrección:

- Extraen 12 documentos con el pipeline real.
- Comparan la búsqueda por palabras con la actual, en los modos `any` y `all`: conteo y orden de la ventana.
- Comparan la búsqueda vectorial con el coseno exacto: orden y puntuación.
- Comprueban la exclusión de versiones, la reconstrucción de la versión, la poda y los rechazos:
  - contenido distinto bajo la misma versión;
  - fragmento sin evidencia;
  - publicación con fragmentos sin vector.

## Medición de la etapa 1

Equipo local, prueba sintética: 20.000 documentos con 10 fragmentos cada uno (200.000 fragmentos) y vectores de 384 dimensiones.

| Medida | Resultado |
| --- | --- |
| Ingesta en el almacén | 169 s, unos 8 ms por documento |
| Publicación | 17 s |
| Tamaño del almacén | 1,35 GB |
| Búsqueda por palabras, término raro | 41 ms |
| Búsqueda por palabras, término muy frecuente | 385 ms |
| Búsqueda vectorial | 30 ms |
| Búsqueda híbrida | 193 ms |
| Búsqueda híbrida con un 10 % de versiones excluidas | 44 ms |
| Primera consulta, con carga de la caché vectorial | 17,6 s |

**Pendiente para la etapa 2:** la primera carga es lenta porque recorre los vectores por huella. Se resolverá guardando, en cada publicación, un archivo contiguo de vectores int8 y cargándolo en segundo plano al arrancar.

## Límites conocidos de la etapa 1

- **Conteo vectorial aproximado.** El número de fragmentos sobre el umbral de coseno se calcula sobre la copia int8. El orden y la puntuación de la ventana son exactos.
- **Tokenización.** FTS5 (`unicode61`, conservando los acentos) solo propone candidatos. Una palabra que contenga marcas combinantes sueltas, en texto no normalizado a NFC, podría no proponerse.
- **Términos muy frecuentes.** La búsqueda por palabras verifica como máximo 200.000 candidatos por consulta. Si los supera, la búsqueda se marca como limitada.
