# F2: relaciones propuestas desde cláusulas admitidas

Reutiliza hipótesis/contrastes existentes; no aprueba una regla ni modifica el
expediente estático. Tras descubrimiento e importación runtime `/3`, sin pregunta:

```text
rules observed-hypothesis --state STATE --admission ID --packet PACKET
hypothesis run --state STATE --plan PLAN
rules observed-query --state STATE --package PACKAGE --packet PACKET --question "How is the Order Total calculated?"
```

Subcomandos del CLI existente. Congelar el paquete antes de formular la pregunta.
La Web lo muestra en Código → Expedientes de candidatos de ingesta → Abrir
expediente → Abrir candidatos condicionados. Abrir no crea ni aprueba propuestas.

El concepto conserva el destino; el alias sólo separa palabras de su identificador
compuesto (`OrderTotal` → `Order Total`). Un nombre simple/opaco no recibe alias.
No traduce ni deduce significado comercial. La relación proyecta selección,
campo almacenado acumulado y destino desde cláusulas admitidas; no inventa
`Qty × Price`, cifras, excepciones, vigencia ni activación general. Excepción y
validez siguen Unknown. `conditioned-hypothesis/1` reconstruye propuesta/selección
exactas al cargar; no presta esta evidencia a una hipótesis manual arbitraria.
Comprueba otra vez las huellas antes de guardar y al consultar.

La consulta resuelve alias léxico e intención acotada de acumulación
exigiendo que el concepto sea el objeto completo de la pregunta; no basta
mencionarlo como base de otra regla. Véase la [frontera bilingüe](F2_FRONTERA_INTENCION_Y_PENDIENTES.md).
Las formas admitidas incluyen
(`calcula/acumula/compone`, `calculated/accumulated/combined/comprises`) y proyecta
la relación congelada, sin text-search ni generador. No es un intérprete general,
traducción ni recuperación semántica. Nombre solo, concepto ajeno o intención
no soportada se abstienen; no se cuentan como prueba de DES-014/EVA-019. La Web
revalida fuente/perfil/generación/permisos y limpia respuesta/citas anteriores.
Ambigüedad/contraste no elige autoridad. Los contrastes existentes siguen
TechnicalReviewPending; el fixture propio preserva propuestas con mismo destino
y operandos distintos, no prueba un clasificador general de contradicciones.

El runner ProDataSet sella `public-discovery-input/1` y rechaza entradas fuera de
seis archivos fuente/esquema. Excluye páginas explicativas del proveedor, informes,
explicaciones guardadas, preguntas y respuestas esperadas; conserva identificadores
ABL. El oráculo nativo permanece fuera del índice con la misma huella. Sports2000
es desarrollo conocido, no reserva.

Segunda muestra localizada: [`_convert.p`](https://github.com/progress/OpenEdge_Retired_Products/blob/53f0417cdb97c24497f77d0fd89b44440a4b55d6/adetran/abl/adetran/common/_convert.p),
commit `53f0417cdb97c24497f77d0fd89b44440a4b55d6`, blob
`8f8aeeec0f6e0b1a09c7e75b40fb4d9d88703b9c`,
[Apache-2.0](https://github.com/progress/OpenEdge_Retired_Products/blob/53f0417cdb97c24497f77d0fd89b44440a4b55d6/LICENSE).
La [referencia de CODEPAGE-CONVERT](https://docs.progress.com/bundle/abl-reference/page/CODEPAGE-CONVERT-function.html)
es independiente del parser, pero no sustituye ejecución 11.7 ni referencia
adjudicada del módulo completo. Usa esa función y una dependencia de interfaz,
fuera de la forma acumuladora. No se ejecutó/redistribuyó el donante ni se ajustó
el analizador para hacerlo pasar.

**EVA-019 pendiente:** fuente/explicación ya inspeccionadas por el implementador;
no son reserva ciega. Falta referencia independiente sellada del módulo completo
y protocolo adjudicado. El recibo fija protocolo bloqueado antes de evaluar,
commit objetivo y motivo, sin evaluación ni umbrales inventados. Cualquier prueba
de esta fuente será no ciega. Para reserva se necesita otra muestra pública no
usada para ajustar, con referencia sellada separadamente antes de ver resultados;
no se exige módulo corporativo para este hito.

En `Rag.Abl.ReceiverScopes.Tests`: `observed-rules NEW_OUTPUT NATIVE REPLAY`,
`observed-hypotheses NEW_OUTPUT NATIVE REPLAY`, `instances-callback NEW_OUTPUT
NATIVE REPLAY`, `edge REPLAY`. Recibo local con resultados/capturas; corpus fuera
de Git. Sólo se cubre una pieza de ingeniería de **ACE-DES-014**. Ninguno de los
19 ACE se adjudica completo. El siguiente bloqueo es el significado no contenido
en identificadores/cláusulas y su contraste reservado; no se cierra cambiando
Partial a Complete ni con otra búsqueda literal.
