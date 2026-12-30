# Operación y escala (bloque 6)

RAG muestra cuánto espacio y memoria usa, comprueba la biblioteca, respalda almacenamientos grandes y prepara bibliotecas de muchos miles de documentos en menos tiempo. No cambia el formato de las bibliotecas.

## Uso y mantenimiento

En **Administración › Uso y mantenimiento**, solo para administradores:

- **Espacio en disco.** Cuánto ocupa cada parte del almacenamiento y de la carpeta de documentos, y cuánto queda libre.
- **Memoria.** La que usa el proceso y la que ocupan los vectores, con su máximo. El máximo se cambia en **Configuración › Recursos** y se aplica al reiniciar.
- **Trabajos con documentos.** Publicación y cargas pendientes, con su avance.
- **Comprobar la biblioteca.** Revisa las bases de datos y compara la copia de cada documento publicado con su huella. No escribe nada, se puede detener y RAG sigue respondiendo mientras tanto. Si algo falla, nombra la parte y los documentos.
- **Reconstruir la copia de vectores.** Es la única reparación desde la pantalla, porque esa copia sale siempre del índice. Las preguntas que coincidan con ella siguen funcionando.
- **Respaldo.** Da las órdenes ya escritas con la ruta de la instalación. El respaldo se hace con RAG detenido.

Qué documentos conviene revisar y si las respuestas mejoran o empeoran está aparte, en [Calidad](F7_CALIDAD.md).

Se ejecuta un trabajo a la vez. Las rutas son `/api/upkeep`, `/api/upkeep/start` y `/api/upkeep/cancel`.

El máximo de memoria se puede fijar también con `--vector-memory-mib` o con `RAG_VECTOR_MEMORY_MIB`; lo indicado al arrancar manda sobre la pantalla. El ajuste solo se escribe en `rag-settings.json` si es distinto de 256 MiB. Una versión anterior de RAG no reconoce ese apartado y descarta el archivo entero de configuración: antes de volver a ella, deja el valor en 256.

## Respaldos grandes

| Límite | Antes | Ahora |
| --- | --- | --- |
| Archivos | 4.096 | 400.000 |
| Tamaño de un archivo | 128 MiB | 1 TiB |
| Contenido total | 512 MiB | 4 TiB |

Los paquetes de más de 65.535 archivos o de 4 GiB usan zip64, y una versión anterior de RAG no los abre. Los archivos se leen de ocho en ocho. La pantalla de respaldo sigue comprobando solo paquetes de hasta 64 MiB; los demás se comprueban con la orden, en el equipo que los tiene.

Ensayo con 66.000 archivos y 4,1 GiB que no se comprimen: 5,6 minutos para crear y verificar el paquete, con 269 MiB de memoria como máximo, y 9,4 minutos para restaurarlo. El equipo ejecutaba otro ensayo pesado a la vez, así que los tiempos son orientativos.

La biblioteca de 100.000 documentos del ensayo siguiente ocupaba 1.711 MiB: el paquete quedó en 916 MiB, con 2,6 minutos para crearlo y verificarlo y 6 para restaurarlo.

## Bibliotecas de muchos documentos

- **Registrar** archivos releía la carpeta entera por cada lote. Ahora lee solo los del lote, y varios a la vez.
- **Publicar** escribía en disco varias veces el estado provisional de cada documento. Ahora lo mantiene en memoria.
- **Citas de respuestas antiguas.** Cada publicación deja un comprobante con la lista de documentos. Tenía un máximo de 64 MiB, que se alcanzaba con unos 75.000 documentos. Ahora llega a 1 GiB y, con más de 1.000 documentos, se guarda comprimido en menos de la mitad.
- **Cambio de modelo de vectores.** En una biblioteca indexada, publicar con otro modelo fallaba con «fragmentos sin vector». Ahora se recalculan los vectores con el texto ya extraído.

El máximo pasa de 50.000 a 100.000 documentos por biblioteca indexada. Ensayos con documentos cortos, de un solo fragmento, y vectores sintéticos:

| Medida | 20.000 documentos | 100.000 documentos |
| --- | --- | --- |
| Registrar | 15,6 s | 121,5 s |
| Publicar todo | 6,6 min | 55,7 min |
| Memoria máxima al publicar todo | 409 MiB | 1.405 MiB |
| Abrir en otro proceso | 1,4 s | 10 s |
| Primera pregunta | 0,4 s | 4,5 s |
| Pregunta, mediana de 30 | 43 ms | 197 ms |
| Abrir una cita, mediana | 16 ms | 54 ms |
| Cita de una versión anterior | 0,3 s | 1,2 s |
| Primer cambio de un documento: revisar y publicar | 1,4 y 15,5 s | 93 y 124 s |
| Cambio siguiente: revisar y publicar | 1,2 y 13,1 s | 4 y 113 s |
| Memoria máxima al preguntar y publicar cambios | 576 MiB | 1.871 MiB |
| Índice, vectores, copias y estado en disco | 305 MiB | 1.514 MiB |

- El ensayo de 100.000 compartió el equipo con otras pruebas y con un respaldo de 4 GiB: sus tiempos de publicación son un límite superior.
- **Un cambio pequeño en una biblioteca de 100.000 documentos tarda unos minutos.** Cada publicación recorre la biblioteca entera: relee los originales y escribe de nuevo la lista completa de documentos. Conviene reunir varios cambios en una publicación.
- Revisar los cambios tarda mucho más cuando Windows no tiene los archivos en memoria. En otra pasada, con poca memoria libre, la segunda revisión tardó 80 s en vez de 4.
- Con 100.000 documentos hacen falta unos 2 GiB de memoria libres para RAG. En una pasada con una compilación anterior llegó a 2,3 GiB.

## Validación local

.NET 10 Release en Windows 11, sin GitHub Actions ni Internet, con proveedores de prueba.

| Comprobación | Resultado |
| --- | --- |
| Respaldo con más archivos y contenido que antes, restauración idéntica, paquetes alterados o cortados | 7 |
| Comprobación de la biblioteca con daños provocados y reconstrucción de vectores | 12 |
| Rutas y permisos de la pantalla | 18 |
| Inventario en paralelo igual al de archivo por archivo | 3 |
| Comprobantes comprimidos, citas antiguas y cambio de modelo | 11 |
| Regresión de publicación, migración, generaciones, retención, respaldo, recuperación, catálogo, búsqueda, memoria del equipo, cargas, documentos grandes, formatos, conectores y MCP | 38 suites sin fallos |
| Funciones de las pantallas en Node | 9 archivos sin fallos |
| Recorridos en Edge: mantenimiento, memoria del equipo, cargas, menú, producto, fragmentos, capacidad, migración, publicación durable y PDF | Completos |

Dos recorridos de Edge fallaban porque esperaban a que se bloqueara un control que, desde el bloque 3, sigue disponible mientras se publica. Ahora esperan a que termine la publicación.

## Límites

- **Los ensayos de volumen usan documentos de un fragmento y vectores sintéticos de 256 dimensiones.** 100.000 documentos largos darían muchos más fragmentos, y eso no se ha probado. Tampoco miden un modelo real, que añade su propio tiempo por fragmento, ni la calidad de las respuestas.
- **Limpieza de versiones antiguas.** La retención, la compactación y la revisión de generaciones siguen limitadas a índices de 32 MiB. En una biblioteca mayor, las versiones y los comprobantes anteriores se conservan y ocupan espacio.
- **Exportación portable.** Las referencias portables siguen limitadas a 4.096 archivos por raíz. Una biblioteca mayor se traslada con el respaldo completo.
- **PostgreSQL.** No hay adaptador. El plan lo condiciona a la paridad contractual con SQLite, que está sin definir.
- **Un solo proceso.** El respaldo exige detener RAG; no hay copia en caliente.
