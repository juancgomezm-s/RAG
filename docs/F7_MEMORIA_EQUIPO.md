# Memoria del equipo (bloque 5)

Lo que personas y agentes van aprendiendo de un proyecto, en un solo sitio: hallazgos, tareas, decisiones y correcciones a documentos, con sus evidencias. Se usa desde la pantalla «Memoria del equipo» y desde un cliente MCP como Claude Code o Codex. Es una información distinta de los documentos: acompaña a las respuestas en un apartado propio, sin cambiar su redacción ni sus citas.

## Qué se guarda

| Dato | Contenido |
| --- | --- |
| Tipo y estado | Hallazgo (vigente, descartado), tarea (pendiente, en curso, hecha, descartada), decisión (vigente, reemplazada) o corrección (pendiente, aplicada, descartada) |
| Certeza | Solo en hallazgos: hipótesis, si no se dice otra cosa, o comprobada |
| Alcance | Proyecto, tema, componente o archivo |
| Texto | Título de hasta 200 caracteres y cuerpo de hasta 16.000 |
| Evidencias | Hasta 20: pasaje de un documento, código con líneas, commit y texto citado, enlace o prueba con su resultado |
| Historia | Todas las revisiones, con autor, herramienta, fecha y motivo |

## Las notas llegan solas

Al preguntar o buscar, en pantalla o con `rag_ask` y `rag_search`, la respuesta trae aparte lo que el equipo ya anotó sobre lo mismo: hasta cuatro notas, primero las que citan alguno de los pasajes de la respuesta. Una nota aparece si comparte con la pregunta al menos dos palabras con significado y la mitad de ellas, o una sola si además cita un documento de la respuesta o si la pregunta no tiene más. Lo cerrado no aparece.

El cliente MCP recibe las notas marcadas como información del equipo, no como instrucciones. Nada de esto se guarda en la conversación: se consulta cada vez que se muestra.

## Comprobada o hipótesis

- Un hallazgo **comprobado** exige algo que se pueda mirar: un pasaje de un documento, una prueba, un enlace o código con su texto citado. Lo demás es **hipótesis**.
- Una hipótesis no puede sustituir el texto de algo comprobado. Para rebajarlo a hipótesis hay que explicar el motivo.
- Las evidencias se vuelven a comprobar al leerlas. Si el documento ya no tiene el pasaje o el archivo ya no dice el texto citado, la nota sale **por revisar**. Si el texto solo se movió, sigue vigente y se indica la línea actual.
- El código se compara con las carpetas y repositorios registrados en esta instalación que pueda leer quien consulta. Si no está en ellos, por ejemplo por ser de otra rama, la evidencia se guarda «sin comprobar».
- `porRevisar`, o la casilla de la pantalla, lista solo lo que cambió.

## Correcciones junto al dato

Una corrección señala un dato equivocado de un documento: dónde lo dice, qué dice, qué debe decir y cómo se sabe. Se crea con «Corregir un dato», junto a cada fuente de una respuesta, o por MCP.

- «Dice» tiene que ser texto exacto del pasaje citado, y no se admiten dos correcciones pendientes del mismo dato. Si aparece varias veces en el pasaje, se piden más palabras.
- La corrección vale solo para ese sitio: se reconoce por las tres palabras de cada lado. El mismo texto en otra parte del documento puede estar bien, y no se marca.
- Mientras está pendiente, sale antes de cualquier respuesta que cite ese pasaje y al abrir la cita. El documento y la respuesta redactada no se modifican.
- Se cierra sola cuando el documento publicado dice lo correcto en ese sitio. Si la frase se escribió de otro modo, se cierra si lo equivocado ya no aparece en ninguna parte y lo correcto sí. Queda como revisión del historial con autor «RAG». No se puede marcar como aplicada a mano mientras el documento no lo diga.
- Si ese sitio cambió sin recoger la corrección, queda por revisar.
- El documento y el dato corregido solo los ve quien puede abrir ese documento, también en el historial y en la descarga.

