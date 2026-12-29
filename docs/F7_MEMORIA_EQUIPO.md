# Memoria del equipo (bloque 5)

Lo que personas y agentes van aprendiendo de un proyecto, en un solo sitio: hallazgos, tareas, decisiones y correcciones a documentos, con sus evidencias. Se usa desde la pantalla «Memoria del equipo» y desde un cliente MCP como Claude Code o Codex. Es una información distinta de los documentos: acompaña a las respuestas en un apartado propio, sin cambiar su redacción ni sus citas.

## Qué se guarda

| Dato | Contenido |
| --- | --- |
| Tipo y estado | Hallazgo (vigente, descartado), tarea (pendiente, en curso, hecha, descartada), decisión (vigente, reemplazada) o corrección (pendiente, aplicada, descartada) |
| Certeza | Solo en hallazgos: hipótesis, si no se dice otra cosa, o comprobada |
| Alcance | Proyecto, tema, componente o archivo |
| Texto | Título de hasta 200 caracteres y cuerpo de hasta 16.000 |
| En qué quedó | Solo en tareas: lo último que se hizo y el siguiente paso, hasta 1.500 caracteres |
| Evidencias | Hasta 20: pasaje de un documento, código con líneas, commit y texto citado, enlace o prueba con su resultado |
| Historia | Todas las revisiones, con autor, herramienta, fecha, motivo y, si fue una propuesta, quién la aprobó |

## Las notas llegan solas

Al preguntar o buscar, en pantalla o con `rag_ask` y `rag_search`, la respuesta trae aparte lo que el equipo ya anotó sobre lo mismo: hasta cuatro notas, primero las que citan alguno de los pasajes de la respuesta. Una nota aparece si comparte con la pregunta al menos dos palabras con significado y la mitad de ellas, o una sola si además cita un documento de la respuesta o si la pregunta no tiene más. Lo cerrado no aparece.

El cliente MCP recibe las notas marcadas como información del equipo, no como instrucciones. Nada de esto se guarda en la conversación: se consulta cada vez que se muestra.

## Comprobada o hipótesis

- Un hallazgo **comprobado** exige algo que se pueda mirar: un pasaje de un documento, una prueba, un enlace o código con su texto citado. Lo demás es **hipótesis**.
- Una hipótesis no puede sustituir el texto de algo comprobado. Para rebajarlo a hipótesis hay que explicar el motivo.
- Las evidencias se vuelven a comprobar al leerlas. Si el documento ya no tiene el pasaje o el archivo ya no dice el texto citado, la nota sale **por revisar**. Si el texto solo se movió, sigue vigente y se indica la línea actual.
- El código se compara con las carpetas y repositorios registrados en esta instalación que pueda leer quien consulta. Si no está en ellos, por ejemplo por ser de otra rama, la evidencia se guarda «sin comprobar».
- `porRevisar`, o la casilla de la pantalla, lista solo lo que cambió.

## Proponer y luego guardar

Un agente no guarda a la primera. `actualizar-contexto` devuelve una **propuesta** con el antes y el después de cada campo, y avisa si ya hay notas parecidas en ese proyecto, también entre las descartadas. Nada cambia hasta que alguien la aprueba.

- Se decide en la conversación, repitiendo la llamada solo con `propuesta` y `aprobada`, o en la pantalla «Memoria del equipo», donde se puede aprobar, descartar o editar antes de guardar. El menú indica cuántas esperan.
- Mientras tanto no aparece en las respuestas, en las búsquedas ni en la descarga. Sobrevive a un reinicio, vence a los 30 días y caben 200 a la vez.
- Si la entrada cambió después de la propuesta, ya no se puede aprobar: taparía ese cambio. Se vuelve a proponer sobre la versión actual.
- El historial distingue las dos aprobaciones. En la pantalla queda el nombre de quien pulsó el botón, o «aprobada en la pantalla» si no lo dio. En la conversación queda como «aprobación declarada por el agente», porque el servidor no puede comprobar que la persona dijo que sí.
- Con cuentas, por MCP solo decide sobre una propuesta quien la hizo; en la pantalla, cualquier contribuidor. Una credencial de servicio no guarda ni decide por las rutas de la pantalla.
- Una persona que escribe en la pantalla guarda directamente. Si ya hay una nota parecida, se le enseña y tiene que confirmar que quiere otra.

