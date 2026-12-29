# Plan de escalabilidad y memoria de proyectos

Objetivo de Juan: eliminar las cuotas artificiales que obligan a dividir bibliotecas o cargas y permitir que la plataforma documental, el conocimiento de código y la memoria de equipos crezcan juntos. Los límites de operación responden a recursos, formato y configuración verificables. El núcleo sigue siendo C#/.NET 10. Se integran incrementos completos en Main después de las pruebas locales.

## Situación de partida

SQLite ya guarda versiones, fragmentos, búsqueda textual FTS5 y vectores; la publicación indexada es incremental, durable y recuperable. Existe migración del formato legado con respaldo y verificación. El ensayo anterior llega a 15.000 documentos sintéticos; 20.000 quedaron incompletos por presión de memoria. El máximo técnico de 50.000, el límite de 1 MiB por archivo y el manifiesto todavía residente en `workspace.json` son pendientes reales. Véanse [capacidad](F7_H6_CAPACIDAD.md) y [migración](F7_MIGRACION_BIBLIOTECA.md).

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

Los ocho archivos por petición HTTP permanecen como tamaño interno de transferencia. El límite total de 50.000 y 1 MiB por archivo siguen vigentes hasta construir y validar los bloques siguientes. Se mantiene la instancia de pruebas activa durante el desarrollo.

## Bloque 2: primer incremento del catálogo transaccional

El [catálogo SQLite versionado](F7_CATALOGO_TRANSACCIONAL.md) migra los manifiestos y estados documentales mediante un cambio de referencia durable y recuperable. La pantalla Documentos consulta una página en SQL sin reconstruir todo el manifiesto. En 15.000 documentos sintéticos de metadatos, el pico residente mediano de esa consulta se reduce aproximadamente 64 % y las asignaciones gestionadas aproximadamente 71 %. Este ensayo no acredita la ingesta de 15.000 documentos reales ni la recuperación vectorial; la conversión es explícita, conserva el respaldo anterior, y los caminos genéricos de estado/publicación aún se deben perfilar y acotar antes de retirar los límites. No se modifica el despliegue activo.
