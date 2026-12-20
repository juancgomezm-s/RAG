# F2: contraste de los 19 ACE, 5 de diciembre de 2026

Actualización de ingeniería: [FIELD LIKE escalar y diagnóstico de impedimentos](F2_LIKE_ESCALARES.md).
Conserva el dictamen de aceptación por criterio; no convierte el laboratorio en reserva.
El corte de [relaciones propuestas](F2_RELACIONES_PROPUESTAS.md) añade alias léxico
y consulta estructurada de acumulación antes de preguntar; DES-014 sigue parcial
y EVA-019 pendiente. No se adjudica completo ningún ACE por este incremento.

**F2 no aceptada.** Se completó el contraste de ingeniería descrito abajo sobre
Main `09200692e9a5d3b1189383448fd8e0b3c3aec79b`; el cambio añade cobertura, sin
modificar analizadores, umbrales, permisos ni contratos. No se encontró un defecto
de producto en estos casos. Una suite verde no adjudica un criterio completo.

## Fuente de los criterios

Se recuperó en lectura el expediente original local: `PLAN_DESARROLLO.md`,
`F2_CIERRE_19_CRITERIOS_20261115.md`, `F2_PLAN_EJECUCION_ACEPTACION_20261118.md`
y `F2_PREPARACION_ADMISION_SIN_RESERVA_20261120.md`. Los 19 son las filas cuya
fase de aceptación es **F2**, no todos los requisitos que mencionan F2:

- `requisitos_detallados/PRUEBAS_ACEPTACION.csv`, SHA-256
  `3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44`.
- `requisitos_detallados/MATRIZ_REQUISITOS_FASES_PRUEBAS.csv`, SHA-256
  `122de1914438d5d300c3a4b6c7b03a8772b00d1dae6e9351aacf2760a6fb11e1`.

El plan original, líneas 226–229 y 259–262, exige D1 corpus representativo,
D2 perfil efectivo, D3 referencia/custodia independiente y D4 protocolo aprobado
antes de medir. La preparación posterior conserva D4 como propuesta no aprobada;
no se acreditó una aprobación posterior. No se sustituyen valores existentes ni
se establecen valores retrospectivos. Las siete dimensiones del contrato siguen
siendo Rule, Condition, Effect, Exception, Scope, Validity y Evidence.

## Evidencia nueva de ingeniería

Recibo local `artifacts/f2-closure-20261205` (ignorado por Git):

| Control | Resultado | Alcance |
| --- | --- | --- |
| Referencia AVM independiente de retorno de tabla | Pasa: 6 líneas, 60 valores de campos; negativo 0 filas | Copia Sports2000 `-RO -1`, OpenEdge 11.7.0.1388; fórmula de peso contrastada, sin escritura persistente |
| Core retorno/copia/LIKE/includes | 80/80 | Catálogo fijado, citas originales, firma/shape/EXTENT, negativos, historia y presupuesto |
| Core RUN observado | 25/25 | Capturas nativas lines/empty, sesión/hilos, recibo y hashes; QryInfo separado |
| Core RUN VALUE por include | 41/41 | Incluye contraste nativo PREPROCESS/DEBUG-LIST; PROPATH, defines y encoding; selección estática desconocida donde corresponde |
| Nueva verificación de ingesta/evaluación | 54/54 | Fixtures propios A/B/C, guarda/cita, señuelo, vacío, cancelación, obsolescencia, reinicio, denominadores |
| Edge Código → Linaje, retorno | 14/14 | Llamada/formal/real/include, citas, permiso y revocación |
| Edge RUN observado | 18/18 | Destino/retorno por sesión, no mezcla, anclas y acceso |
| Edge includes | 16/16 | Orígenes, citas, revisión/perfil y revocación |

