# F7-H6 · Capacidad de biblioteca

**Objetivo:** que una biblioteca admita decenas de miles de documentos. El punto de partida del hito era de unos ocho.

**Situación al 29 de diciembre:** el máximo es de 100.000 documentos por biblioteca indexada, con ensayos sintéticos de 20.000 y 100.000 en [operación y escala](F7_OPERACION_ESCALA.md). Lo que sigue en este documento es el historial anterior.

**Validación operativa al 4 de diciembre:** el ciclo de producto quedó comprobado hasta **15.000 documentos sintéticos**, con consulta y cita tras reiniciar. Los 50.000 siguen siendo un tope técnico, no una capacidad operativa acreditada; el intento de 20.000 se canceló por memoria. Los cortes históricos y las métricas se detallan abajo. No se migró la biblioteca del usuario.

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
- **Búsqueda vectorial.** Los vectores unitarios se guardan en float32 y, además, cuantizados a int8. La búsqueda recorre la copia int8 con instrucciones SIMD; desde el [bloque 4](F7_BUSQUEDA_MEMORIA_ACOTADA.md) la lee por bloques, en memoria hasta un límite y el resto desde el disco. Después reordena los mejores candidatos con el coseno exacto calculado sobre el float32.
  - Con 1 millón de fragmentos de 1.024 dimensiones, el recorrido ocupa unos 1 GB.
- **Consulta acotada.** El ranking sale del almacén. Para construir el contexto se cargan solo las versiones de los fragmentos ancla. Con esas versiones se arma un estado mínimo en memoria y se usa la proyección de contexto existente, que añade vecinos, filas DOCX y citas.
- **Visibilidad.** Las versiones revocadas, retiradas o fuera de audiencia se excluyen antes de contar, y antes de llenar cualquier ventana.
- **Poda.** Al retirar una publicación se borran las versiones, fragmentos y vectores que ninguna otra publicación usa.

## Etapas

| Etapa | Contenido | Estado |
| --- | --- | --- |
| **1. Motor** | `LibraryIndexStore` y la extracción aislada por versión (`Workspace.ExtractLibraryVersion`, sin `workspace.json` compartido). Pruebas de equivalencia con la búsqueda actual y prueba de escala. | Construida |
| **2. Ciclo de vida** | Biblioteca con almacenamiento `sqlite-index/1`: alta, sincronización incremental y reanudable, publicación, consulta y respuesta, citas, revocación y audiencias desde el almacén. Migración de una biblioteca existente sin extraer ni vectorizar de nuevo. Comandos de CLI. | Construida |
| **3. Operación** | Pantallas PDF y vistas previas PDF sin *staging* legado, solo lectura (federación, MCP, lectores de revisión), importación de instantáneas, mantenimiento por lotes con historial móvil, revisiones sin releer cada archivo, publicación en segundo plano con avance y lista paginada en la pantalla Documentos. | Construida (ver límites) |

## Etapa 2: cómo funciona

- **Alta.** `RegisterIndexedDocumentLibrary` crea la biblioteca con `Storage = "sqlite-index/1"` antes de su primera sincronización. Una biblioteca existente se pasa con `MigrateDocumentLibraryToIndex`. Las bibliotecas sin ese campo siguen exactamente igual que antes (8 documentos).
- **Capacidad.** `LibraryCapacity` vale 50.000 documentos para una biblioteca indexada y 8 para la legada. La aplican el escaneo de la carpeta, la validación del estado, las subidas y la pantalla Documentos (`DocumentLibraryCapacity`). El tope de 1 MiB por archivo no cambia.
- **Sincronización.** Cada documento se extrae en un espacio de trabajo desechable y su paquete se guarda en el índice. Los vectores se piden por lotes de 64 textos y solo para huellas que aún no tienen vector. Un paso se anota en el estado después de guardar sus vectores, y el estado se reescribe como mucho cada 30 segundos. Si el proceso se corta, la siguiente sincronización reutiliza lo que ya está en el índice. `--max-documents` limita cuántos documentos procesa una llamada.
- **Publicación.** El identificador de la publicación es el mismo que tendría en la biblioteca legada. Antes de cambiar el estado se vuelve a escanear la carpeta y se verifican las copias de los originales. Con el bloqueo de acceso tomado, la publicación anterior se poda del índice. Al publicar se preparan los bloques de vectores de la publicación nueva.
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

La operación por Administración incorpora ahora vista previa por biblioteca, confirmación ligada a revisión, punto de recuperación verificado y reversión condicionada. Ver [migración administrada](F7_MIGRACION_BIBLIOTECA.md); este corte no activa migraciones al arrancar ni migra el modo intermedio externo desde la pantalla.

## Etapa 3: operación

