# Alimentación de gran volumen (bloque 3)

Cargar carpetas completas, continuar una carga interrumpida y publicar archivos mayores de 1 MiB con memoria acotada. Se aplica a las bibliotecas indexadas en SQLite. Las bibliotecas del formato anterior conservan sus límites (8 documentos de 1 MiB) y usan la misma pantalla.

## Qué cambia para quien carga

- **Carpetas.** «Elegir una carpeta» o arrastrarla. Se conservan los nombres y las subcarpetas. Se omiten otros formatos, temporales de Office y carpetas de programas (`node_modules`, `.git`, `bin`…), y se dice cuántos.
- **Interrupciones.** Si se cae la red o el servidor, la pantalla reintenta sola. Tras recargar la página o reiniciar el programa aparece «Carga sin terminar» con «Reanudar»: solo se envía lo que falta.
- **Repetidos.** Un contenido que ya está en la carpeta no se guarda otra vez. Si la ruta existe con otro contenido, se elige entre reemplazar, conservar la actual o guardar ambas. Al reemplazar, la versión anterior queda en `.rag-state/replaced/<carga>/`.
- **Motivos.** Cada archivo rechazado muestra su razón. Un documento ilegible ya no detiene la publicación de los demás: queda en la lista como «Sin contenido consultable» y se puede filtrar.
- **Durante una publicación** se siguen recibiendo archivos. Se guardan en la carpeta cuando la publicación termina, o cuando se reanuda o cancela la que quedó pendiente.

## Límites por archivo

| Formato | Antes | Ahora | Otros topes |
| --- | --- | --- | --- |
| .txt, .md | 1 MiB | 192 MiB | 100.000 fragmentos |
| .csv | 1 MiB | 256 MiB | 100.000 filas, 64 columnas |
| .pdf | 1 MiB, 64 páginas | 256 MiB, 5.000 páginas | necesita texto; no hay OCR |
| .docx | 1 MiB | 64 MiB | sin imágenes, numeración automática ni control de cambios |
| .xlsx | 1 MiB | 64 MiB | 64 hojas, 64 columnas, 100.000 filas; sin fórmulas ni celdas combinadas |

El tope de 100.000 fragmentos por documento es el que fija los demás. El máximo de documentos por biblioteca es de 100.000 desde el [bloque 6](F7_OPERACION_ESCALA.md).

## Cómo funciona

**Carga.** Cada carga es una carpeta en `<fuente>/.rag-state/uploads/<id>/`, con una base SQLite (`session.db`) y un archivo parcial por documento en tránsito. El navegador declara ruta, tamaño y fecha, y envía fragmentos de 4 MiB con su huella. Los bytes se confirman en disco antes de anotarse; tras un corte, el parcial se recorta a lo anotado. El servidor siempre contesta con el siguiente byte que espera, así que repetir un fragmento o perder una respuesta no daña nada. Al completar un archivo se calcula su huella y se valida el formato. Guardar en la carpeta es un cambio de nombre en el mismo volumen y se puede repetir.

**Continuar sin volver a elegir.** En Edge y Chrome, al elegir la carpeta con el selector del navegador o arrastrarla se recuerda el permiso de lectura, y «Reanudar» sigue sin pedirla. Con archivos sueltos, otro navegador o HTTP sin cifrar en la red hay que elegirlos otra vez; lo ya recibido no se reenvía.

**Lectura por partes.** Un documento que no cabe en una versión se guarda como varias partes de hasta 256 fragmentos o 512 KiB (32 páginas en PDF). Cada parte es una versión normal del índice, así que la búsqueda, las citas, los permisos y la recuperación no cambian. Si la publicación se interrumpe, continúa en la parte pendiente. Los documentos que ya cabían conservan sus identificadores.

**Vistas previas.** La huella de los archivos de más de 1 MiB se reutiliza mientras no cambien su tamaño ni sus fechas. Publicar vuelve a leer todos los bytes.

