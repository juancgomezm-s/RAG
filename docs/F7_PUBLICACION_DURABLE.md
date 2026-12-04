# Publicación indexada durable

La pantalla Documentos conserva un trabajo de publicación por biblioteca indexada. Un reinicio no pierde su lote, opción de visibilidad ni fase. **Reanudar publicación** retoma ese trabajo con autorización actual; abrir la pantalla o consultar el avance no inicia trabajo. **Cancelar publicación** es distinto de cerrar la pestaña o dejar de esperar la respuesta HTTP.

## Contrato

El diario `library-product-publish/1` vive dentro del estado con checksum y sustitución atómica de `WorkspaceStore`, no en un archivo aportado por el cliente. Conserva ID generado en servidor, plan, huella del conjunto de archivos, perfil declarado y espacio efectivo seleccionado, listas relativas del lote, revisiones de mantenimiento/acceso, generación anterior, publicación sellada, fase y estado final de las fichas. No guarda texto de documentos, preguntas, credenciales, tokens ni rutas absolutas adicionales. Sólo se conserva el último trabajo de cada biblioteca; el diario tiene tope propio de 16 MiB dentro del límite existente del estado.

Fases: registro → sincronización → preparación de fichas → completo. Los lotes de registro avanzan el mantenimiento y el diario en una misma actualización. El estado de sincronización existente y el índice reutilizan las versiones ya extraídas y sus vectores; el diario no implementa otro índice ni vuelve a conceder acceso al reanudar.

El sello de la publicación, la visibilidad elegida para documentos realmente nuevos y el comprobante de esa aplicación se guardan **en la misma sustitución de estado**, bajo el bloqueo de acceso existente. La publicación SQL puede quedar preparada antes; hasta guardar el manifiesto, la publicación anterior sigue siendo la vigente. Una caída posterior al sello sólo deja pendiente la preparación/confirmación de fichas. Los informes de figuras ya guardados conservan su vínculo a versión y publicación y se reutilizan mediante el mecanismo existente.

La comparación no se basa sólo en una ruta o en un ID de manifiesto: exige documentos/versiones exactos, perfil, espacio efectivo y generación monotónica. Volver de A a B y después a un manifiesto A equivalente no reactiva un trabajo anterior.

## Revocación y autorización

- Una modificación explícita del acceso o audiencias avanza la revisión de acceso indexada, incluso si se vuelve a solicitar un estado ya denegado. Si ocurre antes del sello, el trabajo no puede aplicar su concesión anterior y exige revisión.
- Después del sello nunca se repite la concesión. Revocar durante una interrupción conserva la denegación al reanudar; preparar fichas vuelve a verificar acceso. La respuesta de progreso calcula la visibilidad actual, sin presentar una concesión histórica como permiso vigente.
- Contribuidores pueden ver/controlar trabajos de su biblioteca. Si la opción original concede visibilidad, reanudar/cancelar exige administrador actual. Lectores y anónimos no acceden al diario ni a esos controles. El servidor conserva los controles de origen y JSON existentes; el cliente envía únicamente el ID esperado, no un nuevo lote, perfil u opción.
- El diario tiene la protección y privacidad del almacenamiento de despliegue. Sus directorios y archivos deben restringir escritura a los operadores autorizados. El checksum detecta daño accidental; **no** sustituye permisos del sistema ni protege contra quien ya puede editar y volver a sellar todo el estado.

Una concesión nueva requiere un nuevo plan confirmado y autorización; no es un replay del trabajo anterior. El cambio no convierte permisos de la Web local sin identidad en separación de usuarios: ese modo sigue limitado a loopback.

## Interrupciones, fallos y concurrencia

El productor mantiene una concesión exclusiva de archivo por biblioteca usando el patrón de bloqueos local existente. El SO la libera al terminar el proceso. La lectura de fase y propiedad del productor ocurre bajo el mismo bloqueo del estado, evitando confundir una confirmación recién terminada con una interrupción. Un segundo proceso no toma el trabajo mientras el primero conserva su concesión. Bibliotecas distintas conservan diarios separados; siguen compartiendo las exclusiones de sincronización ya existentes. Una contención puede dejar un fallo reanudable; no promete paralelismo ilimitado.

La cancelación confirma un estado durable que impide el sello posterior. En el mismo proceso cancela también el token del productor; desde otro proceso se comprueba en puntos acotados, antes/después de lotes de embeddings y durante el recorrido. Un extractor/proveedor ya en vuelo conserva su timeout existente. No se revierte una publicación ya sellada ni se reaplica su visibilidad.

Los errores de trabajo usan códigos/mensajes fijos, sin persistir excepciones con posibles rutas privadas. Se distinguen interrumpido, fallido, cancelado, conflicto y publicación desplazada. Un fallo al confirmar después del sello no oculta que los documentos ya se publicaron. Un fallo antes de guardar el sello conserva la publicación anterior. El estado final de fichas conserva Complete, Partial, Empty, Failed, NoText o AccessRevoked según el resultado real.

## Compatibilidad y límites

Las bibliotecas legadas siguen con publicación síncrona, límite original y sin diario; no se convierten a SQLite. La versión nueva lee estados anteriores sin estos campos. Una biblioteca indexada escrita con las extensiones requiere esta versión para seguir operándola: los lectores antiguos rechazan campos desconocidos. Para una vuelta a un binario anterior, detener productores y restaurar una copia consistente compatible, conservando/conciliando cualquier escritura posterior. No borrar el diario ni cambiar el manifiesto a mano para forzar un rollback.

No se añade un servicio de Windows, tarea programada, migración, nuevo proveedor, inferencia, reintento automático al arrancar ni operación por MCP. No sustituye un backup integral, un piloto empresarial ni la aceptación de F2/F6/F7. El caso de corrupción, la persistencia y los procesos se ensayan con estado físico local; no acreditan OneDrive, red, cortes de energía del hardware o múltiples máquinas.

## Pruebas reproducibles

Ver [arnés de durabilidad](../tests/Rag.Publish.Durable.Tests/README.md). Las barreras de ensayo son internas al proceso de pruebas, sin configuración ni rutas de control en el producto. El host de Edge reutiliza rutas y JavaScript reales con fixtures, Docling instalado y embeddings sintéticos. Los rechazos Windows/Bearer se comprueban por separado con middleware real; ese host no es una prueba física de otro equipo.