- **Pantallas PDF.** Las fichas de producto, el catálogo de páginas y el reanclaje de páginas de origen ya no abren `document-library/state`. Usan `Workspace.ReadPublishedLibraryResource`, que devuelve la extracción publicada de una versión con solo sus fragmentos publicados, en los dos almacenamientos. No autoriza por sí mismo: cada evidencia se sigue autorizando antes de mostrarse.
- **Vistas previas PDF.** La sincronización indexada acepta las expectativas de vista previa: compara el resumen del informe PDF con lo que guarda el índice (versión ya extraída) o con la extracción nueva.
- **Solo lectura.** Un `Workspace` de solo lectura abre el índice existente en modo `ReadOnly` de SQLite, sin crearlo ni cambiarlo, y comprueba el formato. Si el índice falta, lo dice. Dentro del proceso dueño, un lector de solo lectura comparte el almacén y la caché vectorial del dueño.
- **Instantáneas.** La importación de instantáneas de fixtures, sobre una biblioteca indexada, extrae cada versión en un espacio de trabajo desechable, la guarda en el índice, vectoriza solo los textos nuevos, publica en el índice y poda lo que ya no se usa.
- **Mantenimiento.** `AddDocumentMaintenanceBatch` registra hasta 4.096 archivos con un solo escaneo de la carpeta y una sola escritura de estado. Cada archivo tiene su evento y empieza oculto, como un alta suelta. Repetir el mismo lote no cambia nada. Una biblioteca indexada no tiene tope práctico de revisiones y guarda los 4.096 eventos más recientes; una operación reintentada más antigua que esa ventana falla igual, porque su revisión esperada ya no coincide. La legada conserva su tope de 128. El catálogo admite tantos documentos como la capacidad de la biblioteca.
- **Visibilidad por lotes.** `SetPublishedDocumentLibraryAccessBatch` muestra u oculta muchos documentos en un solo cambio de estado.
- **Revisiones.** En una biblioteca indexada, `ReadDocumentLibraryReviewScope` y los ámbitos históricos vuelven a calcular el hash de un archivo solo si cambió su tamaño o sus marcas de tiempo desde la última verificación correcta en el proceso. Un archivo que cambió mientras se verificaba no se recuerda.
- **Pantalla Documentos.** En una biblioteca indexada, «Publicar» registra los archivos nuevos por lotes y publica en segundo plano. La pantalla consulta el avance (`GET /api/documents/publish/status`) y mientras tanto se sigue consultando la publicación anterior. Si el proceso se reinicia, volver a publicar retoma el trabajo guardado. La lista de publicados se pagina (200 por página) y se filtra por ruta. Las listas del plan muestran los primeros 20 nombres. La biblioteca legada mantiene el flujo anterior.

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

Operación (etapa 3):

- **Recurso publicado.** La misma extracción y los mismos fragmentos en la legada y en la indexada, y cada fragmento resuelve su cita. Una publicación obsoleta se rechaza.
- **Solo lectura.** Un almacén de solo lectura, en un objeto nuevo, da la misma consulta híbrida, la misma cita y el mismo recurso publicado, y no cambia el índice. Sin índice, se rechaza sin crearlo.
- **Revisiones.** El ámbito de revisión es estable y la segunda llamada usa la caché. Un archivo cambiado se detecta y, al restaurarlo, el ámbito vuelve.
- **Mantenimiento.** 300 altas en un lote (0,1 s), repetición idempotente, rechazo con revisión obsoleta, publicación con todo oculto y visibilidad por lotes. Después, 4.096 altas más: 4.397 revisiones, ventana de 4.096 eventos, una operación suelta posterior y el estado se reabre válido.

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
- **Términos muy frecuentes.** Hasta el bloque 4, la búsqueda por palabras verificaba como máximo 200.000 candidatos. Ahora cuenta todas las coincidencias y solo comprueba el texto de las finalistas; véase [búsqueda con memoria acotada](F7_BUSQUEDA_MEMORIA_ACOTADA.md).

## Límites conocidos (etapas 2 y 3)

- **PDF indexado, cobertura parcial.** El arnés heredado `PdfFiguresHarness`, con Docling real, se corrió sobre una biblioteca legada y sobre una indexada: ingesta del PDF, citas por página, figuras, PNG, revocación y versión congelada dan lo mismo (16 comprobaciones comunes). En las dos se detiene en el mismo paso, que lee un `figures.json` que el flujo actual ya no deja en el fixture: es un desfase del arnés. Las fichas de producto, el catálogo de páginas, el reanclaje de páginas de origen y las vistas previas PDF sobre una biblioteca **indexada** solo están compilados y revisados. Por eso el servicio 5079 sigue **sin migrar**.
- **Importación de instantáneas indexada** sin prueba propia. El camino legado sigue cubierto por la regresión.
- **Fichas y catálogo de páginas** preparan como máximo 8 PDF por publicación o consulta, igual que antes.
- **Caché de verificación.** Se basa en tamaño y marcas de tiempo. Quien pueda escribir en la carpeta y restaurar esas marcas podría cambiar un archivo sin que la revisión lo note; la consulta y la cita siguen verificando bytes con su propio camino.
- **Publicación en segundo plano (entrega inicial).** El avance vivía en memoria. El corte de publicación durable descrito al final sustituye esa limitación para bibliotecas indexadas; requiere el binario nuevo y no se activa retroactivamente en un servicio sin actualizar.
- **Topes por archivo.** Aquí era 1 MiB por documento; el [bloque 3](F7_CARGA_GRAN_VOLUMEN.md) lo amplía en las bibliotecas indexadas.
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

## Regresión heredada (etapa 3)

Copia aislada con esta rama, `Run-FullRegression.ps1` con el Python de Docling. Quince suites: biblioteca, almacenamiento, historial de revisiones, federación, instantáneas, producto, revisión de producto, vista previa de PDF, estructura PDF en Web, presupuesto de ingesta, audiencias, exportación sellada, copia de seguridad, contexto híbrido y PDF.

- **Todas correctas**, con una omisión de entorno en `workspace-backup` (sin permiso para crear un *reparse point*).
- **Las 67 pruebas Node de interfaz, correctas.** Ninguna cubre `documents.js`; ese archivo solo pasó la comprobación de sintaxis y no se ha probado en un navegador.
- **`PdfFiguresHarness` con Docling real**, legado e indexado: ver «PDF indexado, cobertura parcial».
- **Pruebas propias:** 123 comprobaciones de corrección (sin las de escala).

## Conciliación con Main

La integración conserva `external-index/1` (32 documentos, solo estado nuevo) junto con el formato legado y `sqlite-index/1`. No cambia automáticamente el almacenamiento al arrancar: el alta indexada y `migrate-index` son acciones explícitas del operador. La migración también puede leer el índice externo existente y conserva sus identificadores de publicación y citas; al cambiar de formato elimina su referencia del manifiesto, sin borrar el archivo de origen.