**Rutas.** `GET/POST /api/documents/uploads`, `GET …/{id}`, `POST …/{id}/files`, `PUT …/{id}/files/{n}?offset=`, `POST …/{id}/commit`, `POST …/{id}/discard`. Exigen el rol de contribuidor. Cada persona ve sus cargas; administración ve y puede descartar todas. La actividad anota inicio, declaración, guardado y los fragmentos que fallan, no cada fragmento correcto. La ruta anterior `/api/documents/upload` sigue disponible.

## Validación local

Windows 11, .NET 10 Release, datos sintéticos y proveedores de prueba. No se usaron GitHub Actions ni Internet.

| Comprobación | Resultado |
| --- | --- |
| Extracción de 18.085 casos pequeños frente a la versión anterior | Mismos identificadores en todos |
| Documentos grandes: publicar, buscar, citar, interrumpir, ilegibles y vistas previas | 56 |
| Sesiones de carga en el núcleo: cortes, repetidos, conflictos, disco lleno y 2.000 archivos | 49 |
| Rutas HTTP: permisos, límites, reanudación y descarte | 41 |
| Edge: servidor detenido a mitad de carga, recarga, carpeta recordada y arrastrada, conflicto, teléfono | 22 |
| Edge, recorridos anteriores adaptados a la pantalla nueva: producto, capacidad, carga masiva, publicación durable, migración, Wikipedia e ilustraciones de PDF | Completos |
| PDF reales con Docling, hasta 300 páginas, cancelados y reanudados | 6 |
| Regresión heredada de bibliotecas, publicación, migración, Web, MCP y recuperación | 28 suites sin fallos |

Memoria máxima del proceso al leer un archivo por partes, con unos 29 MiB de base:

| Archivo | Tamaño | Fragmentos | Pico |
| --- | --- | --- | --- |
| Texto | 148 MiB | 76.293 | 47 MiB |
| CSV | 125 MiB | 95.000 | 59 MiB |
| Word | 38 MiB | 61.200 | 182 MiB |
| Excel | 2 MiB comprimidos | 80.000 | 80 MiB |

Recibir un archivo de 120 MiB dejó el proceso en 190 MiB como máximo. La duración de una publicación depende del modelo de embeddings; con el sintético fueron 0,6 ms por fragmento.

No se probó con embeddings reales a este volumen, en otro equipo ni con una red lenta real. El recorrido de Edge de la migración desde el formato inicial quedó obsoleto en el bloque 1, porque las bibliotecas nuevas ya nacen en SQLite; se ejecuta con la variante `external`. El ensayo de fases de memoria del manifiesto se omitió solo por falta de RAM libre (necesita 2,75 GiB).

## Compatibilidad

- **Sin vuelta atrás directa.** Un binario anterior no abre un estado que contenga documentos por partes o ilegibles. Antes de actualizar una instalación, guarda una copia del estado.
- Sin documentos de esas clases el estado conserva el formato anterior.
- Las carpetas `inbox-*` de cargas anteriores siguen siendo válidas. Una versión nueva de uno de esos archivos se propone como reemplazo en su lugar.

## Límites que siguen

- Los vectores de una publicación se cargan completos en memoria al consultar (unos 1,1 KiB por fragmento con 768 dimensiones). Muchos documentos grandes ocupan RAM en proporción; lo resuelve el bloque 4.
- Un programa que cambie un archivo de más de 1 MiB sin alterar tamaño ni fechas no se ve en la vista previa. La publicación sí lo detecta y pide revisar de nuevo.
- Las ilustraciones se preparan solo de PDF legibles de hasta 1 MiB y 64 páginas, ocho por publicación, como antes.
- Las citas de DOCX, XLSX y PDF grandes comprueban la huella del original y usan la extracción sellada; no vuelven a extraer el archivo completo.
- La carga necesita espacio para los archivos, para la copia protegida y 1 GiB de reserva. Si no lo hay, se avisa antes de enviar.
- Las cargas sin terminar no caducan solas. Las terminadas borran su registro a los siete días.