## Herramientas MCP

- **`consultar-contexto`** devuelve lo que se sabe de un proyecto y pone primero lo del archivo o componente indicado. Si se da un archivo, también trae lo de su componente y lo de todo el proyecto. Busca por texto, por tipo y por estado; `desdeCambio` trae solo lo nuevo, `porRevisar` trae solo aquello cuya evidencia cambió, y `documentos` añade pasajes de la biblioteca que sirven como evidencia. Sin argumentos lista los proyectos.
- **`actualizar-contexto`** crea una entrada o cambia una existente. Admite `certeza`, el `texto` citado en una evidencia de código y, para una corrección, `dice` y `debeDecir`. Solo la ven las credenciales con rol de contribuidor.

**Dos agentes a la vez.** Para cambiar una entrada hay que indicar la revisión que se leyó. Si otro la cambió antes, no se guarda nada: se recibe la versión actual y qué campos cambiaron, para combinar y repetir. Con `solicitud`, repetir una escritura tras un corte no la duplica.

## Permisos y procedencia

- Con cuentas, leer exige el rol de lector; anotar, el de contribuidor; borrar, el de administrador. El autor sale de la cuenta o de la credencial y no se puede firmar por otra persona.
- En acceso abierto, el autor es un nombre declarado y la pantalla lo dice.
- Una evidencia de documento se comprueba al guardarla y al leerla con los permisos de quien lee. Si el documento cambió pero el pasaje sigue igual, la cita se actualiza sola; si el pasaje cambió o el documento se retiró, se marca.
- Se rechazan textos que parecen contraseñas, claves o tokens. Es una ayuda, no una garantía: lo escrito lo lee todo el equipo.

## Dónde está

En `<estado>/team-memory.sqlite`, un archivo local que entra en el respaldo. Un binario anterior lo ignora. La pantalla descarga la memoria en Markdown. Al borrar una entrada se eliminan su historial y su texto del archivo, pero siguen en los respaldos hechos antes.

Rutas: `GET /api/team-memory`, `/entries`, `/entries/{id}` y `/export`; `POST /entries`, `/entries/{id}`, `/entries/{id}/erase` y `/relevant`, que devuelve lo relacionado con una pregunta y sus citas y solo exige el rol de lector.

## Validación local

.NET 10 Release, datos sintéticos, sin GitHub Actions ni Internet.

| Comprobación | Resultado |
| --- | --- |
| Núcleo, HTTP y MCP, con cuentas y en acceso abierto. Incluye siete procesos que escriben a la vez (175 cambios, ninguno perdido) y un corte durante una escritura | 195 |
| Edge: alta, conflicto entre pantalla y agente, historial y búsqueda; notas en una respuesta; corrección desde su fuente hasta que se cierra al publicar; nota por revisar al cambiar el código; teléfono | 24 |
| Presentación en Node | 2 |
| Regresión de producto, MCP y búsqueda web | 23, 38 y 72 |
| Lectura de un archivo de la copia publicada de un repositorio | 5 |

## Límites

- `documentos` busca en la biblioteca documental. El análisis de código no se consulta desde aquí: una evidencia de código sin texto citado se guarda como se escribió, sin comprobarla.
- La memoria es una por instancia y la leen todas las cuentas con acceso; no hay permisos por proyecto. El título y el cuerpo de una nota, y el código que cite, los lee todo el equipo aunque el documento o el repositorio sean reservados.
- Las notas relacionadas se buscan por palabras, no por significado: una nota escrita con sinónimos de la pregunta puede no aparecer.
- Una corrección cerrada no se reabre si una publicación posterior repite el error.
- Cada respuesta comprueba hasta 20 evidencias. `porRevisar` mira hasta 500 entradas y 400 evidencias, e indica cuántas quedaron sin comprobar.
- No se ha probado con Claude Code y Codex conectados a la vez. Los dos agentes de la prueba son clientes del protocolo.