Antes de migrar una biblioteca de trabajo, ensayar sobre una copia consistente y conservar aplicación, configuración y estado de origen completos. La vuelta atrás de este corte consiste en restaurar esa copia al mismo destino y con la aplicación compatible, sin borrar el índice nuevo. Si hubo escrituras posteriores a la migración, conservarlas y conciliarlas antes de volver: restaurar únicamente el puntero no garantiza preservar esos cambios. La poda de versiones SQLite reemplazadas puede hacer que una cita anterior deje de estar disponible; nunca debe sustituirse por una revisión distinta.

La entrega de origen reportó `PrepareCurrentPdfCardsAsync` fallido y `figure extraction failed` en el extractor aislado. Esta integración no declara ese diagnóstico resuelto ni certifica las fichas PDF de todas las bibliotecas indexadas. La regresión del flujo existente usa PDF sintético con Docling instalado, imagen y cita; los embeddings son sintéticos. No activa inferencia, modelos ni migración en el servicio vigente.

En la comprobación posterior al merge se reprodujo una publicación de 240 documentos que terminaba en `Done` pero informaba cero completados. El trabajo Web conserva ahora el total del manifiesto publicado antes de preparar las fichas visuales; los contadores de trabajo pendiente del Core mantienen su significado. Se verificó de nuevo desde Edge: 240 completados, cero pendientes, páginas de 200/40, filtro y consulta del último documento. También se sustituyó la búsqueda repetida en la lista de altas por un conjunto ordinal, conservando orden, duplicados excluidos y distinción de mayúsculas. Son controles sintéticos, no una validación de 50.000 documentos ni de inferencia real.

## Diagnóstico posterior de figuras parciales

Se reprodujo el fallo de la copia de ensayo autorizada usando su mismo Python fijado: la conversión nativa terminaba correctamente, pero algunos `PictureItem` carecían de bitmap decodificado y `figures.py` abortaba todo el documento. El worker previo era idéntico en Main y en la entrega SQLite. El fallo se produjo antes de serializar o llegar a la Web; no acredita un defecto del almacenamiento indexado. Una fixture propia con una máscara PDF reproduce el mismo rechazo sin utilizar el documento privado.

El worker conserva ahora los bitmaps válidos y registra esas ocurrencias como omisiones con página y región. Core valida el contrato opcional compatible y la preparación visual devuelve `Partial`; no se inventa una imagen para la región ausente. Las guardas de conversión, dependencias, procedencia, imagen referenciada y los presupuestos existentes siguen vigentes. La receta propia es [Figuras disponibles y cobertura parcial](../tests/Rag.Pdf.Figures.Tests/README.md).

La copia autorizada dio seis bitmaps y 23 omisiones en tres páginas en el worker y pasó el contrato Core. Antes del recorrido Web adicional esa ruta dejó de existir; por ello no se acredita la consulta de ese documento en Edge. La fixture propia sí pasó Documentos → publicar → Preguntar con bitmap renderizado, cita, página, estado parcial y revocación. El diagnóstico no asegura decodificar todas las ilustraciones de un PDF ni acepta F7-H6, y no migra la biblioteca de trabajo.

## Publicación durable desde Documentos

[Contrato, reanudación y límites](F7_PUBLICACION_DURABLE.md): el trabajo indexado conserva lote, opción original, perfil/espacio, generación y fases dentro del estado atómico. Sello, concesión inicial y comprobante se guardan juntos; una revocación posterior no se reaplica al reanudar. Documentos muestra reanudación/cancelación explícitas, sin lanzar trabajo al consultar su avance. Los estados legados conservan el flujo síncrono y no se migran.

La validación focalizada usa estado sintético local, procesos independientes, barreras de interrupción y Edge, además del middleware Windows/Bearer. No es validación empresarial, benchmark de 50.000 documentos, inferencia real ni aceptación F2/F6/F7. Este incremento es código/pruebas; no modifica el servicio 5079 ni el instalador. La receta es [Durabilidad de publicación](../tests/Rag.Publish.Durable.Tests/README.md).


## Medición operativa sintética y contención de acceso (4 de diciembre)

Base `0b52694`, único checkout, biblioteca SQLite nueva y aislada en Zephyrus,
16 procesadores lógicos y unos 16 GB físicos. Cada archivo tiene texto UTF-8
propio y distinto, aproximadamente 112 bytes; el índice confirmó 5.000 versiones
con 5.000 fragmentos. El proveedor es hashing de términos en memoria, fijo en
1.024 dimensiones. No hay modelo, generación, descarga, base empresarial ni
servicio externo en esta medida; sus tiempos no acreditan embeddings reales ni
calidad semántica.

Se reutilizaron los handlers de producto de Documentos y Preguntar en un host
de ensayo reducido, solo loopback, con perfil y estado propios. No es un ensayo
de autenticación productiva: la suite de publicación durable verifica Windows/
Bearer por separado. La medición usa vista previa, publicación en segundo plano,
lecturas simultáneas de la publicación anterior, páginas de 200, filtro por ruta,
pregunta sobre el último documento y apertura literal de su cita.

| Publicados | Nuevos en la etapa | Publicación por API, s | Preguntar caliente p50/p95, ms | Estado e índice, MiB lógicos |
| --- | --- | --- | --- | --- |
| 500 | 500 | 21,2 | 140 / 195 | 12,0 |
| 1.000 | 500 | 25,6, incluida interrupción/reanudación | 227 / 285 | 19,7 |
| 5.000 | 4.000 | 193,3 | 990 / 1.086 | 81,9 |

Las latencias son diez solicitudes calientes por etapa, percentiles empíricos
por rango más próximo; con diez muestras p95 es el máximo observado. No son un
SLA ni se mezclan con solicitudes frías, consulta concurrente, listado o cita.
A 5.000, la primera página, última página y filtro midieron respectivamente
3,28/3,29/3,40 s (una muestra cada uno); abrir la cita midió 103 ms. El cambio
protegido de sello midió 47/172/266 ms en las tres etapas; no incluye extracción,
vectorización, calentamiento del índice o confirmación posterior. El tiempo de
publicación completo incluye registro, sincronización, sello, confirmación y
sondeo. No se midió CPU por fase ni preparación de ilustraciones en esta carga
de textos.

