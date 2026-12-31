# Calidad: banco de preguntas y revisión de documentos

En **Administración › Calidad**, solo para administradores. Responde a dos preguntas: si RAG contesta mejor o peor que antes, y qué documentos conviene mirar. Nada de lo que hace cambia los documentos ni las respuestas.

## Banco de preguntas

Preguntas cuya respuesta ya se conoce. Se escriben en la pantalla o se guardan desde **Preguntar**, con «Guardar en el banco de preguntas» debajo de la respuesta. Cada una dice qué se espera:

| Se espera | Cuándo sale bien |
| --- | --- |
| Uno o varios documentos | Sale o se cita al menos uno de ellos |
| Textos, uno por línea | Se dicen todos, con palabras o cifras enteras: «30 días» no vale para «130 días», y «20 g» es lo mismo que «20g». Con `\|` se separan las formas que también valen |
| Que no haya respuesta | RAG no responde |

Hay dos mediciones:

- **La búsqueda.** Mira si los pasajes encontrados son los esperados. No usa el modelo que redacta y tarda poco. No puede comprobar las preguntas sin respuesta: quedan «sin medir».
- **La respuesta completa.** Pregunta como lo haría una persona y mira qué dice y qué cita. Solo aparece si hay un modelo que redacte.

Al terminar, dice cuántas salen bien, cuáles mejoran o empeoran respecto a la medición anterior y qué cambió entre las dos: los documentos publicados, el modelo o la versión de RAG. Si algo de eso cambia después, avisa de que hay que volver a medir.

- Las preguntas del banco nunca salen a la web, aunque la búsqueda web esté activada.
- Las personas van primero. Si alguien pregunta durante una medición, la pregunta del banco se interrumpe y se repite después. Tras cinco interrupciones seguidas, termina, y la persona espera a que acabe esa.
- Una pregunta que el modelo no pudo atender queda «sin medir». Con tres seguidas la medición se detiene y se conserva la anterior.
- Si se cambia lo que se espera de una pregunta, sus resultados anteriores dejan de contar.

## Documentos por revisar

| Aviso | Qué encuentra |
| --- | --- |
| Cambios sin publicar | Archivos nuevos, cambiados o que ya no están en la carpeta |
| Vencidos o por vencer | El propio texto dice hasta cuándo vale («vigente hasta», «válido hasta», «próxima revisión», «caduca el») y la fecha ya pasó o llega en 30 días. Si hay varias, cuenta la última |
| Documentos casi iguales | Comparten al menos el 75 % del texto, o son el mismo archivo. Señala el modificado más tarde |
| Correcciones sin aplicar | Correcciones de la memoria del equipo que llevan 14 días o más esperando |
| Documentos sin texto | No se pudo leer nada de ellos y no aparecen en ninguna respuesta |

«Está bien así» quita el aviso. Vuelve si el documento cambia. El número de avisos sin mirar se ve en el menú, junto a Administración.

## Revisión semanal

Está desactivada hasta que se elige día y hora. Revisa los documentos y, si se marca, mide también la búsqueda. Si RAG estaba cerrado a esa hora, la hace al abrirse. No envía correos ni mensajes: el resultado se ve en la pantalla y en el menú.

## Dónde se guarda

En `quality.sqlite`, dentro del estado. Entra en el respaldo y en la comprobación de **Uso y mantenimiento**. Guarda las preguntas, lo que se espera, los resultados y los avisos; no guarda el texto de las respuestas ni el de los documentos. Conserva 60 mediciones de cada tipo y admite 500 preguntas. Una versión anterior de RAG no usa ese archivo y abre el resto igual.

Las rutas son `/api/quality`, `/api/quality/status`, `/api/quality/start`, `/api/quality/cancel`, `/api/quality/questions/save`, `/api/quality/questions/delete`, `/api/quality/findings/accept` y `/api/quality/schedule`.

## Límites

- El acierto se decide por documentos y palabras. No juzga si una respuesta está bien redactada ni si añade algo de más.
- La fecha de vigencia solo se reconoce si está escrita junto a una de esas expresiones, en español o en inglés. Un pago o una factura con vencimiento no cuentan.
- El parecido se estima con una muestra de cada texto. Los de menos de unas 45 palabras solo se comparan por archivo idéntico.
- Un documento escaneado que se leyó mal, pero no quedó vacío, no se detecta.
- La medición y la revisión no se hacen a la vez.

## Comprobado

Con documentos, modelo y vectores ficticios: las reglas, el servidor con sus permisos, las carreras entre personas y mediciones, y el recorrido en Edge en escritorio y teléfono. Comparar 20.000 textos sintéticos tardó menos de medio segundo. Con un modelo real no se ha medido todavía. Las órdenes están en [las pruebas](../tests/Rag.Quality.Tests/README.md).
