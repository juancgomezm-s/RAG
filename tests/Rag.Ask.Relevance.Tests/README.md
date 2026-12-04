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