Durante la ampliación de 1.000 a 5.000 se observaron 28 preguntas sobre la
publicación anterior: p50 1.399 ms, p95 2.308 ms, todas con evidencia del documento
anterior esperado. En la ampliación de 500 a 1.000 se interrumpió un hijo en una
barrera del proveedor, después de persistir parte del índice. Un proceso fresco
observó el mismo trabajo interrumpido; la reanudación explícita mantuvo ID y
opción y reutilizó los vectores ya conservados. No se sustituyó la recuperación
por un cierre de HTTP ni se editaron manifiestos.

El primer defecto reproducido fue HTTP 409 al preguntar mientras se registraba
un lote: el bloqueo exclusivo `access.lock` hacía fallar inmediatamente al
lector. La corrección espera como máximo cinco segundos, solo ante errores de
compartición/bloqueo del SO, sobre el mismo protocolo FileShare; permite cancelar
la consulta y comprueba el estado/ACL después de adquirirlo. Los bloqueos de
productor y sincronización conservan su rechazo inmediato. No hay cambio de
formato, migración ni ampliación de permisos. La regresión reproducible está en
[pruebas de acceso](../tests/Rag.Library.Access.Tests/README.md).

**Corte seguro, no aceptación de 50.000.** Antes de empezar se fijó un umbral de
2,5 GiB de memoria privada, 2 GiB físicos libres y un presupuesto temporal de
45 minutos para la corrida corregida. El monitor muestrea cada diez segundos:
son guardas de cancelación, no límites duros de asignación. Al preparar 10.000
observó 3,39 GiB privados, 2,13 GiB residentes y 3,39 GiB libres. Solicitó cancelar
el trabajo por el API, recibió confirmación y cerró su host. No hubo OOM ni
rechazo de capacidad de SQLite; tampoco se completaron 10.000, 25.000, 50.000 o
el control de exceso de 50.001. No se ha demostrado la causa de esa asignación
ni que toda ella sea memoria retenida: falta perfilarla antes de ampliar el
ensayo, sin subir las guardas para forzar un resultado.

Un lector fresco confirmó después 5.000 documentos accesibles y la misma
publicación/índice completos, con el intento nuevo cancelado. Edge real
158.0.4370.45, perfil propio 1440×1000, pasó seis controles de recuperación:
lista de 200 entre 5.000, filtro del último, Preguntar y cita literal. Las
capturas muestran el contenido ficticio y el estado real; no es prueba móvil
ni una validación de ilustraciones en 50.000 PDF.

La evidencia local y las fuentes del arnés están en
`artifacts/library-scale-20261204`: `run1`/`run2` preservan el rechazo anterior,
`run3` guarda metodología, fases, tamaños, muestras, cancelación y cierre;
`post-cancel-inspection.json` y `post-cancel-edge` comprueban la conservación.
El recibo local incluye los comandos de repetición y hashes. Se verificaron
10 controles de acceso, 157 del índice y 75 de publicación durable. No se cambió
5079, biblioteca de trabajo, modelos/GPU, red o instalador. F7-H6 sigue parcial;
el entorno PASOE y la aceptación F2 no forman parte de esta medición.

### Perfil de memoria: lectura del estado (4 de diciembre, segundo corte)

Se repitió el camino Web de publicación con el mismo corpus propio de textos
distintos (~112 bytes, un fragmento por documento) y embeddings deterministas
de 1.024 dimensiones. El trabajador de publicación y ese proveedor están dentro
del PID Web; no hubo trabajador Python para estos TXT. El controlador Node se
midió aparte (máximo 78 MiB aproximadamente). Se registraron memoria privada,
residente, heap/fragmentación GC, asignaciones y fases de registro, sincronización
y sello. No se cambió el GC, el formato, el presupuesto ni los permisos.

El primer coste comprobado fue cargar el JSON escapado completo como UTF-16
antes de deserializar su envoltura. En el mismo estado congelado de 5.000
documentos (14.652.088 bytes), una lectura pasó de **151.591.405 a 92.839.283
bytes asignados: 38,8 % menos**. Ahora se deserializa desde el flujo UTF-8,
conservando checksum, validación completa, límite, bloqueos y compatibilidad con
BOM anteriores. La escritura atómica no cambia; no hay caché de estado/ACL.
La regresión reproducible está en
[memoria del estado](../tests/Rag.Workspace.Memory.Tests/README.md).

| Medida | Antes | Después |
| --- | --- | --- |
| Publicación incremental 1.000 → 5.000 | 198,9 s | 187,7 s |
| Preguntar a 5.000, p50/p95, n=10 | 1.102 / 1.271 ms | 914 / 1.050 ms |
| Pico privado observado, incluyendo fases | 1,90 GiB | 2,10 GiB |

Son dos corridas, no un SLA ni una prueba estadística de velocidad. Durante la
corrida diagnóstica anterior hubo además sondas breves de asignaciones en otro
proceso; la comparación estricta de asignaciones usa el mismo estado congelado.
Los percentiles son empíricos por rango más cercano. La reducción de asignaciones
**no demuestra una reducción del pico privado** ni resuelve toda la retención.
El GC forzado se usó solo en sondas diagnósticas posteriores, nunca para hacer
pasar la publicación o ampliar sus guardas.

El intento de 10.000, desde un proceso fresco sobre los 5.000 sintéticos ya
publicados, volvió a activar la guarda: **2,53 GiB privados**, 1,68 GiB residentes
y 3.503 MiB físicos libres. Todavía no había generado embeddings nuevos (cero
documentos/cero bytes asignados por el fixture documental). El crecimiento
ocurrió entre registro/preparación de sincronización y las lecturas del manifiesto;
no acredita un límite de SQLite. La atribución de objetos retenidos y el coste
restante de cargar/validar manifiestos completos siguen pendientes. No se
comparan esos 2,53 GiB con la corrida anterior de 10.000 como mejora controlada:
esta continuación comenzó con un proceso nuevo.

