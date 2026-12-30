# Pasajes sin respuesta en Preguntar

Regresión sintética propia para el caso donde un recuperador devuelve vecinos o sólo
coincidencias con palabras como «de». No necesita modelos ni Internet. La biblioteca
Wikipedia del piloto no se redistribuye y no es requisito de estas pruebas.

```powershell
dotnet build tests/Rag.Ask.Relevance.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/ask-relevance-core
node --test tests/Rag.Ask.Relevance.Tests/view.test.cjs tests/Rag.F7.Product.Tests/product-ui.test.cjs
node tests/Rag.Ask.Relevance.Tests/edge.cjs artifacts/ask-relevance-edge
```

Usar destinos nuevos. Edge instalado y sockets loopback requieren la autorización
normal del entorno si están restringidos; una denegación no se elude. El arnés excluye
5078/5079/5197, usa un perfil de navegador propio y cierra sus procesos. Sus rutas
`/test/*` y audiencia fija sólo existen en el ejecutable sintético, no en Rag.Web.
No acredita login de producción, inferencia real ni un móvil físico.

## Política acotada

La comprobación se aplica a ProductSearch (Preguntar, `/api/ask` y su consumidor MCP),
después de la recuperación/autorización y sólo si no hay respuesta generada. Los modos
avanzados conservan sus resultados y diagnósticos originales. No se cambia el índice,
ranking, tokenizer, coseno, configuración de proveedor ni permisos.

Se usan `Terms` y `MatchedTerms` del recuperador, con identidad compuesta de resultado
y evidencia. Una lista explícita de palabras funcionales de español/inglés excluye
artículos, preposiciones comunes y relleno interrogativo como único vínculo. No excluye
negación, números, nombres cortos ni modifica tildes. No hay temas, nombres de artículo,
expresiones regulares sobre la pregunta, ratios ni umbrales de similitud.

- Sin coincidencia de contenido en recuperación léxica: no se presentan citas sin
  vínculo ni fichas/imágenes residuales. Se pide precisar términos y se dice que
  **esto no demuestra ausencia en toda la biblioteca**.
- Sin vínculo léxico en recuperación híbrida: podría haber un sinónimo válido. Los
  candidatos se conservan como `UnverifiedMatches`, en un desplegable cerrado por
  defecto, con acceso a sus citas y sin figuras automáticas. No se anuncian como
  evidencia para responder ni se decide que sean falsos sólo por su similitud.
- Con alguna coincidencia pero cobertura incompleta de palabras o candidatos sin
  vínculo: se conservan todos los candidatos y se rotulan como coincidencias parciales,
  sin respuesta completa. Una sola palabra de contenido basta para conservar un pasaje;
  no se exige que toda la pregunta aparezca en él. Cada cita conserva un indicador
  opcional `queryWordMatch`; sólo las que tienen vínculo pueden añadir figura automática.
  El indicador se guarda al guardar el turno y no sustituye controles de acceso.
- Una caída de proveedor conserva `InferenceUnavailable` y su mensaje, incluso sin
  pasajes. Se mantiene evidencia literal disponible y la recuperación vuelve a funcionar
  al restablecer el proveedor.
- Respuestas generadas validadas, fichas de página con cita verificada y recorridos
  seleccionados conservan su contrato. Sin traza suficiente, con palabras truncadas a
  16 o con citas enriquecidas sin correspondencia en la traza, se conserva el resultado:
  falta información para ocultarlo con esta política.

## Límites

Es una condición de presentación de evidencia léxica, **no** una prueba semántica ni
un detector de contradicciones. Un sinónimo recuperado sólo por vectores y sin respuesta
generada/cita de ficha validada queda sin vínculo léxico verificable: no se afirma
que sea falso ni inexistente, y sigue disponible para revisión en Preguntar y en la
recuperación avanzada. Se cubre que
una respuesta semántica ya validada no desaparezca por falta de coincidencia literal.
La lista de palabras funcionales es acotada; no se afirma cobertura de todos los idiomas.

Se comprueban dos bibliotecas independientes, palabras acentuadas y breves, resultados
parciales, pasajes contradictorios sin respuesta fabricada, caída de generación separada
del recuperador, identidades de resultado, permisos/revocación y reapertura de historial.
El navegador usa los assets y endpoints de Preguntar, con API de producto y cita literal,
recuperación tras fallo y móvil emulado. Las regresiones PDF y recorridos están en
`Rag.Ask.Pdf.Tests` y `Rag.Ask.Walkthrough.Tests`; Puntos usa sus pruebas existentes.

Las métricas del recibo de ejecución son conteos del conjunto observado. No estiman
precisión/recall general ni permiten llamar a un embedding constante «semántico».


## Soporte de entidad y presentación (2026-12-07)

Para presentar pasajes recuperados, Preguntar añade una preferencia explícita antes
de TopK, compartida por legado y SQLite: si la pregunta tiene un solo término de contenido
(mismo tokenizer, tildes y negación significativas), y hay soporte literal en la
ventana léxica autorizada, conserva esos candidatos en vez de vecinos que sólo
coinciden con artículos o son cercanos por vector. Conserva varios soportes dentro
de la ventana, no elige arbitrariamente el primero. No usa un umbral de coseno,
un nombre de producto o una expresión regular sobre la pregunta. Si no hay ese
soporte, mantiene los candidatos semánticos; tampoco restringe consultas de varios
términos. TopK/ventanas siguen siendo límites, no cobertura de toda la biblioteca.
La búsqueda avanzada no activa la preferencia. Una respuesta redactada lee hasta
seis pasajes dentro del mismo límite de texto y, desde el 29-12-2026, sin los que
hablan de otra cosa cuando alguno nombra lo preguntado (`InformativeRanking.Focus`):
con pasajes de otros productos delante, el modelo los mezclaba en la respuesta. Si
ningún pasaje lo nombra, conserva todos los candidatos autorizados. Las citas de una
respuesta sólo proceden de la selección literal y las revisiones vigentes, nunca de
una coincidencia nominal. El orden y el enfoque se prueban en `Rag.Query.Quality.Tests`.
La preferencia no demuestra suficiencia de una respuesta. Si el modelo se abstiene
o falla, la recuperación de respaldo puede usarla al presentar pasajes, sin fingir
generación.