Son **200 controles Core y 48 Edge**, no 248 reglas de negocio adjudicadas.
Edge 158.0.4370.61, 1440×1100; tres hosts efímeros loopback y perfiles propios.
Los seis procesos Web/Edge y los once hijos del laboratorio terminaron; recibos
`closed.json` y nativos lo registran. No se modificó 5079, biblioteca, Ollama o red.
No se probó aquí Preguntar con síntesis empresarial ni TAS/PASOE.

La referencia de tabla se congeló antes del caller y del RAG; la de ramas RUN,
antes del RAG. Parámetros fijados: fuente ASCII, ISO8859-1 interno/stream, Basic
case/collation, defines vacíos, PROPATH aislado y catálogo capturado/pineado.
El hash del AVM es
`42220641518b1ef139a2a9b47231aa1da3af197197305d23199afdd5fcff8a96`.
Los recibos conservan parámetros efectivos y huellas locales; Git no contiene
la base, trazas, fuentes privadas ni valores de registros.

Las primeras ejecuciones de la nueva suite conservaron dos errores del propio
test: `RETURN` produce legítimamente un candidato y la igualdad de un record
con listas deserializadas requiere comparar contenido. Se corrigió el fixture y
la comparación, conservando las salidas previas; no son defectos del producto.
Una invocación inicial del launcher RUN omitió Root y fue rechazada antes de
crear el laboratorio; la invocación completa es la acreditada.

## Matriz por criterio

**Insuficiente** significa evidencia insuficiente para adjudicar el ACE original;
no significa que toda su implementación falle. Ninguna fila se convierte en
Cumple por una prueba sintética. **No cumple** requiere un incumplimiento
reproducido respecto del caso/contrato acordado; no se inventa aquí ese dictamen.

| ACE | Evidencia técnica disponible en este corte | Resultado de aceptación y falta concreta |
| --- | --- | --- |
| DES-003 | Ingesta por entrada; escritor desconectado inventariado y no atribuido | Insuficiente: inventario representativo de entradas/no callers y decisiones de exclusión |
| DES-005 | Símbolos, tipos, firma, llamadas, lecturas físicas/temporales y citas contrastadas con AVM | Insuficiente: aciertos/omisiones por clase, unidad y perfil en muestra anotada |
| DES-006 | Peso → campo temporal → parámetro formal/real, como candidato; AVM contrasta valores por separado | Insuficiente: cadena distribuida representativa con configuración y fronteras adjudicadas |
| DES-007 | Guardas A/B/C y ramas nativas; no se afirman efectos generales | Insuficiente: referencia de excepciones, orden, retries, transacción y rollback del módulo |
| DES-008 | Include físico, PREPROCESS/DEBUG-LIST, homónimos PROPATH y citas correctas | Insuficiente: macros/expansiones exigidas por el perfil y corpus representativo |
| DES-009 | Expediente antes de consultar, replay, reinicio, cancelación, productor obsoleto rechazado | Insuficiente: recuperación/colas y presupuestos adjudicados en el alcance aceptado; no confundir dossier sellado con reanudar una variante |
| DES-010 | Dependencia de llamada/datos y frontera de contexto desconocido | Insuficiente: condicionantes externos y consumidores completos del caso representativo |
| DES-011 | Presupuesto acotado conserva Partial sin éxito vacío | Insuficiente: excepción multinivel reservada y prioridad/profundidad esperadas |
| DES-012 | [Dominio acotado de contextos potenciales](F2_DES012_PROPAGACION.md): asignación nominal con guarda en B, reprocesamiento B→A→C, negativo con igual topología, órdenes, presupuestos y cancelación; expediente `/2` previo a preguntas | Insuficiente: es un control sintético de una clase abstracta, no convergencia semántica general ABL ni ciclo representativo adjudicado; recorrer un grafo no basta |
| DES-013 | RUN literal/dinámico/include; candidatos separados de selección observada, negativos de contexto | Insuficiente: handles, DYNAMIC-FUNCTION y nombres construidos que exija el corpus, o frontera aceptada |
| DES-014 | Candidatos estructurales descubiertos antes de consultar y sin nombre sugerido | Insuficiente: concepto/alias de negocio nuevo contra referencia reservada; A/B/C no es reserva |
| DES-017 | Partial, Cancelled y ausencia en alcance diferenciados; null no se cambia por cero | Insuficiente: cobertura/fuentes/recursos del caso aceptado; no hay denominador global de reglas |
| SEG-027 | RAG analiza texto; ejecuciones AVM sólo mediante launcher propio autorizado y copia `-RO` | Insuficiente: adjudicación del flujo completo de tarea bloqueada/entorno/autorización del alcance original |
| EVA-013 | Código, parámetros y oráculo fijados antes del RAG; muestra declarada conocida | Insuficiente: PoC representativo congelado y referencia segregada; laboratorio conocido no lo sustituye |
| EVA-014 | Consulta AVM independiente del parser para este laboratorio | Insuficiente: custodio/revisor independiente, referencia de reglas/condiciones/excepciones y discrepancias versionadas |
| EVA-015 | Cálculo real por siete dimensiones; evidencia insuficiente separada de recall; denominador desconocido null | Insuficiente: matching y adjudicación de positivos/omisiones representativos; no se publica precisión de laboratorio como calidad empresarial |
| EVA-016 | Inventario y referencias técnicas por unidad/sesión; no se infiere ausencia por captura incompleta | Insuficiente: denominadores separados de inventario, detección, resolución y flujos adjudicados |
| EVA-018 | Sin umbrales, NotConfigured; Failed/Cancelled/NoOutput inmutables conservan denominadores | Insuficiente: aprobación previa de matching, mínimos, umbrales, presupuesto y continuar/corregir/detener |
| EVA-019 | Variantes A/B/C y resultados fallidos conservados como desarrollo | Insuficiente: muestra distinta held-out tras ajustes, todos los intentos y variación; la misma muestra ajustada no es confirmación |