Se solicitó cancelar por el API (HTTP200, 781 ms) y se cerró el host propio.
Un lector fresco verificó 5.000 versiones/fragmentos accesibles y el digest de
la publicación anterior. Edge real comprobó Documentos, filtro del último,
Preguntar y cita literal después del reinicio. **Siguen acreditados 5.000;
10.000 y 50.000 no están acreditados.** El techo técnico de 50.000 no es una
garantía de recursos en este equipo. No se intentaron 25.000/50.000 ni exceso
de cuota. Evidencia local: `artifacts/library-memory-20261204`, con mediciones,
rojo/verde, cancelación, capturas y comandos. 5079 y la biblioteca real permanecen
intactos; este corte no se desplegó.

Pasaron 18 controles de memoria/compatibilidad, 157 de índice/paridad, 75 de
publicación durable y 10 de acceso. Edge pasó 6 controles sobre los 5.000
conservados y 14 sobre PDF, imagen/cita, recuperación y revocación. Se actualizó
el selector de esa regresión para abrir la cita propia de la ficha, en lugar
de buscarla entre los pasajes de otra página. No cambió la UI de producto.

### Manifiesto acotado y publicación de 10.000 (4 de diciembre, tercer corte)

El perfil separó lectura, checksum, serialización, validación y reemplazo. En
el arranque frío, deserializar el payload UTF-16 alquilaba otro buffer de
transcodificación de hasta tres bytes por carácter. Ahora el checksum y el
parser consumen los mismos bytes UTF-8. La escritura conserva una instantánea
inmutable UTF-8 en bloques de 64 KiB y escapa la envoltura por ventanas de
8 KiB, en lugar de construir simultáneamente payload, envoltura y buffers
completos. Conserva exactamente el formato anterior, límite de 128 MiB,
checksum, validación, flush, reemplazo atómico y diagnóstico de fallo. No hay
caché de ACL ni migración. Las pruebas comparan los bytes con el serializador
anterior, incluidos Unicode, límites de bloque, BOM y fallo/reintento real.

En una sonda detenida inmediatamente antes del reemplazo, sobre el mismo
estado sintético pendiente, la memoria privada pasó de 918.712.320 a
495.923.200 bytes y la residente de 518.639.616 a 423.903.232. La asignación
fría de guardado pasó de 90.506.920 a 46.032.352 bytes. Estas asignaciones no
son working set. Los dumps no dieron una raíz retenida concluyente para los
buffers; se acredita el coste transitorio y su reducción, no una fuga.

Comparación del camino Web, mismo fixture propio de TXT (~112 bytes por
documento), un fragmento y embeddings deterministas de 1.024 dimensiones:

| Medida hasta 5.000 | Base b54c6f8 | Escritura por bloques |
| --- | --- | --- |
| Pico privado muestreado, incluidas fases | 1,976 GiB | 1,051 GiB |
| Pico residente registrado por Windows | 1,546 GiB | 0,982 GiB |
| Pico de compromiso registrado por Windows | 2,142 GiB | 1,097 GiB |
| Mínimo de memoria física libre del sistema | 4.052 MiB | 4.215 MiB |
| Publicación incremental 1.000 → 5.000 | 189,4 s | 188,7 s |

Se conservaron las guardas de 2,5 GiB privados, 2 GiB físicos libres y
45 minutos, con muestras cada diez segundos y en fases. Son guardas blandas;
el pico de compromiso de Windows se informa aparte del pico privado
muestreado. La memoria libre pertenece al sistema compartido, no al proceso.
Son corridas individuales, sin garantía de latencia ni calidad de embeddings.

El intento posterior encontró otro bloqueo concreto: registrar archivos
retenía `access.lock` durante todo el escaneo y la consulta de la publicación
anterior agotaba su espera. Ahora el escaneo conserva el bloqueo de productor
y adquiere el de acceso solo para confirmar el cambio; vuelve a comprobar
revisión, trabajo y generación de acceso. Las barreras deterministas prueban
consulta anterior, revocación durante escaneo, cancelación y otra biblioteca.

Tras reiniciar el host de prueba se **reanudó el mismo trabajo interrumpido**,
con su opción original, de 5.000 a **10.000 documentos**: 308,6 s desde la
reanudación hasta completarlo, pico privado muestreado 2,043 GiB, pico
residente de Windows 1,779 GiB y mínimo físico libre de 3.308 MiB. Un lector
fresco confirmó 10.000 versiones y fragmentos, sello/digest y cero pendientes.
La consulta anterior respondió durante la construcción. No es una medición
de carga fría de 10.000 ni un ensayo de inferencia real.

Edge 158.0.4370.45, perfil propio 1440×1000, pasó seis controles después de
reiniciar: Documentos, 200 de 10.000, filtro del último, Preguntar y cita
literal. La regresión independiente de PDF pasó 14 controles de figura,
página, recuperación y revocación. No acredita 10.000 PDF ilustrados ni móvil.
Las regresiones del estado, índice, publicación durable, migración, recuperación
portable y acceso se registran en el recibo local.

Evidencia y arneses locales: `artifacts/manifest-dominator-20261204`, con
`RECIBO.md`, `measurements.json`, fallos preservados, reanudación y capturas.
**10.000 están comprobados; 25.000, 50.000 y el exceso de 50.001 siguen sin
probarse. F7-H6 sigue parcial.** No se tocó 5079, datos reales, motores/GPU,
red ni instalador; el cambio solo se publica como código en Main.

### Crecimiento a 15.000 y corte en 20.000 (4 de diciembre, cuarto corte)

