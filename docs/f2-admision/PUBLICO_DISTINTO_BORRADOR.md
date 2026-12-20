# F2: protocolo propuesto para un corpus público distinto

Fecha: 2026-12-20. **Borrador no aprobado; no es una reserva admitida ni una medición.**
Separa la regresión conocida de la confirmación independiente. No requiere datos
corporativos. Reutiliza [las plantillas y el preflight existentes](README.md),
`hypothesis-evaluation/1` y la [matriz de los 19 ACE](../F2_ESTADO_19_ACE.md),
sin sustituir sus criterios ni llamar aceptación a una prueba de laboratorio.

Siguiente paso práctico: [minuta y ensayo seco del preflight público](MINUTA_PREFLIGHT_PUBLICO.md),
con complemento `/3` explícito para declarar exposición, referencia nativa y actas.
El SHA de la candidatura sigue sin ser una referencia AVM ni una admisión.

## Fuente candidata congelada, todavía no admitida

Repositorio público: [Progress ADE](https://github.com/progress/ADE).
Etiqueta consultada mediante la API de metadatos: `v11.7.22.0`.
Commit objetivo: `a199adc18d989080cb702654214ac252ea7de1b7`.
Entrada candidata: `adetran/common/_export.p`, blob Git
`64708056ff9e5231b5adfecfd4d314e490d5c6b6`, 1.008 bytes.
[Enlace fijado](https://github.com/progress/ADE/blob/a199adc18d989080cb702654214ac252ea7de1b7/adetran/common/_export.p).
El árbol de la API no estaba truncado. Se consultaron sólo metadatos de esa
entrada; no su cuerpo, dependencias, resultados esperados ni explicación.

La ficha LICENSE de ese commit tiene blob
`dd0666e6947fe8febcc988d900a741045e744026`, 58.153 bytes: comienza con Apache 2.0
y contiene también avisos/términos adicionales. **No se redistribuye fuente en
este corte**; el custodio debe revisar la aplicabilidad por archivo y conservar
avisos antes de preparar una muestra. La etiqueta 11.7.22 no acredita
compatibilidad con el AVM local 11.7.0 ni ejecución sin GUI, base o dependencias.
Si esas condiciones no se pueden satisfacer de modo aislado y autorizado,
rechazar la candidatura antes de evaluar; no reconstruirla para obtener un pase.

Este congelado identifica una candidatura, no prueba representatividad ni
independencia. `_export.p` ya figuraba como metadato candidato; debe declararse
esa exposición al custodio. Excluir del grupo de confirmación todos los archivos,
variantes y resultados que el implementador ya haya usado, entre ellos el
ProDataSet Sports2000, `_convert.p`, Customers.cls y el benchmark Odoo de puntos.
No convertir este mismo expediente de desarrollo en EVA-019 por renombrarlo.

## Secuencia y separación antes del primer resultado RAG

1. Custodio distinto del implementador revisa admisibilidad/licencia y delimita
   entradas, dependencias y exclusiones del commit fijado. Si un solo archivo no
   cubre una dimensión, anota **no cubierto**, sin inventar un denominador.
   Registra todos los archivos efectivos y sus SHA-256, incluido cada include.
2. En dos carpetas locales de ensayo separa **fuente admisible** y **referencia
   privada de evaluación**. Sólo la primera entra al snapshot. Nunca indexar
   informes, documentación explicativa, preguntas, esperados, resultados AVM o
   narrativas del custodio. No descargar/ejecutar scripts del donante por defecto.
3. Congelar perfil real: build/hash AVM, plataforma y sensibilidad de nombres,
   encoding/collation, PROPATH ordenado, defines, catálogo estructural y hashes,
   bases/alias lógicos sólo cuando se acrediten, entradas y límites autorizados.
   Sin cadenas de conexión, credenciales o rutas personales en el recibo público.
4. El custodio fija referencia por caso **antes de ver resultados RAG**:
   Condition/Effect/Exception/Scope/Validity, concepto/alias si sustentado y citas
   originales. PREPROCESS/XREF acreditan compilación/procedencia; el resultado
   ejecutado independiente acredita sólo su camino e instancia. Si no se puede
   ejecutar de forma segura, no afirmar que existe esa referencia.
5. Completar y acordar `protocolo.template.json`, hoja de perfil y hoja de
   referencia. Fijar commit RAG, variantes, semillas/modelos si aplican, recursos,
   intentos y reglas continuar/corregir/detener antes de la campaña. Una variante
   modificada requiere campaña nueva; preservar fallos, cancelaciones y abstenciones.
6. Ejecutar el preflight existente en seco, sin inferencia sobre la reserva.
   Custodiar hashes/fecha de fuente, referencia y protocolo; la mera presencia
   de un hash aportado por la misma fuente mutable no demuestra independencia.
7. Congelar candidatos del producto **antes de redactar la pregunta**; preguntar
   por la ruta soportada de Preguntar y abrir citas originales. Separar salida
   determinista, propuesta estática y activación observada de respuesta generativa.
   Adjudicar con referencia segregada; no ajustar contra confirmación ni repetir
   hasta aprobar. Una discrepancia se versiona y conserva, no reescribe el esperado.

## Correspondencia con los criterios existentes

No se redefine el CSV original de aceptación (SHA-256
`3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44`).

| Criterios | Evidencia que el protocolo debe exigir, sin declarar un pase |
| --- | --- |
| DES-003, DES-005, DES-008 | Inventario de entradas/exclusiones; símbolos, referencias e includes contrastados con fuente/perfil efectivo y referencia independiente. |
| DES-006, DES-007, DES-010, DES-011, DES-013 | Cadenas y fronteras de contexto, excepciones/orden y destinos que el corpus efectivamente exija; Unknown/Partial cuando no estén acreditados. |
| DES-009, DES-012, DES-017 | Reanudación, límites, cancelación, cambios de hechos y alcance adjudicados; no confundir recorrido cerrado con convergencia semántica ni null con cero. |
| DES-014 | Concepto/alias/relación sustentado, registrado antes de preguntar, no sugerido por pregunta/oráculo; conflictos y revisión separados de aprobación. |
| SEG-027 | Análisis de texto separado de ejecución autorizada; ninguna ejecución automática del donante desde Web. |
| EVA-013, EVA-014 | Corte representativo congelado y referencia independiente segregada; registrar exposición previa y responsables. |
| EVA-015, EVA-016 | Matching por siete dimensiones y denominadores de inventario/detección/resolución/flujos separados; no extrapolar recall a todas las reglas. |
| EVA-018, EVA-019 | D4 acordado antes de medir y muestra de confirmación distinta, contra variante fija; conservar todos los intentos y variación. |

## Decisiones que siguen vacías

Las siete dimensiones existentes son Rule, Condition, Effect, Exception, Scope,
Validity y Evidence. Reutilizar sus fórmulas, matching y tratamiento de duplicados,
Unknown/null, Pending y resultados fallidos. No inventar umbrales nuevos.
La [D4 de puntos](puntos/D4_PROPUESTA_20261219.md) es una propuesta nueva **no
aprobada**, no un acuerdo transferible a esta muestra. Los mínimos adjudicables,
umbrales por dimensión, volumen, presupuesto, matching semántico, responsables y
decisión continuar/corregir/detener siguen por acordar explícitamente.

Faltan admisión/licencia por archivo, dependencias compatibles, referencia nativa
independiente, representatividad y separación del custodio, protocolo/D4 acordado
y commit/variantes finales. No se ha leído/ejecutado esta muestra ni se ha medido
una reserva. Este borrador prepara el trámite; no cierra DES-014, EVA-019 ni F2.