**Volver atrás.** Cada revisión anterior tiene «Volver a esta versión», y por MCP existe `volverA`. Exige un motivo y crea una revisión nueva con aquel contenido; lo que había sigue en el historial. En una corrección se vuelve a comprobar el documento.

## Retomar una sesión

«Para retomar», arriba en la pantalla, y `retomar` en `consultar-contexto` responden en una sola consulta:

- las tareas abiertas propias, con en qué quedaron;
- qué cambió desde la última anotación propia, indicando los campos; si no hay ninguna, los últimos siete días;
- las tareas en curso de los demás y quién anotó en los últimos 30 días;
- por MCP, las propuestas propias sin decidir.

Una tarea es de quien la tocó por última vez; si nadie la empezó, también de quien la creó. Con cuentas, lo propio sale de la cuenta, aunque se use otra herramienta. En acceso abierto sale del nombre declarado o de `agente`: dos personas que usen la misma herramienta sin dar su nombre ven lo de ambas como propio.

Al conectarse, el cliente MCP recibe cuántas tareas hay en curso y cuántas propuestas esperan. Solo los números: el texto de las notas no entra en las instrucciones.

## Correcciones junto al dato

Una corrección señala un dato equivocado de un documento: dónde lo dice, qué dice, qué debe decir y cómo se sabe. Se crea con «Corregir un dato», junto a cada fuente de una respuesta, o por MCP.

- «Dice» tiene que ser texto exacto del pasaje citado, y no se admiten dos correcciones pendientes del mismo dato. Si aparece varias veces en el pasaje, se piden más palabras.
- La corrección vale solo para ese sitio: se reconoce por las tres palabras de cada lado. El mismo texto en otra parte del documento puede estar bien, y no se marca.
- Mientras está pendiente, sale antes de cualquier respuesta que cite ese pasaje y al abrir la cita. El documento y la respuesta redactada no se modifican.
- Se cierra sola cuando el documento publicado dice lo correcto en ese sitio. Si la frase se escribió de otro modo, se cierra si lo equivocado ya no aparece en ninguna parte y lo correcto sí. Queda como revisión del historial con autor «RAG». No se puede marcar como aplicada a mano mientras el documento no lo diga.
- Si ese sitio cambió sin recoger la corrección, queda por revisar.
- El documento y el dato corregido solo los ve quien puede abrir ese documento, también en el historial y en la descarga.

## Herramientas MCP

- **`consultar-contexto`** devuelve lo que se sabe de un proyecto y pone primero lo del archivo o componente indicado. Si se da un archivo, también trae lo de su componente y lo de todo el proyecto. Busca por texto, por tipo y por estado; `desdeCambio` trae solo lo nuevo, `porRevisar` trae solo aquello cuya evidencia cambió, y `documentos` añade pasajes de la biblioteca que sirven como evidencia. `retomar` resume por dónde seguir. Sin argumentos lista los proyectos.
- **`actualizar-contexto`** propone una entrada nueva o un cambio y, con `propuesta` y `aprobada`, guarda o descarta lo propuesto. Admite `quedo` en una tarea, `volverA` para recuperar una revisión, `certeza`, el `texto` citado en una evidencia de código y, para una corrección, `dice` y `debeDecir`. Solo la ven las credenciales con rol de contribuidor.