Se partió de Main `12f61d4` y de los 10.000 sintéticos del corte anterior, con
el mismo fixture TXT/vectorizador determinista. Antes de ampliar se copió y
verificó por SHA-256 todo su estado (10.014 archivos, 166.195.654 bytes). No se
copió ni abrió la biblioteca real. Los originales sintéticos ya publicados
permanecieron en su ruta; no se reescribieron referencias absolutas.

La publicación incremental **10.000 → 15.000 terminó en 467,7 s**. Se verificaron
15.000 versiones/fragmentos, paginación de 200, última página, filtro del último
documento, Preguntar y su cita literal. Estado al terminar: 252.763.052 bytes;
fuentes TXT: 1.698.890 bytes. Las diez preguntas calientes a 15.000 dieron
p50 **2.384 ms** y p95 **2.531 ms** (rango más cercano). Las 37 consultas a la
publicación anterior durante la construcción respondieron con evidencia:
p50 6.276 ms, p95 7.712 ms. Las páginas y el filtro tardaron unos 9,6 s: no es
un SLA ni una afirmación de buena latencia a esa escala.

| Medida | 15.000 completos | Intento posterior de 20.000 |
| --- | --- | --- |
| Pico privado muestreado, incluidas fases | 2,365 GiB | 2,742 GiB |
| Pico residente muestreado | 2,143 GiB | 2,108 GiB |
| Pico residente registrado por Windows | 2,505 GiB | 2,167 GiB |
| Pico de compromiso registrado por Windows | 2,774 GiB | 2,836 GiB |
| Mínimo de memoria física libre del sistema | 2.735 MiB | 2.532 MiB |

Se conservaron las guardas blandas: 2,5 GiB privados muestreados, 2 GiB físicos
libres, 45 minutos y muestra cada diez segundos, más una guarda de disco de
10 GiB libres. Los picos de Windows muestran subidas entre muestras: **no se
ha acreditado una cota dura de 2,5 GiB**, ni se confunden compromiso, memoria
privada, working set y bytes asignados. La memoria del sistema es compartida.
El controlador Node se midió aparte (máximo de unos 84 MiB en el primer tramo).

El primer intento de 20.000 se detuvo por HTTP 409 al consultar los 15.000
anteriores: agotó 5.005 ms esperando `access.lock`, antes de entrar en Sync.
El registro oculto y la preparación del trabajo excluían lectores aunque no
cambian contenido publicado ni permisos existentes. Dos controles rojos con un
handle real reproducen esa exclusión. Ahora ambas etapas conservan su lease de
productor y confirman dentro de la transacción de estado con guardas de
revisión, trabajo y acceso, sin tomar ese bloqueo de lectores. Los cambios de
publicación y permisos siguen protegidos. No se aumentó la espera ni se omitió
la validación. Revocación antes de confirmar, cancelación, alcance publicado
exacto, entrada nueva oculta y otra biblioteca tienen regresiones deterministas.

La revocación/restauración de ensayo invalidó correctamente la generación del
trabajo interrumpido: reanudarlo recibió 409 y quedó `Conflict`. Se creó un
**plan nuevo explícito**, sin reinterpretar el permiso anterior. Ese segundo
intento pasó registro/preparación sin el 409 de acceso, pero activó la guarda
de memoria al comenzar Sync, **antes de generar embeddings nuevos**: cero
documentos nuevos y cero bytes asignados por el vectorizador documental.
El heap informado entonces era 1.576.086.552 bytes, con 618.692.792 bytes de
fragmentación en la última información GC y 2.136.637.440 bytes comprometidos
por GC. El límite queda en la preparación/lectura/validación del manifiesto;
no se ha aislado una raíz retenida concluyente ni se atribuye al tamaño de los
vectores nuevos o a una falta de capacidad de SQLite.

La cancelación por el API respondió 200 y se cerró el host propio. Un lector
fresco confirmó la misma publicación/digest de **15.000** y el intento nuevo
`Cancelled`, con 15.000 completados y 5.000 restantes en el manifiesto pendiente.
Edge real comprobó después lista, filtro, Preguntar, cita, exclusión del
documento pendiente, revocación y denegación de enlace guardado. Los detalles,
capturas, fallos originales, mediciones y comandos están en
`artifacts/library-growth-20261204/RECIBO.md`. El recibo distingue las pruebas
del Core, las rutas API y Edge, así como un sondeo adicional que recibió 429
por concurrencia y no fue una exposición de contenido.

**15.000 están comprobados funcionalmente; 20.000 no se completaron y
25.000–50.000 no se intentaron. F7-H6 sigue parcial.** El siguiente trabajo es
aislar el coste restante del manifiesto antes de repetir escala con las mismas
guardas, sin ocultar las latencias medidas. No se tocó 5079, modelos/GPU,
biblioteca real, red, migración ni ZIP; no quedó un nuevo worktree.

### Retención: sonda pequeña con inferencia operativa (4 de diciembre)

Con 5079 y Ollama ya operativos se midieron primero 2.890 MiB físicos libres.
No se repitió 20k. La [sonda reproducible](../tests/Rag.Manifest.Retention.Tests/README.md)
crea 128 TXT propios, una publicación SQLite y otros 32 documentos, con
vectores deterministas de 1.024 dimensiones; no usa modelos, GPU ni HTTP. Se
detiene en el `BeforeStateReplace` ya existente de su propio almacén, durante
la primera escritura del preflight de `SyncDocumentLibraryCoreAsync` y antes
de generar embeddings nuevos. Captura solo su proceso, con guardas más
conservadoras, y luego cancela/reintenta sobre su estado sintético. Pasó ocho
controles de conservación de la publicación anterior, lector fresco, reintento,
reutilización y ACL; la versión pública también rechaza salidas existentes o
fuera de `artifacts` sin crearlas.

Las raíces del volcado después del GC diagnóstico muestran:

