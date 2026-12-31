# Preguntar: que la respuesta sea del producto preguntado

29-12-2026. Al preguntar por un producto de una guía, Preguntar mostraba o redactaba datos de otros. Había cuatro causas y ninguna era el modelo de vectores.

## Causas y cambios

**1. El orden contaba palabras, no su importancia.** En «para qué sirve el X», «sirve» valía lo mismo que el nombre. Ahora cada palabra pesa según cuántos pasajes la contienen (`InformativeRanking`, `informative-terms/1`), sin distinguir acentos. Los pasajes con casi todo el peso de la pregunta van primero. Si la pregunta trae un nombre que está en pocos pasajes y escrito como nombre, Preguntar solo usa los que lo contienen. La búsqueda avanzada ordena igual pero no oculta nada.

**2. Un pasaje mezclaba varias páginas.** Los `.md` se cortaban cada 2 KB. Ahora se cortan por título de primer o segundo nivel (`markdown-sections/1`). Una sección larga se parte por subtítulo, párrafo, línea o espacio. El texto sigue siendo el rango exacto de bytes. Los `.txt` no cambian.

**3. Buenas respuestas se perdían al revisarlas.** El revisor copia un extracto por afirmación; con cuatro o más se quedaba sin espacio y se descartaba toda la respuesta. Ahora revisa el pasaje entero si es corto o, si es largo, por partes que caben. También se rechazaba un precio como extracto por tener menos de 8 caracteres; ahora se cita con el texto que lo rodea y la segunda revisión lo juzga igual. El modelo recibe además los acentos tal cual, no como `\u00E9`. Un nombre suelto se le pregunta como «¿Qué es…?». A «para qué sirve» se le pide el efecto y no la composición, solo si el pasaje dice alguno: sin él, un modelo pequeño se lo inventa y los revisores no siempre lo ven.

**4. El modelo atribuía a un producto lo que dice la ficha de otro.** Al preguntar por dos productos se descarta toda afirmación que nombre uno que su pasaje no menciona. Si la respuesta da un precio y el pasaje citado trae varios, la aplicación añade una nota con todos. Ninguno de los dos controles depende del modelo.

El orden anterior se conserva cuando la petición no indica `TermRanking`.

## Medido con un modelo real

30-12-2026. Una guía de productos real, en una copia aislada, con el modelo que redacta (8.000 millones de parámetros, Q4) y el de vectores del equipo de pruebas.

| Preguntas | Antes | Después |
| --- | --- | --- |
| 55, con las que se hicieron los arreglos | 43 | 54 |
| 30 escritas después, de otras páginas | 25 | 28 a la primera; 29 tras corregir lo que enseñaron |

Se cuenta como bien una respuesta que dice el dato esperado, o ninguna si el documento no lo tiene. Son las preguntas de una sola guía: no garantiza lo mismo con otros documentos ni con otro modelo.

Lo que se corrigió, sin que dependa del modelo salvo donde se dice:

