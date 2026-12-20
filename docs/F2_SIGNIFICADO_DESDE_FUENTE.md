# F2: preguntar por una etiqueta de negocio respaldada por fuente

Este corte complementa [las relaciones por identificador](F2_RELACIONES_PROPUESTAS.md).
Una pregunta en español puede usar el significado **declarado explícitamente** en
`FIELD ... AS DECIMAL LABEL "..."`, aunque el campo técnico tenga un nombre opaco.
No añade traducciones/sinónimos fijos de un producto ni usa un modelo.

## Contrato de ingeniería

`source-label-relation/1` admite un subconjunto estático: temp-tables globales y
escalares en la misma unidad física, etiqueta literal, DATASET nominal declarado
con las dos tablas y acumulador local cerrado ya reconocido. Operando numérico,
destino decimal, sin buffers alternos, LIKE/EXTENT o etiqueta ambigua. No resuelve
includes, clases, instancias runtime, macros, asignaciones dinámicas ni activación.
Máximo 32 unidades visitadas de 64 KiB; rangos originales de hasta 8 KiB.

Reutiliza los `LABEL` ya extraídos por el analizador estructural y verifica su
literal contra los bytes originales de la declaración, nombre/tipo de campo y
huella. Conserva perfil, snapshot, generación, condición, operando, destino y citas.
El nombre proviene de la fuente, no de la pregunta. La etiqueta es **alias propuesto**,
no definición comercial aprobada. Excepción y validez siguen Unknown.

Se prepara/materializa en el flujo de hipótesis existente, sin formato nuevo de
estado ni reinterpretación de resultados históricos. Los nuevos candidatos
requieren un binario que admita esta evidencia LABEL; no se promete que un
binario anterior valide los nuevos planes materializados. No hay migración ni
materialización automática al arrancar o abrir la Web.
Al consultar se reconstruye
el candidato canónico desde fuente actual y se compara el paquete entero. Un
alias/efecto manual distinto no obtiene autoridad por compartir evidencia.
Revalida huellas antes de preparar y al terminar la lectura. La Web comprueba
el permiso por fuente y perfil/generación antes y después; no importa ni publica
hipótesis al abrir el panel.

La resolución usa palabras de la etiqueta fuente y una intención acotada
con objeto completo, no una mención del total como base de otra operación;
[frontera bilingüe y falso positivo corregido](F2_FRONTERA_INTENCION_Y_PENDIENTES.md).
Las formas reconocidas incluyen
`calcula/obtiene/acumula/compone`, normalizando artículos y acentos. No promete
paráfrasis o equivalencia semántica general. No usa el identificador como sustituto
de significado. Sin etiqueta/forma admitida: Unknown / NoSourceMeaningEvidence;
sin materialización: MeaningNotFrozen. No se inventa cero ni verdad comercial.
Dos relaciones o declaraciones con la misma etiqueta exigen revisión, incluso si
sólo una tiene fórmula clasificada. Nunca elige autoridad ni sobrescribe propuestas.

## Entrada soportada

```text
rules meaning-prepare --state STATE --dossier DOSSIER
hypothesis run --state STATE --plan PLAN
rules meaning-show --state STATE --dossier DOSSIER --package PACKAGE --question "PREGUNTA"
```

Congelar el paquete antes de redactar la pregunta. En la Web: **Código → Expedientes
de candidatos de ingesta → Abrir expediente → Relaciones por etiquetas de fuente**.
No se añadió otra pantalla. Es una consulta determinista en ese panel; **no es
una respuesta generativa en Consulta/Preguntar**. El resultado/citas anteriores se
limpian al cambiar la pregunta; revocación impide volver a abrir la evidencia.

El arnés `Rag.Abl.ReceiverScopes.Tests` separa `meaning-prepare NEW_ROOT` de
`meaning-check ROOT`: escribir `questions.json` sólo después del congelado. Casos
propios: positivo con campo `x9`, otra etiqueta/campo `z7`, sin etiqueta, firmas de
fuente incompletas, propuestas contrapuestas y etiqueta duplicada en un campo sin
fórmula. Incluye modificación del original, paquete/alias manual ajeno, perfil
obsoleto, reinicio, cancelación y el Edge compartido `edge ROOT`. Son fixtures
sintéticos de desarrollo; no ejecución AVM, datos empresariales o reserva ciega.

## Separación de EVA-019

| Grupo | Fuente/referencia | Uso permitido |
| --- | --- | --- |
| Desarrollo de este corte | Código ABL propio y LABEL explícito; controles de fuente y UI | Ajustar y probar este subconjunto, nunca medir aceptación reservada |
| Desarrollo público conocido | ProDataSet Progress/Sports2000 y referencia nativa sellada ya reproducida | Regresión; está contaminado para una reserva |
| `_convert.p` ya inspeccionado | Fuente pública fijada y documentación, sin ejecución del módulo completo | No ciego; no sustituye fuente+resultado nativo independiente |
| Reserva futura ajena a la implementación | Fuente pública por SHA/licencia, perfil/entradas y resultado independiente verificado en ejecución | Sólo después de admisión y protocolo congelados contra un commit objetivo |

No hay una reserva admitida en este corte. `_export.p` sigue siendo metadato de
candidato, sin fuente/perfil/resultado ejecutado; no se promociona a reserva por
tener un SHA. Para EVA-019 el expediente separado debe fijar **fuente y resultado
verificado en ejecución**, versión del AVM, esquema, PROPATH/defines/encoding,
entradas, casos positivos/ausentes, hashes y custodia independiente antes de ver
salidas del RAG. El índice de descubrimiento excluye referencia, explicación,
preguntas y esperados. Tras evaluar un commit fijo no se ajusta sobre esa muestra
para llamarla ciega otra vez. Matching/umbrales pendientes no se inventan.

**DES-014 continúa parcial:** queda probado el puente etiqueta explícita → propuesta
congelada → pregunta sin identificador → cláusulas/citas o abstención. Falta
ingeniería para significado no declarado, perfiles/includes y desambiguación más
general. EVA-019 y la adjudicación de los 19 ACE son aceptación separada; esta
suite no los cierra ni exige volver a pedir corpus corporativo.
