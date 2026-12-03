# F7-H6: primer corte de capacidad documental

Modo **optativo `external-v1`**, únicamente para un estado documental nuevo y vacío. Admite hasta **32 documentos** en una biblioteca desde Documentos → Añadir documentos → Publicar → Preguntar. No migra la biblioteca existente ni modifica sus perfiles o sus índices. El modo se conserva en el estado; quitar el argumento al reiniciar no reduce una biblioteca ya creada.

## Qué limitaba ocho documentos

No era un límite de la vista ni solamente del lote. El scanner de biblioteca y el validador del manifiesto rechazaban la novena entrada; el índice híbrido y su contexto admitían ocho resultados de corpus. Cada documento de biblioteca constituye un corpus. Además, los vectores se serializaban dentro del mismo `workspace.json` que los metadatos. Aumentar solo un número dejaba estas otras fronteras y el crecimiento del archivo de estado sin resolver.

En el nuevo modo, `document-library/indexes/ID/SHA256.json` guarda el índice inmutable. La publicación mantiene únicamente una referencia con biblioteca, longitud, hash del archivo y hash lógico del índice. Se verifica tamaño, hash y correspondencia con los documentos/fragmentos publicados antes de usarlo. Se escribe y verifica antes de sellar la publicación, mediante temporal y movimiento en el mismo directorio, sin sobrescribir índices sellados. Una cancelación o fallo conserva la publicación anterior; puede quedar un archivo aún no referenciado, que cuenta para la cuota. No se elimina automáticamente.

El índice nuevo declara `document-hybrid-library/2`. El motor de ranking/contexto admite su selección acotada de 32 corpus. Los contratos generales antiguos siguen limitados a ocho; las identidades de documentos, versiones, fragmentos y citas conservan sus reglas. El filtro de acceso se aplica antes de reconstruir el índice visible y se vuelve a comprobar al abrir citas e imágenes.

## Límites efectivos

| Límite | Biblioteca existente | Estado nuevo `external-v1` |
|---|---:|---:|
| Documentos en la carpeta/biblioteca | 8 | 32 |
| Archivos por carga/paso de ingesta | 8 | 8 |
| Bytes del original por archivo | 1 MiB | 1 MiB |
| Fragmentos globales del índice | 1.024 | 1.024 |
| Componentes vectoriales globales | 262.144 | 262.144 |
| Texto UTF-8 reunido por el índice externo | — | 1 MiB |
| Archivo de índice externo | — | 8 MiB |
| Índices retenidos por biblioteca, incluidos temporales | — | 128 archivos / 64 MiB |

La cantidad efectiva de fragmentos también depende de las dimensiones del proveedor: con 1.024 dimensiones caben como máximo 256 fragmentos. No se recortan documentos para aparentar una publicación completa. Al exceder un presupuesto se informa el motivo y se conserva la última publicación válida. Documentos muestra capacidad total, lugares restantes y el límite separado de cada carga. El servidor comprueba los límites independientemente de la pantalla.

## Activación y compatibilidad

El operador crea una carpeta fuente y un estado nuevos y proporciona un perfil de embeddings autorizado. El argumento se añade al arranque habitual:

```text
Rag.Web.exe --state ESTADO-NUEVO --source CARPETA-NUEVA --library catalogo --manage-library true --library-storage external-v1 --provider PERFIL-AUTORIZADO --python PYTHON-DOCLING --worker WORKER-EXTRACT --ui product --port PUERTO-LOOPBACK-LIBRE
```

La aplicación rechaza activar el modo sobre un estado ya usado, aunque se intente usar otro ID de biblioteca. Una biblioteca legada mantiene su formato y capacidad de ocho. No hay migración ni conversión inversa automática. Las versiones antiguas de la aplicación no entienden el formato nuevo: conservar esta versión para reabrir o restaurar ese estado de ensayo. Una vuelta al programa anterior debe usar su estado anterior, nunca el nuevo. No cambiar 5079 ni reutilizar la biblioteca de trabajo para probarlo.

## Prueba reproducible

Ver [el arnés](../tests/Rag.Library.Capacity.Tests/README.md). Usa solo fuentes generadas por código propio. Core cubre 32 documentos, lotes, recuperación, reanudación, citas, audiencias/revocación, exceso de capacidad, integridad y cuota del índice, biblioteca legada independiente y respaldo que incluye el índice externo. La instalación desechable arranca el ejecutable autocontenido publicado en un directorio propio, con Docling ya instalado y embeddings de hashing sintéticos. Edge ejerce el recorrido normal, PDF con ilustración roja/página 2, consultas más allá del octavo documento, reinicio y rechazo del documento 33.

La prueba detectó una carrera real: una carga podía empezar mientras la vista previa ocupaba la puerta de operaciones y recibía 429. Documentos reserva ahora sus controles durante la vista previa, carga, publicación y cambio de visibilidad; conserva los archivos elegidos si falla la carga. La regresión retiene de forma determinista la vista previa y comprueba los controles antes de liberarla, sin relajar la autorización ni la puerta del servidor. El panel de operaciones reconoce también la referencia del índice externo; sigue informando metadatos, sin afirmar que haya probado físicamente el índice.

Comprobación del 3-dic: compilación/publicación Release correctas; 29/29 controles Core, 23/23 en Edge instalado a 1440 × 1000, 7/7 del controlador de instalación/reinicio, 72/72 de la regresión heredada y 14/14 Node. Se inspeccionaron también las capturas de la aplicación. La instalación es desechable en esta misma máquina con dependencias ya presentes; no acredita otro equipo limpio, móvil ni un corpus real. Los resultados y capturas locales quedan bajo `artifacts/f7-capacity-20261203`, fuera de Git.

## Lo que no cierra este corte

F7-H6 sigue **parcial**. Falta migración reversible de bibliotecas existentes, almacenamiento paginado de todos los metadatos/textos (todavía usan el workspace de staging), consultas que no carguen el índice completo y política de retención/compactación de índices. No amplía el tamaño de cada archivo ni las cuotas de los conectores, ZIP o snapshots externos; no demuestra escala empresarial ni calidad semántica. No cambia ACL, fuentes reales, MCP en red ni criterios de aceptación F2.