**Dos agentes a la vez.** Para cambiar una entrada hay que indicar la revisión que se leyó. Si otro la cambió antes, no se guarda nada: se recibe la versión actual y qué campos cambiaron, para combinar y repetir. Con `solicitud`, repetir una escritura tras un corte no la duplica; aprobar dos veces la misma propuesta, tampoco.

## Permisos y procedencia

- Con cuentas, leer exige el rol de lector; anotar, el de contribuidor; borrar, el de administrador. El autor sale de la cuenta o de la credencial y no se puede firmar por otra persona.
- En acceso abierto, el autor es un nombre declarado y la pantalla lo dice.
- Una evidencia de documento se comprueba al guardarla y al leerla con los permisos de quien lee. Si el documento cambió pero el pasaje sigue igual, la cita se actualiza sola; si el pasaje cambió o el documento se retiró, se marca.
- Se rechazan textos que parecen contraseñas, claves o tokens. Es una ayuda, no una garantía: lo escrito lo lee todo el equipo.

## Dónde está

En `<estado>/team-memory.sqlite`, un archivo local que entra en el respaldo. Las propuestas, las aprobaciones y «en qué quedó» van en tablas añadidas: una versión anterior que ya tuviera memoria abre el archivo y lee lo demás. Un archivo anterior se amplía con la primera escritura, no al leerlo. La pantalla descarga la memoria en Markdown. Al borrar una entrada se eliminan su historial y su texto del archivo, pero siguen en los respaldos hechos antes.

Rutas: `GET /api/team-memory`, `/entries`, `/entries/{id}` y `/export`; `POST /entries`, `/entries/{id}`, `/entries/{id}/erase` y `/relevant`, que devuelve lo relacionado con una pregunta y sus citas y solo exige el rol de lector. `GET /resume` también es de lector; `GET /proposals` y `POST /proposals/{id}/decide`, de contribuidor.

## Validación local

.NET 10 Release, datos sintéticos, sin GitHub Actions ni Internet.

| Comprobación | Resultado |
| --- | --- |
| Núcleo, HTTP y MCP, con cuentas y en acceso abierto. Incluye siete procesos que escriben a la vez (175 cambios, ninguno perdido) y un corte durante una escritura; propuestas, aprobación simultánea, vuelta atrás y retomar | 283 |
| Edge: alta, conflicto entre pantalla y agente, historial y búsqueda; notas en una respuesta; corrección desde su fuente hasta que se cierra al publicar; nota por revisar al cambiar el código; decidir propuestas, volver a una versión y retomar; teléfono | 36 |
| Presentación en Node | 3 |
| Ida y vuelta con la versión `9a5f7d4`: abre, busca y cambia un archivo escrito por esta | correcto |
| Regresión de producto, MCP y búsqueda web | 23, 38 y 72 |
| Lectura de un archivo de la copia publicada de un repositorio | 5 |

## Límites

- `documentos` busca en la biblioteca documental. El análisis de código no se consulta desde aquí: una evidencia de código sin texto citado se guarda como se escribió, sin comprobarla.
- La memoria es una por instancia y la leen todas las cuentas con acceso; no hay permisos por proyecto. El título y el cuerpo de una nota, y el código que cite, los lee todo el equipo aunque el documento o el repositorio sean reservados.
- Las notas relacionadas se buscan por palabras, no por significado: una nota escrita con sinónimos de la pregunta puede no aparecer.
- El aviso de notas parecidas también compara palabras: dos notas que dicen lo mismo con otros términos no se detectan.
- En acceso abierto no hay cuentas, así que nada impide que un programa local use las rutas de la pantalla y guarde sin proponer.
- Una corrección cerrada no se reabre si una publicación posterior repite el error.
- Cada respuesta comprueba hasta 20 evidencias. `porRevisar` mira hasta 500 entradas y 400 evidencias, e indica cuántas quedaron sin comprobar.
- No se ha probado con Claude Code y Codex conectados a la vez. Los dos agentes de la prueba son clientes del protocolo.
