# Preguntar: que la respuesta sea del producto preguntado

29-12-2026. Al preguntar por un producto de una guía, Preguntar mostraba o redactaba datos de otros. Había cuatro causas y ninguna era el modelo de vectores.

## Causas y cambios

**1. El orden contaba palabras, no su importancia.** En «para qué sirve el X», «sirve» valía lo mismo que el nombre. Ahora cada palabra pesa según cuántos pasajes la contienen (`InformativeRanking`, `informative-terms/1`), sin distinguir acentos. Los pasajes con casi todo el peso de la pregunta van primero. Si la pregunta trae un nombre que está en pocos pasajes y escrito como nombre, Preguntar solo usa los que lo contienen. La búsqueda avanzada ordena igual pero no oculta nada.

**2. Un pasaje mezclaba varias páginas.** Los `.md` se cortaban cada 2 KB. Ahora se cortan por título de primer o segundo nivel (`markdown-sections/1`). Una sección larga se parte por subtítulo, párrafo, línea o espacio. El texto sigue siendo el rango exacto de bytes. Los `.txt` no cambian.

**3. Buenas respuestas se perdían al revisarlas.** El revisor copia un extracto por afirmación; con cuatro o más se quedaba sin espacio y se descartaba toda la respuesta. Ahora revisa el pasaje entero si es corto o, si es largo, por partes que caben. También se rechazaba un precio como extracto por tener menos de 8 caracteres; ahora se cita con el texto que lo rodea y la segunda revisión lo juzga igual. El modelo recibe además los acentos tal cual, no como `\u00E9`. Un nombre suelto se le pregunta como «¿Qué es…?». A «para qué sirve» se le pide el efecto y no la composición, solo si el pasaje dice alguno: sin él, un modelo pequeño se lo inventa y los revisores no siempre lo ven.

**4. El modelo atribuía a un producto lo que dice la ficha de otro.** Al preguntar por dos productos se descarta toda afirmación que nombre uno que su pasaje no menciona. Si la respuesta da un precio y el pasaje citado trae varios, la aplicación añade una nota con todos. Ninguno de los dos controles depende del modelo.

El orden anterior se conserva cuando la petición no indica `TermRanking`.

## Al actualizar una biblioteca ya publicada

Documentos anuncia «Se vuelven a leer por páginas y secciones N documentos que no cambiaron». Hasta publicar ese cambio, la biblioteca sigue sirviendo los pasajes anteriores, ya con el orden nuevo.

Una versión anterior de la aplicación **no puede abrir** un estado publicado con el corte nuevo. Conserve un respaldo del estado antes de publicar; para volver atrás hay que restaurarlo.

## Límites

- Una pregunta con palabras que no están en el documento sigue dependiendo de la búsqueda por significado.
- Si una página trae dos precios seguidos sin decir de qué presentación es cada uno, el documento no permite saberlo: la respuesta puede repartirlos mal y por eso lleva la nota.
- Un modelo pequeño sigue redactando con errores de matiz. Las citas son la fuente.
- Bibliotecas con otra capacidad que la indexada estándar mantienen el corte anterior.

Pruebas: [`Rag.Query.Quality.Tests`](../tests/Rag.Query.Quality.Tests/README.md).
