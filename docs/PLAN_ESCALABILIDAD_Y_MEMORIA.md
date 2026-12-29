# Plan de escalabilidad y memoria de proyectos

Objetivo de Juan: eliminar las cuotas artificiales que obligan a dividir bibliotecas o cargas y permitir que la plataforma documental, el conocimiento de código y la memoria de equipos crezcan juntos. Los límites de operación responden a recursos, formato y configuración verificables. El núcleo sigue siendo C#/.NET 10. Se integran incrementos completos en Main después de las pruebas locales.

## Situación de partida

SQLite ya guarda versiones, fragmentos, búsqueda textual FTS5 y vectores; la publicación indexada es incremental, durable y recuperable. Existe migración del formato legado con respaldo y verificación. El ensayo anterior llega a 15.000 documentos sintéticos; 20.000 quedaron incompletos por presión de memoria. El máximo técnico de 50.000 documentos es un pendiente real; el límite de 1 MiB por archivo se retiró de las bibliotecas indexadas con el bloque 3; el manifiesto de las bibliotecas indexadas sale de `workspace.json` con el bloque 2. Véanse [capacidad](F7_H6_CAPACIDAD.md) y [migración](F7_MIGRACION_BIBLIOTECA.md).

## Orden de construcción

| Bloque | Capacidad integrada | Prueba de salida |
| --- | --- | --- |
| 1. Alta y carga masiva | SQLite por defecto en nuevas bibliotecas gestionadas; selección múltiple en Documentos, lotes internos e identificadores de transferencia repetibles. Bibliotecas previas mantienen su formato hasta la migración existente. | Vista previa sin escritura, carga de más de ocho, replay de un lote, rechazo de contenido diferente con el mismo ID, publicación durable y cita tras reabrir. |
| 2. Catálogo transaccional | Llevar manifiestos, metadatos, accesos, audiencias, mantenimiento y estados de publicación a filas SQLite. Migración compatible, revisión transaccional por biblioteca, consultas paginadas. | Citas e IDs conservados, revocación, concurrencia, cancelación y reanudación; medición de asignaciones/memoria con corpus comparable. |
| 3. Alimentación de gran volumen | Sesiones persistentes de transferencia, carga por carpeta, nombres/rutas, deduplicación y reanudación incluso tras recargar o reiniciar. Separar tamaño admisible de archivo de memoria de ingestión; extracción y fragmentación progresivas por formato. | Interrupciones durante carga y procesamiento, documentos grandes, formatos válidos e inválidos, contenido duplicado, publicación previa consultable. |
| 4. Recuperación escalable | Ranking textual/vectorial persistente con RAM acotada, combinación y reordenamiento, citas físicas y permisos vigentes. | Equivalencia y calidad contra referencia revisada; latencia, RAM, calidad y citas con corpus crecientes. |
| 5. Memoria del equipo | `consultar-contexto` y `actualizar-contexto` con alcance proyecto/tema/componente/archivo, entradas versionadas, hallazgos, tareas y decisiones con evidencias. Reutilizar contexto documental y de código MCP. | Dos agentes actualizan sin perder cambios, historial, detección de revisión antigua, consulta del contexto relevante y permisos de la instancia. |
| 6. Operación y escala | Panel de ingesta, uso de espacio, presupuesto configurable de recursos, recuperación, exportación y mantenimiento. SQLite local y adapter PostgreSQL para el perfil empresarial cuando exista paridad contractual; sin exigir servicio externo al usuario doméstico. | Ensayos progresivos de 20k/50k/100k y superiores según recursos disponibles, recuperación tras fallo, calidad y rendimiento medidos. |

Los bloques 2 y 4 deben eliminar las dependencias del máximo total de documentos de los manifiestos y de la materialización completa de vectores antes de retirar el tope técnico. El bloque 3 elimina los límites de tamaño por formato de manera verificable, acotando RAM, disco temporal y errores. Los lotes internos son unidades de trabajo; el usuario no tendrá que dividir manualmente una selección. La prueba de un volumen de documentos no acredita por sí sola un volumen de fragmentos o vectores equivalente.

La memoria de proyecto es otro tipo de información dentro de la plataforma, con procedencia, revisiones y alcance propios. Se respetarán los modos de seguridad de instancia, incluido acceso abierto; el autor en modo abierto es declarado. La aceptación independiente F2 mantiene sus criterios y se evalúa aparte de estos incrementos de plataforma.

## Bloque 1 integrado y validado localmente