## Insumo mínimo para continuar la aceptación

1. **D1/D2:** un módulo autorizado y sanitizado representativo —el plan propone
   20–50 unidades, procedimientos/clases/includes— y su versión, entradas,
   PROPATH ordenado, defines, encoding, esquema y límites/dependencias efectivos.
   No se necesita TAS para analizarlo estáticamente; la observación sólo se pide
   para los criterios que la requieran y en entorno autorizado.
2. **D3:** custodio/revisor conocedor del módulo que prepare o adjudique la
   referencia independiente sin usar la salida del RAG como respuesta esperada;
   reservar además un recorte distinto para EVA-019. AVM/XREF no reemplaza las
   condiciones y excepciones de negocio ni autentica independencia.
3. **D4:** aceptación previa del protocolo ya preparado, con matching, mínimos,
   umbrales y presupuesto de las siete dimensiones. Abstenciones y resultados
   Failed/Cancelled/NoOutput no retiran positivos del denominador; evidencia
   faltante se informa separada de fidelidad y de cobertura. Modelo/tokens deben
   fijarse si se incorpora una variante generativa, no se inventan ahora.

La inspección local autorizada del donante confirmó que **no es sólo un motor**:
contiene 24 archivos ABL, incluidos siete de una muestra empresarial sanitizada.
Su manifiesto no acredita representatividad, perfil desplegado ni custodia;
declara cambios de sanitización/encoding y dependencias externas. Por eso no se
ejecutó ni se publicó ese código, ni se tomó como referencia ciega o conexión
empresarial. Los ejemplos propios de Sports2000 agotan la alternativa local
comprobada de este corte, pero siguen siendo laboratorio conocido.

Reproducción: [suite de verificación](../tests/Rag.F2.Verification.Tests/README.md).
Preparación sin medir: [ficha de admisión, plantillas y preflight existente](f2-admision/README.md).
El siguiente bloque es admitir D1–D4 y ejecutar el protocolo congelado contra
esa referencia, arreglando el primer fallo observado. No ampliar ABL por conjetura
ni reanudar H6 como sustituto del cierre F2.
