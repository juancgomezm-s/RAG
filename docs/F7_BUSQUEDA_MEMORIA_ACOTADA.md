# Búsqueda con memoria acotada (bloque 4)

La búsqueda de una biblioteca indexada ya no necesita todos sus vectores en memoria ni lee el texto de todas las coincidencias. Da los mismos resultados que antes, con un límite de memoria que se puede elegir. Las bibliotecas del formato anterior no cambian.

## Qué cambia

- **Memoria para vectores.** 256 MiB por defecto para todas las bibliotecas abiertas del proceso. Se cambia en **Configuración › Recursos**, o al arrancar con `--vector-memory-mib` o `RAG_VECTOR_MEMORY_MIB` (de 0 a 65536). Lo que no cabe se lee del disco en cada consulta, con el mismo resultado; el límite solo cambia el tiempo.
- **Palabras frecuentes.** Una consulta con palabras muy comunes tardaba segundos porque se leía el texto de cada coincidencia. Ahora el índice de texto dice qué fragmentos tienen cada palabra y solo se lee el texto de los finalistas.
- **Total de coincidencias.** Ya no se detiene en 200.000. La búsqueda se marca como limitada solo si hay que examinar más de 200.000 finalistas.
- **Publicar no detiene las consultas.** Mientras se prepara una publicación, se sigue consultando la anterior.

## Cómo funciona

**Copia por bloques.** Los vectores int8 se copian, ordenados por documento, a `document-library/vector-blocks/<biblioteca>.sqlite`. Una publicación nueva solo añade los bloques de sus versiones nuevas. Todo sale del índice: si el archivo falta, está dañado o quedó de otra época, se vuelve a crear, y mientras tanto se lee el índice. También se puede reconstruir desde [Uso y mantenimiento](F7_OPERACION_ESCALA.md). Por eso no entra en los respaldos ni en la exportación portable, y un binario anterior lo ignora.

**Orden.** Cada fragmento publicado tiene una posición fija: identificador de la versión y número de fragmento. Con ella se resuelven los empates. La parte de texto ocupa un byte por fragmento durante la consulta. La parte vectorial recorre los bloques int8 y reordena los mejores con el coseno exacto en float32, como antes.

**Citas y permisos.** No cambian: se excluyen los documentos sin acceso antes de ordenar, y cada cita se comprueba contra su original.

## Medición

Windows 11, 16 GiB, datos sintéticos de 768 dimensiones, mediana de 12 consultas. «Anterior» carga todos los vectores en memoria.

| 300.000 fragmentos | Anterior | 256 MiB | 64 MiB | 0 MiB |
| --- | --- | --- | --- | --- |
| Vectorial | 14 ms | 9 ms | 65 ms | 85 ms |
| Palabras raras | 47 ms | 7 ms | 2 ms | 2 ms |
| Palabras comunes | 4.213 ms | 60 ms | 57 ms | 55 ms |
| Híbrida | 3.490 ms | 49 ms | 101 ms | 123 ms |
| Memoria que se conserva | 330 MiB | 253 MiB | 92 MiB | 29 MiB |

| 100.000 fragmentos | Anterior | 256 MiB |
| --- | --- | --- |
| Vectorial | 6 ms | 6 ms |
| Palabras comunes | 1.591 ms | 21 ms |
| Híbrida | 1.192 ms | 20 ms |

En cada tamaño, los resultados de todas las variantes tienen la misma huella. La primera preparación de 300.000 fragmentos tardó 50 s con el disco ocupado por otro ensayo; al abrir de nuevo, 2 s (35 s antes). La copia ocupa 240 MiB junto a un índice de 2,2 GiB.

## Validación local

.NET 10 Release, sin GitHub Actions ni Internet, con proveedores de prueba.

| Comprobación | Resultado |
| --- | --- |
| Suite propia: igualdad con la referencia en 780 consultas con límites de 256, 1 y 0 MiB, copia dañada o ausente, solo lectura, concurrencia, poda y cancelación | 36 |
| Índice, incluida la escala de 20.000 documentos y 200.000 fragmentos | 161 |
| Regresión de publicación, migración, generaciones, retención, respaldo, recuperación, catálogo, cargas, formatos, conectores y MCP | 32 suites sin fallos |
| Pantallas de producto en Node y publicación durable en Edge | Completas |

## Límites

- **Palabras pegadas a signos.** El índice de texto une algunas palabras a un signo («m²», acentos descompuestos). En consultas con ellas, 14 de 249 dieron otro orden o total de texto. Lo devuelto sigue siendo exacto.
- **Sin medir:** un millón de fragmentos. El ensayo se detuvo porque llevaba más de media hora creando el corpus y saturaba el disco. Tampoco se midió la calidad con preguntas revisadas por personas ni con vectores reales: lo comprobado es que el orden es el mismo que daba la búsqueda anterior.
- El tope de documentos por biblioteca no lo cambia este bloque, sino el [bloque 6](F7_OPERACION_ESCALA.md).