- La pantalla Documentos crea bibliotecas SQLite en el primer alta. La vista previa calcula la capacidad nueva sin mutar estado. Las bibliotecas existentes conservan su formato y la interfaz enlaza a migración cuando sigue siendo legado.
- Una selección se divide y transfiere automáticamente por lotes acotados. El identificador se conserva al reintentar desde la misma página, incluso si el servidor guardó el lote y se perdió la respuesta. Los nombres iguales se distribuyen entre lotes diferentes. La API anterior sigue admitiendo lotes sin ID explícito. El registro de transferencias tras recargar la página pertenece al bloque 3.
- .NET 10, compilación Release sin errores ni advertencias. Ensayo HTTP `mass-upload`: 12 controles, 23 documentos, apertura de cita tras reabrir workspace. Regresión de migración y autorización: 122 controles. Edge `--mass-upload`: 7 controles visuales/funcionales y 2 cotejos del host, con 13 documentos y pérdida simulada de respuesta. Los 9 controles de presentación Node existentes también pasaron.
- El recorrido histórico Edge con PDF llegó a publicar doce documentos y agotó la espera de la ilustración. Una prueba focalizada posterior llegó hasta reintento sin duplicados pero registró un fallo de publicación al generar vectores (causa no reproducida). Se conservan ambos resultados de ensayo. El candidato final sin instrumentación de diagnóstico pasó íntegramente la prueba focalizada. Se emplearon proveedores sintéticos; no se acredita inferencia real ni una escala superior a lo ya medido.

Los ocho archivos por petición HTTP permanecen como tamaño interno de transferencia. El límite total de documentos pasó de 50.000 a 100.000 con el bloque 6; el de 1 MiB por archivo terminó con el bloque 3 en las bibliotecas indexadas. Se mantiene la instancia de pruebas activa durante el desarrollo.

## Bloque 2 construido y validado localmente

Manifiestos, accesos, audiencias, mantenimiento y listas del trabajo de publicación en filas SQLite, con revisión transaccional, migración reversible por Web y CLI, y listado paginado. Con 5.000 documentos sintéticos, leer el estado pasa de 80 a 0,15 MiB asignados y un cambio de acceso escribe 9 KiB en vez de 14 MiB. Diseño, medición, compatibilidad y límites en [catálogo por filas](F7_CATALOGO_SQLITE.md).

## Bloque 3 construido y validado localmente

Carga de carpetas completas con sus subcarpetas, sesiones que se reanudan tras recargar la página o reiniciar el servidor, contenido repetido y versiones distintas resueltos en pantalla, y archivos de hasta 192 MiB (texto), 256 MiB (CSV y PDF) o 64 MiB (Word y Excel). Un documento grande se publica por partes que se pueden interrumpir, y uno ilegible ya no detiene a los demás. Funcionamiento, medición, compatibilidad y límites en [alimentación de gran volumen](F7_CARGA_GRAN_VOLUMEN.md). El tope por documento es de 100.000 fragmentos.

## Bloque 4 construido y validado localmente

La búsqueda usa como máximo la memoria para vectores que se configure (256 MiB por defecto) y lee el resto del disco, con los mismos resultados. Con 300.000 fragmentos, una consulta híbrida pasa de 3,5 s a 49 ms. Diseño, medición y límites en [búsqueda con memoria acotada](F7_BUSQUEDA_MEMORIA_ACOTADA.md). Falta medir con preguntas revisadas y vectores reales.

## Bloque 5 construido y validado localmente

La memoria del equipo guarda hallazgos, tareas, decisiones y correcciones a documentos, con evidencias e historial, en pantalla y por MCP con `consultar-contexto` y `actualizar-contexto`. Lo relacionado con una pregunta llega con su respuesta, un hallazgo comprobado pasa a «por revisar» si cambia su evidencia y una corrección se cierra al publicar el documento corregido. Un cambio sobre una revisión antigua no se guarda y devuelve la actual. Lo que escribe un agente se propone y no cuenta hasta que alguien lo aprueba; se puede volver a cualquier revisión, y una consulta resume por dónde retomar. Uso, permisos y límites en [memoria del equipo](F7_MEMORIA_EQUIPO.md). Queda pendiente consultar desde ella el análisis de código.

## Bloque 6 construido y validado localmente

Pantalla de uso y mantenimiento, memoria para vectores configurable, respaldos de hasta 400.000 archivos y bibliotecas de hasta 100.000 documentos, con ensayos de 20.000 y 100.000. Mediciones y límites en [operación y escala](F7_OPERACION_ESCALA.md). Quedan pendientes el adaptador PostgreSQL, que espera a que se defina la paridad contractual, la limpieza de versiones antiguas en índices de más de 32 MiB y los ensayos con un modelo real.