| Objeto | Referencia que lo conserva | Tamaño alcanzable en esta muestra |
| --- | --- | --- |
| `DocumentLibraryState` anterior | Cierre de `SyncDocumentLibraryCoreAsync`, referencia `registered` | 185.028 bytes |
| `DocumentLibraryState` de la transacción | `WorkspaceStore.Access` → `WorkspaceState` → diccionario | 185.028 bytes |
| `WorkspaceStore.StatePayload` | `WorkspaceStore.Save` y sus dos bloques de 64 KiB | 131.640 bytes, con 129.176 bytes UTF-8 de contenido |

Son tamaños transitivamente alcanzables; no sumarlos como gráficas disjuntas.
Varias rutas a un mismo objeto no significan varias copias adicionales. Las
direcciones y las pilas completas quedan solo en el recibo local. La ruta de
código es lectura de `registered`, segunda lectura dentro de `_store.Update`,
comparación de ambas serializaciones completas y validación/guardado del
estado. La barrera ocurre **después** de la comparación y puede omitir sus
asignaciones transitorias.

A la barrera se registraron 117.805.056 bytes privados, 160.821.248 residentes,
18.159.232 de heap informado y 89.751.552 comprometidos en la información del
último GC, frente a 368.966.824 bytes asignados acumulados. Después del GC
diagnóstico: 119.607.296 privados y 18.163.664 de heap informado. La captura
también toca páginas: el aumento de residente no demuestra una regresión.
Un total de `dumpheap -stat`, las raíces de SOS, el último GC y la memoria
privada describen cosas distintas. No se usa GC forzado como optimización.

**Queda demostrada retención en esa ruta del Core, pero no el objeto dominante
del pico de 2,74 GiB en 20k.** Esta muestra no reproduce la densidad de
mantenimiento, historial y diario de publicación de la corrida grande. No se
hizo una corrección de producto ni otro intento al límite. El siguiente perfil
debe distinguir deserialización/validación, las dos serializaciones de la
comparación y el guardado, sobre un fixture con ese contrato, cuando haya
margen de RAM; no ampliar guardas ni descartar ACL para conseguir una cifra.

Evidencia local: `artifacts/manifest-retention-20261204/RECIBO.md`, con fuentes,
hashes, volcados locales, raíces y cierre de los hijos propios. Se conserva un
solo Main; no se reinició/modificó 5079 u Ollama. **Siguen verificados 15k con
fixture; no 20k ni 50k.**

### Observación por fases, sin GC inducido (5 de diciembre)

La [sonda nueva](../tests/Rag.Manifest.Phases.Tests/README.md) parte de Main
`a 44f 6b 7`. Usa el plan y el trabajo de publicación de `LocalWorkbench`, SQLite
y un vectorizador determinista en memoria de 1.024 dimensiones. No usa HTTP,
modelos, GPU, documentos del usuario ni otro worktree. Los observadores son
internos, por instancia y desactivados por defecto: no persisten datos ni alteran
el formato, la igualdad exacta de las dos serializaciones, las guardas o ACL.

El fixture publica 128 TXT propios tres veces, con cambios en 32 entre versiones:
128 documentos de mantenimiento,129 eventos y dos pruebas históricas de
publicación. Antes de medir añade 32 y cambia 16; la primera transacción tiene
160 documentos administrados,161 eventos, diario `Running` y 449.444 bytes de
estado. Es más denso que la sonda anterior, pero no reproduce toda la densidad
o distribución del ensayo de 20k ni demuestra su escala.

Se registran comienzo y fin de lectura de envoltura, conversión/checksum,
deserialización, validación, cada comparación completa y snapshot/escritura.
La primera ventana cancela al productor después del flush y antes de reemplazar
el estado. La segunda registra un reemplazo exitoso del preflight de un nuevo
trabajo explícito. No son medidas antes/después de una optimización. Las dos
ventanas terminan antes de los embeddings documentales nuevos.

Asignación acumulada bruta de proceso en la transacción que compara bibliotecas
(KiB=1.024 bytes, primera ventana; incluye observación y actividad concurrente):

| Fase | KiB asignados | Observación |
| --- | ---: | --- |
| Lectura completa |2.451 | Agregado; contiene las cuatro subfases siguientes, no sumarlas otra vez. |
| Envoltura |674 | Deserialización de la envoltura. |
| Bytes/checksum |343 | Bytes UTF-8 y comprobación. |
| Deserialización del estado |565 | Grafo del estado. |
| Validación al leer |834 | Validación completa conservada. |
| Comparación actual |616 | Primera serialización completa. |
| Comparación registrada |618 | Segunda serialización completa. |
| Validación antes de guardar |831 | No se omite ni se reutiliza una validación anterior. |
| Snapshot UTF-8 |392 | Preparación del payload sellado. |
| Envoltura y flush |1.434 | Escritura del temporal, antes del reemplazo. |

En esa transacción los privados oscilan entre 88,77 y 89,38 MiB; en la del
reintento entre 82,51 y 85,30 MiB. El reemplazo se observa por separado, pero su
asignación a esta escala se confunde con el coste de la sonda. La lectura
agregada del reintento asigna 2.440 KiB, cada comparación 614–615 KiB y la
envoltura/flush 1.425 KiB. Estos totales describen
asignaciones, **no tamaños de objetos retenidos ni dominio del pico privado**.
No hay una fase que en esta muestra explique un salto privado comparable al de 20k.
Por ello no se cambia el algoritmo de persistencia ni se declara una mejora.

Máximos de los puntos observados en las ventanas y el cierre del proceso padre:
96.116.736 bytes privados,158.920.704 residentes,53.740.688 de heap estimado sin
colección forzada y 70.574.080 de compromiso informado por el último GC; mínimo
físico libre 4.944 MiB. No son un máximo continuo de toda la ejecución ni incluyen
el consumo de los lectores hijos. La observación asignó 1.320.336 bytes en total;
se registra por separado y sus tiempos/costes están incluidos. No sumar fases
agregadas con subfases ni interpretar tiempo instrumentado como latencia sin
instrumentar. Hubo colecciones naturales; no se forzó GC ni se tomaron volcados.

