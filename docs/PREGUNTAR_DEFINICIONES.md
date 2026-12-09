# Definiciones con síntesis revisada en Preguntar

La generación identifica una categoría y propone hasta cuatro detalles distintos de una entidad de un término, sin usar información externa ni sustituir datos transaccionales por documentos. Las afirmaciones se revisan por separado, con sus fuentes, entidades, condiciones y variantes. Se eliminan las repeticiones literales de la categoría antes de revisar los detalles. Una tanda inválida conserva la categoría ya verificada.

Para párrafos fuente de hasta 1.024 caracteres, la definición y sus detalles pueden usar la revisión estándar del párrafo original completo, dentro del presupuesto de la solicitud. No se pide al modelo copiar un extracto de un dato muy corto. Se conserva texto literal completo y la segunda revisión de soporte por afirmación; no se relajan los controles de extractos de 8–300 caracteres cuando se usa esa otra modalidad. Una comprobación independiente de la categoría no descarta los demás hechos que ya pasaron su propia revisión. No convierte una cobertura parcial en completa.

Con dos o más afirmaciones aprobadas, un pase generativo optativo redacta un párrafo como partes ordenadas, cada una vinculada a exactamente una afirmación. Otro pase revisa la equivalencia de cada parte contra su propio hecho y fuente, incluida la gramática del sujeto, negaciones y alcance. La aplicación exige todos los identificadores, sin duplicados, formato acotado, puntuación y ninguna cantidad nueva. No valida una frase compuesta como si fuera una sola afirmación. Los textos de las afirmaciones y citas originales permanecen intactos.

Si la redacción o revisión no es válida, conserva el resultado factual verificado y su presentación anterior. El verificador de identidad del modelo y la cancelación no se omiten. La revisión semántica es un juicio adicional del modelo, no una prueba lógica de equivalencia. La autorización se vuelve a comprobar por el flujo existente al devolver evidencia e historial.

La pregunta no establece que un nombre nuevo sea el de otra entidad recuperada. Los identificadores opacos en mayúsculas (con cifras o sin vocales, al menos cinco caracteres) requieren una aparición literal completa en los pasajes autorizados antes de sintetizar; se conservan los candidatos de recuperación sin convertirlos en respuesta. No es un resolvedor general de nombres. Una identidad o etiqueta distinta necesita respaldo de la fuente; esto no impide una traducción o paráfrasis fiel de un concepto común. Las consultas de listas, procedimientos, comparación, varias entidades y modo multi-evidencia conservan su flujo actual. No se reescribe el historial anterior.

No se añadió una segunda búsqueda ni un planificador de herramientas. Un dato que ya entró en el contexto pero fue descartado por selección o validación se corrige en esa etapa. La capacidad de búsqueda adicional debe evaluarse aparte cuando exista un fallo real de recuperación, sin activarla por la etiqueta parcial o para rellenar una cuota.

En el subconjunto PDF con un encabezado literal coincidente y varias viñetas, se conserva el bloque contiguo con su título, dentro del límite de sección existente. Se enfoca cada bloque del mismo título y se conservan los demás pasajes ya seleccionados, incluidas otras páginas, con sus identificadores propios. No se reconstruye una frase fuente combinando título y viñetas no contiguas. Si compiten títulos distintos o se trata de un procedimiento, se conserva la ruta general. La coincidencia del título exige límites de palabra; no es un resolvedor general de entidades ni un cambio de extracción.

La selección conserva la correspondencia entre pasaje, fragmento, página y versión. Los originales completos siguen disponibles con su autorización vigente; un pasaje enfocado no reescribe la página. Un candidato recuperado no se convierte automáticamente en soporte. Si el presupuesto excluye una página, ésta no figura como evidencia entregada al modelo ni puede citarse mediante un ID inventado; el estado del producto sigue siendo parcial. La huella de síntesis /38 distingue esta preparación nueva y no reinterpreta respuestas históricas.

El límite entre un bloque y la etiqueta que precede a otras viñetas no depende de que esa etiqueta empiece en mayúscula: puede estar en minúscula o comenzar con guion. Se conserva el límite anterior de etiquetas en mayúscula; una continuación en minúscula terminada en punto, interrogación o exclamación permanece en el bloque previo. Es una separación conservadora de líneas, no un clasificador semántico de encabezados: una continuación sin puntuación o que empieza en mayúscula antes de otra viñeta puede ser ambigua y no queda acreditada por este subconjunto. Se conserva el original para contrastar; resolver maquetación general requiere estructura de la fuente. La extracción nativa de control produjo bloques `other`, sin jerarquía de encabezados, y esa ausencia no se presenta como estructura confirmada.

## Comprobación reproducible

Si los detalles añadidos hacen que la revisión conjunta exceda el presupuesto UTF-8, se distingue ese motivo de un rechazo semántico o un veredicto malformado. Se exige una única revisión nueva de la categoría sola con el mismo presupuesto. Sólo si queda respaldada y pertinente se devuelve esa categoría, su cita y extracto intactos, como respuesta parcial aunque el revisor indique cobertura completa. Los detalles no revisados no se publican. Si la revisión falla, se abstiene; cancelaciones y errores de transporte conservan su comportamiento. No se aplica a preguntas que no sean definiciones ni a definiciones sin detalles añadidos.