- **«No se menciona» ya no es una respuesta.** El modelo contestaba «no tiene efectos secundarios mencionados». Eso se lee como que no los tiene. Ahora es «sin respuesta», y junto a una afirmación buena no la estropea.
- **Una afirmación mala no se lleva a las demás.** Si cita dos pasajes, omite la condición o se corta a medias, se quita esa y se conserva el resto como respuesta parcial.
- **El revisor copia mal.** Si acepta una afirmación pero su extracto junta trozos o cambia una letra, se busca en el pasaje el texto real con esas palabras y todas sus cifras. Un precio se revisa junto al nombre del producto.
- **El revisor rechaza algo casi literal.** Decide la segunda revisión, que puede volver a rechazarlo. Nunca con una negación.
- **Un nombre inventado no recibe los datos del parecido.** Si solo existe Solvara, «Solvara Max Ultra cuesta…» no se dice.
- **Un tema que ningún documento nombra.** «Algo para la varicela» traía el producto más cercano por significado. Ahora el modelo explica primero la palabra, sin ver los pasajes, y después dice de cada pasaje, uno por uno, si habla de ella. Un sí solo cuenta con las palabras del pasaje que lo dicen. Si ninguno habla de ello, no se redacta y la pantalla dice que no lo encontró; si alguno sí, la respuesta lleva una nota.
- **La palabra de la calle y la del documento.** Se pregunta por «huesos» y la página dice «sistema óseo». Una lista corta y fija (`DocumentWordForms`) une esas parejas en español: huesos y óseo, corazón y cardiovascular, defensas e inmunológico, insomnio y sueño. Solo se usa si ningún documento dice la palabra preguntada. Sirve para encontrar la página y para reconocerla sin preguntar al modelo. Quien redacta recibe la pregunta con las palabras del documento; quien revisa y la pantalla, la original.
- **Si un producto hace algo que su ficha no dice.** «¿Solvara cura la varicela?» contestaba con lo que sí dice la ficha. En las preguntas de efecto («cura», «sirve para», «ayuda a», «baja») se comprueba antes si la ficha habla de ello. Si no, la pantalla dice «No encontré «varicela» en lo que los documentos dicen de Solvara».
- **El nombre que da la respuesta.** En «¿qué producto ayuda a…?» el nombre lo pone la respuesta. El extracto que lee el revisor llega hasta ese nombre; sin él rechazaba respuestas correctas.
- **Una ficha en dos páginas.** Si la página siguiente sigue con lo mismo y no tiene nombre ni precio propios, también se lee.
- **Dos productos en una pregunta.** Se leen las fichas de los dos aunque solo una lleve ® junto al nombre, y se pide una afirmación por producto: una que los mezcla solo puede citar a uno y se descartaba.
- **Un precio con la unidad de otra cosa.** Con «10 kcal por porción» y «$520 00» en la misma ficha, el modelo contestaba «$520 00 por porción». Si el documento no pone ese precio por porción, cápsula, sobre o día, la unidad se quita (`DocumentPrices`). Si la persona la pide («¿cuánto cuesta cada cápsula?»), la respuesta da el precio del producto y una nota dice que el documento no trae el de la unidad.
- **Un precio con la página equivocada.** El modelo daba bien el precio y a veces citaba otra página del mismo producto, que no lo trae; el revisor lo rechazaba y no había respuesta. Si una sola de las páginas leídas trae ese precio y nombra el producto, la cita pasa a esa página y la revisión la juzga con su texto. Si hay más de una, o ninguna nombra el producto, no se toca. La unidad ajena se quita también antes de revisar.
- **Seis frases de una misma página larga.** La última revisión manda cada frase con su página. Si la página era larga, no cabían y se descartaba una respuesta correcta sin llegar a revisarla: «¿Qué es Perlana Mate?» quedaba sin respuesta según lo que redactara el modelo ese día. Ahora cada frase va con las líneas de la página que la dicen, enteras. Si aun así no caben, se revisan por partes. Nada se publica sin esa revisión.
- **Respuestas cortas.** «¿Qué es…?» se contesta con una a tres frases (cuatro si es la definición con sus detalles), sin precios que no se pidieron. «Algo para…» da tres datos como mucho, o uno por ficha si hay más fichas, y sin precios si no se pidieron. Lo demás no se acorta: pedir brevedad en precios, ingredientes o «para qué sirve» hacía perder datos y respuestas (de 54 a 51 aciertos de 55). Una frase que no dice nada nuevo respecto a otra se quita.
- **Frases bien unidas.** Si al juntar los datos en un párrafo falta la coma o el enlace, se enseñan las frases por separado.
- **Una frase que resume varias líneas.** El modelo cita a veces varias líneas de una misma ficha. Antes se descartaba; ahora se revisa con ese trozo entero. Si mezcla dos fichas o cita una línea que no existe, se sigue descartando.
- **Una frase cortada no se enseña.** Al fundir varias frases, el modelo puede llegar al largo máximo a mitad de palabra. Entonces se conservan las originales.
- **Los centavos llevan punto.** «$520 00», como sale de muchos PDF, se muestra «$520.00». La cita queda como en el documento. La cifra nunca cambia.
- **Nombres técnicos.** Un rol o un campo que el documento escribe como código se muestra también tal cual, aunque el modelo lo traduzca.

### Rapidez

Cada pregunta usa dos modelos. Si Ollama solo mantiene uno cargado (`OLLAMA_MAX_LOADED_MODELS=1`), los cambia en cada pregunta y eso tarda más que responder. Si los dos caben en la tarjeta gráfica, conviene permitir dos.

### Cuánto texto cabe

`maxPromptUtf8Bytes` («Bytes de entrada máximos» en Mantenimientos › Inferencia) es el tamaño máximo de cada petición al modelo. Existe porque Ollama, si el texto no cabe en el contexto cargado, recorta el principio sin avisar, y ahí van las instrucciones. No conviene quitarlo, sino ajustarlo al contexto real: con 32.768 tokens cargados (`ollama ps`, columna CONTEXT), 32.768 bytes caben siempre, porque un token ocupa al menos un byte. Con 4.096 tokens hay que quedarse en 8.192 o menos.

## Al actualizar una biblioteca ya publicada

Documentos anuncia «Se vuelven a leer por páginas y secciones N documentos que no cambiaron». Hasta publicar ese cambio, la biblioteca sigue sirviendo los pasajes anteriores, ya con el orden nuevo.

Una versión anterior de la aplicación **no puede abrir** un estado publicado con el corte nuevo. Conserve un respaldo del estado antes de publicar; para volver atrás hay que restaurarlo.

## Límites

- Una pregunta con palabras que no están en el documento sigue dependiendo de la búsqueda por significado, y la comprobación previa la hace el modelo salvo en las parejas de la lista, que son solo del español y sobre todo del cuerpo y la salud. Si no reconoce el tema no responde, pero enseña el pasaje.
- Si varios productos sirven para lo preguntado, la respuesta puede nombrar solo algunos. Los demás están en los pasajes.
- Si una página trae dos precios seguidos sin decir de qué presentación es cada uno, el documento no permite saberlo: la respuesta puede repartirlos mal y por eso lleva la nota.
- La unidad de un precio se comprueba con porciones, cápsulas, sobres y días, en español e inglés. Otras («por caja», «por usuario») quedan a juicio del revisor. Si el documento escribe el precio y «1 cápsula» en la misma línea, se entiende que van juntos.
- Un modelo pequeño sigue redactando con errores de matiz. Las citas son la fuente.
- Bibliotecas con otra capacidad que la indexada estándar mantienen el corte anterior.

Pruebas: [`Rag.Query.Quality.Tests`](../tests/Rag.Query.Quality.Tests/README.md).