Guardas blandas: iniciar con 2.816 MiB libres, detener con menos de 2.304 MiB,
privados propios superiores a 384 MiB o cinco minutos, revisión cada 500 ms.
No se activaron. No se modificó otro proceso para obtener margen.

Pasaron 27 controles del arnés,37 de persistencia y 75 de publicación durable.
Se conserva la publicación previa durante la construcción, se cancela al
productor, se reintenta sin duplicar ni volver a vectorizar lo intacto y se
comprueban citas/ACL con dos lectores en procesos independientes. Estos lectores
terminan sin cambiar los bytes del estado. La primera prueba del arnés había
intentado abrir una cita cuyo archivo acababa de cambiar: el producto la rechazó
correctamente; se corrigió la expectativa y se conservó ese negativo.

La entrada ejercitada es el plan/trabajo de producto en memoria y sus APIs Core;
**no se ejecutó Edge, HTTP ni un reinicio de host Web en este corte**. No hay
cambios de UI o despliegue. El recibo local y los JSON por fase están en
`artifacts/manifest-phases-20261205/RECIBO.md`; no se publican estados ni medidas
con rutas locales en Main. El bloqueo restante es una muestra que demuestre
retención dominante con margen operativo, no la falta de instrumentación.
**Siguen 15k verificados;20k/50k pendientes y F7-H6 parcial.**

### Ventana completa y observación acotada (5 de diciembre)

Sobre Main `af525d7`, se amplía sólo el arnés, no el algoritmo del producto.
La sonda anterior arrancaba en BeforeSync y observaba un WorkspaceStore; la Web
tiene otro en LocalWorkbench. El modo `--full-window` observa ambos desde el
plan hasta la entrada del primer lote documental nuevo. Distingue solicitud,
trabajador y el sondeo del arnés a 20 ms, que no reproduce la frecuencia de la UI.
Los eventos se escriben por streaming con buffer 64 KiB y máximo 50.000 eventos,
sin retener la lista de muestras en el heap observado. No se fuerza GC.

Dos muestras del mismo código/protocolo: tres publicaciones iniciales, dos pruebas
históricas, vectorizador determinista de 1.024 dimensiones; después se añade un
cuarto y cambia un octavo. La primera ventana cancela al productor antes del
reemplazo. El reintento explícito se mide hasta el primer embedding nuevo y luego
se completa para verificar el estado. No son un antes/después de una optimización.

| Muestra | Estado inicial / BeforeSync (bytes) | Mantenimiento antes de Sync | Pico privado ventana cancelada / reintento (MiB) |
| --- | ---: | --- | ---: |
| 128→160 | 389.579 / 449.438 | 160 documentos, 161 eventos; diario Running | 90,76 / 88,98 |
| 512→640 | 1.538.179 / 1.778.082 | 640 documentos, 641 eventos; diario Running | 214,45 / 262,27 |

En la muestra 512, ventanas de 5,739 s y 13,654 s, con 1.076.213.304 y
2.778.786.272 bytes **asignados acumulados de proceso**, respectivamente. Esos
2,59 GiB asignados no son el pico privado de 262,27 MiB ni el objeto retenido
de la corrida 20k. La lectura agregada del plan/solicitud asigna 100,82 MiB en
12 llamadas y la del trabajador 108,29 MiB en otras 12 en la primera ventana;
sus validaciones anidadas asignan 37,11 y 38,26 MiB (no sumarlas otra vez).
Las dos comparaciones completas asignan 2,38 MiB cada una. Snapshot y
envoltura/flush del trabajador asignan en total por fase 3,98 y 15,61 MiB en
tres llamadas. El sondeo del arnés registra sus propias lecturas aparte.

Estos datos demuestran trabajo acumulado y cobertura de la ventana que faltaba,
**no un dominador de objetos vivos ni la causa del pico 2,742 GiB de 20k**.
No se modifica validación, comparación, persistencia, formatos, caché o ACL.
Las muestras tienen el mismo tipo de estructuras mediante el flujo real, pero
no acreditan toda la distribución/densidad de historial del ensayo grande.

En 512, el máximo GC comprometido observado dentro del reintento fue
252.436.480 bytes; heap estimado 233.891.912 bytes; residente muestreado
331.091.968 bytes. Son magnitudes separadas. Mínimo físico libre observado
en ambas ventanas: 4.306 MiB. La observación asignó 18.522.848 bytes en la corrida;
sus costes y los del arnés siguen incluidos. Guardas originales: arranque
2.816 MiB libres, parar por menos de 2.304 MiB, privados >384 MiB o cinco minutos,
comprobación cada 500 ms. No se activaron; no se tocaron otros procesos para ganar RAM.

Pasaron 32 controles por muestra completa y 27 del modo anterior en 32→40.
Un lector hijo abre la cita previa durante BeforeSync y comprueba rechazo de
un segundo productor; otros hijos verifican cancelación y revocación al reiniciar.
Se conserva manifestación/ACL, sólo se vectoriza lo añadido/cambiado y una cita
de bytes modificados se rechaza. No se ejecutaron Edge/HTTP ni inferencia real.
Recibo local: `artifacts/manifest-full-window-20261205/RECIBO.md`; comandos y
contrato del analizador en la [sonda](../tests/Rag.Manifest.Phases.Tests/README.md).

Para retomar: preservar las guardas y el fixture descrito, usar el modo completo
para localizar una ventana repetible de retención, y sólo entonces capturar los
objetos/raíces con herramientas ya disponibles en una ventana operativa autorizada.
No elevar las cotas ni escalar por extrapolación de estas dos muestras.
**15k sigue siendo la escala verificada; 20k/50k y el dominador siguen pendientes.**