El diagnóstico interno registra motivo, bytes, límite, número de afirmaciones y resultado de esa revisión; no contiene pregunta, texto, rutas ni respuesta del modelo y no se serializa en la API o el historial. El caso sintético usa una cita compartida de 1.020 caracteres: revisión de detalles de 4.241 bytes, revisión conjunta de 6.618 frente a un límite de 6.500, y categoría sola de 3.384. No modifica los límites del perfil.

Con el SDK ya instalado:

```powershell
dotnet build tests/Rag.Ask.Relevance.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll narrative NUEVA_CARPETA
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll entity OTRA_CARPETA
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll definition-budget NUEVA_EVIDENCIA_PRESUPUESTO
node tests/Rag.Ask.Relevance.Tests/definition-budget-edge.cjs NUEVA_EVIDENCIA_EDGE
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll pdf-context NUEVA_EVIDENCIA_PDF
node tests/Rag.Ask.Relevance.Tests/pdf-context-edge.cjs NUEVA_EVIDENCIA_PDF_EDGE
```

El control PDF reproduce la pérdida del encabezado y de una segunda página que ya se había recuperado. Cubre bloques repetidos, títulos competidores, comparación/procedimiento, citas/versiones, presupuesto, omisiones, cancelación y acceso revocado. Su recorrido Edge usa una extracción PDF y generación simuladas explícitas, con fuentes propias; comprueba Preguntar, apertura de ambas citas, móvil emulado e historial revocado. No acredita Docling, calidad del modelo real ni una causa concreta en una guía de usuario.

## Contraste nativo optativo

El generador propio sin dependencias emite dos PDFs de texto con dos páginas, etiquetas vecinas en minúscula/guion y una continuación legítima. Incluye un oráculo de contenido/posición y SHA-256 independiente del extractor. Requiere Docling instalado en sus versiones fijadas, Ollama ya disponible y el modelo del perfil efectivo instalado. No descarga modelos ni gestiona servicios; las peticiones normales pueden cargar el modelo configurado.

```powershell
python tests/Rag.Ask.Relevance.Tests/native-pdf-fixture.py NUEVOS_PDFS
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll native-pdf NUEVO_ESTADO PERFIL_LOCAL_EFECTIVO NUEVOS_PDFS/lower/catalog.pdf PYTHON_DOCLING workers/docling_pdf/extract.py
node tests/Rag.Ask.Relevance.Tests/native-pdf-edge.cjs NUEVA_EVIDENCIA PERFIL_LOCAL_EFECTIVO NUEVOS_PDFS/dash/catalog.pdf PYTHON_DOCLING workers/docling_pdf/extract.py
```

El perfil efectivo puede ser el guardado en Administración y prevalecer sobre el archivo de arranque. No confundir esos dos valores. El ensayo conserva por separado extracción literal, solicitudes/respuestas locales, citas y respuesta final; el inspector `native-pdf-inspect STATE LIBRARY CAPTURED_REQUEST NEW_OUTPUT` relaciona pasajes de una solicitud con metadatos de recursos publicados sin exportar texto. La captura contiene datos locales y no debe incluirse en Git cuando use documentos del usuario. Los vectores del ensayo propio son deterministas: extracción/generación reales no acreditan calidad semántica de recuperación.

Una afirmación puede llegar al contexto y a la propuesta pero ser descartada por el revisor final. El resultado sigue siendo parcial y conserva los hechos aprobados; no se fuerza la aprobación para alcanzar un número de detalles. También puede conservar los enunciados revisados si la realización del párrafo no pasa sus controles. Estos resultados deben registrarse distintos de un fallo de extracción o de preparación del contexto.

El comando `definition-budget-edge.cjs` arranca y detiene su propio host loopback y Edge con un perfil temporal. Recorre Preguntar, la respuesta parcial, el original completo de la cita, el rechazo de la revisión y una consulta posterior en móvil emulado. Utiliza exclusivamente texto propio ficticio, vectores deterministas y respuestas de generación simuladas; no acredita generación con el motor real. Requiere Edge y Node con WebSocket.

Los controles cubren conservación de átomos/citas, partes incompletas, identificadores inválidos, cantidades nuevas, negación, rechazo semántico, truncamiento, presupuesto, cancelación y conservación de extractos literales. Las suites generales de relevancia y PDF siguen siendo necesarias.

El control optativo de dos fuentes ficticias usa el proveedor local ya configurado, sin iniciar ni descargar modelos:

```powershell
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll native-narrative-host NUEVO_ESTADO PERFIL_LOCAL PUERTO_LOOPBACK
node tests/Rag.Ask.Relevance.Tests/narrative-edge.cjs http://127.0.0.1:PUERTO_LOOPBACK NUEVA_EVIDENCIA
```

El host de pruebas usa únicamente archivos propios ficticios y vectores deterministas; no acredita calidad semántica de embeddings, acceso empresarial ni validación desde otro dispositivo. Requiere Edge y Node con WebSocket; detener sólo ese host al concluir. No usar los puertos reservados ni un estado de trabajo real.