Las vistas previas son extractos literales separados del texto fuente y pueden
centrarse en un párrafo, encabezado Markdown o rótulo nominal explícito. Se marcan
omisiones; la presentación une líneas blandas de PDF/Markdown conservando párrafos,
listas, títulos y bloques de código. No cambia la extracción, hashes, citas, texto
completo ni el contexto textual del documento seleccionado. En fuentes sin una
estructura acreditada no se promete aislar automáticamente todos los productos.
La cita completa sigue abriendo el pasaje original, incluidos sus saltos de línea.
Una ficha sin origen/cita no dibuja un panel vacío; fichas e imágenes verificadas
conservan su ruta y autorización.

Ollama conserva sus guardas de huella, modelo, fin, acciones, JSON y presupuesto.
Se añade un código de diagnóstico acotado, sin body/URL/credenciales. Preguntar
separa proveedor ausente, plazo, identidad de modelo, acceso y respuesta rechazada
con un respaldo rotulado, sin convertirlo en respuesta. Una abstención válida del
modelo conserva su mensaje y no se presenta como caída. No arranca modelos ni
servicios ni activa un proveedor externo.

```powershell
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll entity artifacts/ask-entity-core
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll entity-indexed artifacts/ask-entity-sqlite
node --test tests/Rag.Ask.Relevance.Tests/preview.test.cjs
node tests/Rag.Ask.Relevance.Tests/entity-edge.cjs artifacts/ask-entity-edge
```

El fixture Luminara es propio y ficticio; no contiene la guía del usuario. Usa
vectores constantes y síntesis/revisiones controladas, con fallos del protocolo
Ollama por HttpMessageHandler sin red. Eso acredita integración y render, no calidad
de un modelo real. `entity-baseline` permite reproducir el problema anterior con
binarios verificables de la base. Capturas, estados y recibos no entran a Main.

## Definiciones breves con evidencia

El subconjunto nuevo de síntesis reconoce preguntas `Qué es` / `What is` con un
único término de contenido y su identidad literal dentro de los pasajes autorizados
enviados al modelo. La selección inicial produce como máximo una afirmación de 200 caracteres sobre su
categoría, naturaleza o función. No mezcla ingredientes, cantidades, variantes o
avisos en una definición. Un aviso por sí solo no demuestra qué es una entidad.
El pasaje propuesto también debe contener esa identidad antes de las revisiones.
Sin ese vínculo se conserva la ruta semántica ordinaria; no se afirma ausencia
global ni se inventan alias. Las consultas compuestas y el modo multi-evidencia
conservan su contrato anterior. No se promete cubrir todos los idiomas o formas.

Se mantienen presupuesto, contexto, huellas, selección literal y ambas revisiones.
Las instrucciones tienen una huella nueva; los turnos anteriores no se regeneran
ni reinterpretan. Los detalles adicionales usan la etapa acotada descrita abajo,
con evidencia y validación propias; no se aplica el refinamiento genérico. Un borrador fuera del contrato se rechaza, sin truncarlo.

Control opcional con **generación real local ya instalada**, sin iniciar ni bajar
modelos. Requiere perfil Ollama explícito del operador y un destino nuevo:

```powershell
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll native-definitions artifacts/definition-native profiles/generation-local.json
```

Usa fuente ficticia propia: bebida, mecanismo y documento con sólo aviso.
Los vectores son constantes para aislar generación; no mide recuperación semántica
ni acredita una conexión empresarial. La promoción requiere además probar la Web y
recuperador/proveedor reales en estado aislado. Una respuesta no vacía no basta:
se comprueban categoría de la fuente, cita, ausencia de datos del producto contiguo
y abstención sin descripción.


## Definición y detalles respaldados

La definición breve conserva su selección/revisión inicial. Una segunda selección acotada puede aportar hasta tres detalles descriptivos distintos desde pasajes autorizados que nombran literalmente la entidad. Cada detalle pasa la revisión literal y el conjunto pasa grounding; si la definición inicial no supera grounding no se publican sólo los detalles. Sin detalles válidos se conserva la definición, sin rellenar una cuota. No se amplía el modo a preguntas múltiples, RUN o datos de negocio. No se modifican fuentes ni historial.

`native-definitions NUEVA_SALIDA PERFIL_LOCAL` contrasta una entidad propia de ensayo tres veces con el modelo local previamente autorizado (no lo arranca ni descarga), componentes/rasgos propios, entidad vecina y fuente sólo con aviso. Sus vectores deterministas aíslan generación; no prueban búsqueda semántica ni aceptación F2. La prueba de guía real se conserva sólo localmente, fuera de Git. El modo añade dos llamadas al modelo para selección/revisión de detalles y, si éstos desplazan la definición, una revalidación aislada adicional con los mismos controles de respaldo y pertinencia, bajo los mismos límites de perfil y cancelación. No acredita exhaustividad de cualquier catálogo o variantes ambiguas.

La selección de definición rechaza determinísticamente la construcción genérica «X es un producto [que…]» (y equivalentes genéricos documentados en inglés/español); no la transforma en una naturaleza específica a partir de ingredientes o avisos. Este filtro es conservador y no prueba entailment; el revisor original sigue sin cambios.
