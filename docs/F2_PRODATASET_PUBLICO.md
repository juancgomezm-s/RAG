# F2: diagnóstico público ProDataSet de pedidos

19-dic-2026. Base `688acfa`. Ensayo local autorizado, sin biblioteca real,
5079, Ollama, TAS/PASOE o datos corporativos. No acepta F2/19 ACE.

**Actualización de estructura /11:** se corrigió la delimitación estricta del
cierre CLOSE local, conservando cuerpo, citas y activación/efectos desconocidos.
Con los seis archivos y la referencia sellada **sin cambios**, las estructuras
completas pasaron de 4/5 a **5/5**, y el descubrimiento de 0 a **1 etapa**.
Se reanalizó la captura nativa existente; no se volvió a ejecutar el AVM.
El siguiente bloqueo medido es la proyección de includes de OrderEntity.p:
`{dsOrderTT.I}` tiene binding Missing frente a `dsOrderTT.i`; el siguiente
include queda ContextUnknown. No se cambió a minúsculas ni se omitió la guarda.
Sigue **Partial, sin reporte de candidatos**: no se ha descubierto la regla.
Edge del reanálisis: 11/11, incluidos permisos, perfil/generación y retiro.
[Regresión propia e histórico](../tests/Rag.Abl.CloseScope.Tests/README.md).
Lo que sigue conserva el diagnóstico inicial como evidencia histórica.

## Fuentes y compatibilidad comprobada

Documentación oficial **12.2**:

* [Entidad de negocio](https://docs.progress.com/bundle/openedge-prodatasets-122/page/Build-a-business-entity-procedure-to-support-the-ProDataSet.html).
* [Acceso a datos](https://docs.progress.com/bundle/openedge-prodatasets-122/page/Create-a-data-access-procedure-for-the-Order-ProDataSet.html).
* [Definiciones y relaciones](https://docs.progress.com/bundle/openedge-prodatasets-122/page/Static-ProDataSet-and-its-Data-Relations.html).

Se capturaron las tres páginas y sus hashes localmente. No hay un commit upstream
que fije esos HTML; el recibo conserva los bytes consultados. No se comprobó
licencia para redistribuir el ejemplo: **sus fuentes, HTML, esquema, trazas y
datos no se incluyen en Git**. El repositorio sólo contiene código propio,
regresión propia y esta descripción/enlaces.

Los fragmentos se ensamblaron localmente, no se presentó ese ensamblado como un
paquete oficial completo. Se excluyeron `saveChanges`, `commitChanges` y GUI;
se normalizaron NBSP y finales de línea, se añadió NO-LOCK a la consulta superior
y un driver propio. Los bytes indexados coinciden con los de esa compilación.

Compilación y ejecución reales en **OpenEdge 11.7.0.1388**, sobre una copia de
Sports2000 `-RO -1`. Pasaron los cuatro módulos compilados, sin errores. Esto
prueba la compatibilidad de **estos fragmentos**; no la de todo OpenEdge 12.2.
El perfil fija encoding Latin1, PROPATH ordenado, ausencia de defines propios y
catálogo nativo de cinco tablas con tipos/EXTENT. No se usaron ordinales de
campos para deducir el resultado.

## Referencia antes del RAG

Una consulta AVM directa, que no invoca entidad/callback ni RAG, suma el campo
almacenado `ExtendedPrice` por pedido y conserva las líneas. Se fijó antes de
analizar código, con fuente/esquema, hashes, criterio y respuestas exactas.
La referencia quedó sellada a `2026-12-19T21:53:59.755769+00:00`; el análisis
empezó después. SHA-256 de la referencia local:
`6c6905577f167b578fee194172cd7e49cb8b69d06d6d32e0b6f07d483f668b5f`.

| Pedido de laboratorio | Líneas | Suma almacenada | Qty × Price, control que **no** debe sustituirla |
| --- | ---: | ---: | ---: |
| 1 | 6 | 4402,02 | 4891,12 |
| 2 | 5 | 2812,98 | 3750,63 |
| 99999999 | 0 | Sin cabecera devuelta | No inventar un pedido con total cero |

La ruta nativa por entidad persistente/fetch/callback devolvió las dos sumas
exactas y ningún pedido para el tercero. La traza registra `postOlineFill` y su
retorno; su ubicación runtime `-1` **no** se convierte en una línea original.
PREPROCESS/XREF/DEBUG-LIST y fuente local conservan anclas por separado.
Una consulta adicional de cabeceras confirmó `1, 1, 0`; se rotuló como control
suplementario posterior, no como sustitución de la referencia previa.

## Primer impedimento medido

Se indexaron únicamente cinco archivos ABL/includes y el catálogo `.df`, sin
explicación, respuesta esperada ni nombre de regla como entrada. Se ejecutó
`Workspace.AnalyzeRuleIngestion` y se guardó su expediente antes de consultar.

**Resultado: Partial, cero etapas de descubrimiento completadas, reporte de
candidatos ausente y ningún recorrido producido.** La estructura de
`OrderEntity.p` queda parcial por `STRUCT_UNSUPPORTED_SCOPE` en
`ON CLOSE OF THIS-PROCEDURE DO`; bloquea el mapa estructural y la primera etapa
dinámica. Es el primer bloqueo real, no una regla descubierta incorrectamente.

También hay límites documentados de RUN por handle y firmas DATASET. El caso
requiere después enlazar registro del callback, fuentes/relaciones, instancia
del DATASET y acumulación del campo temporal. Su corrección no se acredita
simplemente leyendo la asignación final. LIKE-SEQUENTIAL y la relación temporal
no se dan por resueltos porque el esquema físico compile.

No se quitó el cierre, no se cambió a una llamada literal, no se inyectó la suma
ni se declaró completa una etapa para hacer pasar este caso. El control
independiente demuestra la semántica del laboratorio, **no** que el RAG ya la
descubra. No es falta de un módulo o revisor corporativo.

## Corrección acotada entregada

El expediente parcial era legible por API, pero su entrada Web estaba sólo en
usos de esquema, detrás de un mapa que este caso no consigue producir. Código
ahora ofrece **Expedientes de candidatos de ingesta** desde la revisión, sin
depender de ese mapa. Reutiliza vista y autorizaciones existentes, no genera ni
reanuda análisis y conserva la entrada anterior.

Edge real: rojo de navegación reproducido antes del cambio; después **9/9**
controles con la captura local y **11/11** con fixture propia, incluido retiro de
fuente, recarga, perfil/generación obsoletos, permiso de otra fuente y lectura
sin mutación. Regresión F2/preflight: **62/62**. Estos son controles de seguridad
y navegación, **no** 82 criterios semánticos aprobados. No se ejecutó inferencia.

Reproducción sin fuentes de terceros:
[harness propio](../tests/Rag.ProDataSet.Discovery.Tests/README.md).

## Siguiente corte concreto del diagnóstico inicial

Delimitar el cierre ON local comprobado manteniendo desconocida su activación y
sus efectos, con contrato histórico/regresión. Luego repetir el mismo caso y
medir el siguiente bloqueo antes de ampliar handles/callbacks o acumuladores.
No habilitar las etapas posteriores saltándose la estructura parcial. El
laboratorio ya disponible permite ese trabajo sin datos ni revisor corporativo;
este diagnóstico no cierra la cobertura general ni la aceptación F2.

La delimitación anterior ya se entregó en /11. El próximo corte debe tratar
la resolución del include medido según el perfil/plataforma y sus posibles
colisiones, sin elegir un archivo sólo por parecido ni relajar la proyección.

## Includes: contraste Windows y siguiente frontera

El corte posterior verificó OpenEdge 11.7.0.1388, `OPSYS=WIN32`, sin base:
`{selection.I}` resolvió `a/selection.i` o `b/selection.i` al invertir el PROPATH;
también se cambió la grafía del directorio. Un `SEARCH("dsOrderTT.I")` sobre la
fuente pública congelada encontró el archivo físico `.i` con el mismo hash.
Fueron cinco procesos propios cerrados (dos exploratorios y tres de confirmación),
no otra ejecución Sports2000 ni prueba de todos los nombres Windows.

Se incorporó una política **explícita y fijada en el perfil** para includes ASCII,
sin inferirla del SO del RAG ni convertir nombres globalmente a minúsculas.
PROPATH conserva el orden, las referencias su grafía y los destinos su ruta del
inventario. Las colisiones fallan como ambiguas y una sombra no accesible impide
escoger otra fuente. El modo sensible y perfiles históricos siguen exactos; RUN
no se amplía. [Contrato y reproducción](../tests/Rag.Abl.IncludeCase.Tests/README.md).

Mismos seis archivos y referencia independiente intactos: 5/5 estructuras y
5/5 proyecciones de includes completas; **dos etapas** completadas frente a una
del corte anterior. La identidad de perfil/snapshot cambia por la declaración
nueva; no se presenta como un análisis bajo el perfil histórico. El resultado
sigue **Partial**, sin reporte de reglas ni recorridos. El próximo bloqueo es
control de flujo de `OrderEntity.p`: `CONTROL_UNSUPPORTED` en el `ON` y referencias
de include/contexto/runtime que ese contrato todavía no resuelve. No se saltan
esas guardas ni se acredita aún el callback/acumulador.

Controles separados: 20/20 del resolvedor, 36/36 del cierre/historia, 62/62 de F2,
Edge real 11/11 con el caso público y 12/12 con fixture propia y preservación de
perfil. No son criterios ACE acumulables ni aceptación general F2.

## Control CLOSE /3: resultado del mismo replay

El siguiente corte separa `ON CLOSE OF THIS-PROCEDURE DO: ... END.` en una
región declarada con alcance propio. Conserva cuerpo/citas y contexto de
activación/orden/efectos desconocido; no añade entrada desde el flujo normal ni
infiere dispatch. Las transferencias no capturan etiquetas del registro exterior.
Otros eventos/receptores, registro anidado y cierre incompleto siguen parciales.
El contrato nuevo es `abl-control/3`; los resultados /1 y /2 siguen legibles bajo
su versión, sin ofrecerlos como vigentes ni reescribirlos.

Con las mismas seis fuentes, snapshot, perfil y referencia AVM sellada, se pasó
de **2 a 4 etapas**: cinco controles completos en sintaxis, un recorrido y un
reporte de dos candidatos **Desconocido** (RETURN y QUIT), no la regla buscada.
La enumeración del reporte es completa en su alcance; el expediente y la
propagación siguen **Partial**, con cero hechos propagados y
`UNSUPPORTED_CALL_BOUNDARY`. No se confunde eso con descubrimiento semántico.

La próxima frontera observada es `RUN fetchOrder IN hEntity` en `entry.p`:
RunHandle/contexto desconocido, sin destino/instancia de ejecución acreditado.
Además hay cuatro contratos Pending y argumentos/firma DATASET fuera del contrato
escalar (OUTPUT DATASET y posterior INPUT-OUTPUT DATASET). Registro AFTER-FILL,
instancia/data-sources y acumulación de ExtendedPrice siguen sin enlazarse. Hay
35 preguntas abiertas: 2 LEXICAL_Dynamic, 6 DYNAMIC_CandidatesOnly,
26 DATA_ContextUnknown y 1 BUSINESS_REFERENCE_AND_RUNTIME_NOT_VALIDATED. Esto
identifica un conjunto de límites; no atribuye todos a una única firma ni prueba
que resolver el handle baste para descubrir la regla.

Pruebas propias separadas: 53/53 de control/citas/historia/presupuestos,
62/62 F2 y 25/25 includes/RUN. Edge real: 13/13 con el expediente público,
incluido reporte desconocido visible, ACL/retiro, perfil/generación obsoletos y
lectura sin mutación. No hubo otra ejecución AVM/Sports2000 ni inferencia; se
reutilizó la referencia independiente congelada. [Reproducción propia](../tests/Rag.Abl.CloseControl.Tests/README.md).
## Origen persistente literal: barreras separadas

El corte posterior añade una lectura acotada en Código → Linaje → llamadas
 dinámicas → mapa de includes → **Ver origen persistente**, sin alterar el grafo
histórico ni ejecutar ABL desde la Web. Una declaración local HANDLE NO-UNDO,
creación literal PERSISTENT SET adyacente y llamada literal IN pueden aportar
un **candidato de origen**, con cláusula, archivo/hash y línea originales.
Siempre conserva Unknown, `runtimeVerified=false` y argumentos `NotAnalyzed`.
No equipara un archivo mencionado con instancia válida o dispatch ejecutado.
Reasignación, alias/escape anterior, creación múltiple, condición o contexto
fuera del subconjunto no aportan destino; cambios de fuente/perfil se rechazan.
[Contrato y reproducción](../tests/Rag.Abl.PersistentRun.Tests/README.md).

Dos barreras se contrastaron por separado en OpenEdge Windows 11.7.0.1388 real,
sin BD: identidad del procedimiento comparada por handle durante la llamada,
reasignación y escape que cambian el marcador al procedimiento alternativo;
y DATASET BY-VALUE que devuelve una fila propia manteniendo distinta instancia.
La prueba de contratos del RAG para esa llamada DATASET literal sigue Pending:
filas recibidas o nombres coincidentes no justifican resolver la firma/instancia.
Son programas propios mínimos, no otra ejecución del ProDataSet/Sports2000.

Sobre las mismas seis fuentes, perfil y referencia sellados del caso público,
se preparó explícitamente la proyección perfilada de includes que requiere la
vista (no se construye al consultar). Se resolvieron sus 6 tareas de preparación,
sin mutar el expediente de ingesta, y una segunda preparación fue idempotente.
El nuevo lector muestra `hEntity` → creación de `OrderEntity.p`, con declaración
en entry.p línea3, creación línea8 y llamada línea9; sigue Unknown y sin vínculo
DATASET. Lectura repetida con el artefacto final conserva los mismos bytes del
reporte visible. El recorrido de ingesta sigue en **4 etapas**, Partial, 2
candidatos desconocidos y cero hechos; no se contó esa preparación como una
quinta etapa semántica ni se aceptó el acumulador.

El siguiente límite medido es la llamada `fetchOrder IN hSourceProc` dentro de
la rutina de `OrderEntity.p`, fuera del subconjunto principal adyacente: no tiene
candidato en esta vista. Persisten la instancia/alcance del handle entre rutinas,
las firmas y transferencia DATASET, y después el registro/callback FILL y la
acumulación. No se declaró ninguna de esas barreras resuelta por observar el
origen literal de hEntity.

Controles propios: 32/32, F2 62/62, includes/RUN 25/25. Edge real: 16/16 en fixture
propia con cita original y permisos/retiro; 18/18 en el caso público con la vista
nueva, expediente desconocido y cita de la creación. Se preservaron oráculo y
salidas históricas; no se cambió 5079, modelos, biblioteca o red ni se aprobó F2.

## Contexto de handle entre rutinas: subconjunto condicionado

El núcleo `abl-dynamic-origin/2` conserva ahora una procedencia tipada de creación
en el receptor cuando hay variable HANDLE única del procedimiento, creación
literal en el principal y cadena local literal explícita hasta su uso. No es
otra vista: utiliza **Rastrear receptor** existente. Cita declaración, creación
y saltos; nunca es un nombre elegible ni una identidad/dispatch runtime. No cambia
candidatos de destino ni contratos. Alias, escape, reinicialización, ámbito
inseguro y entrada externa sin orden acreditado conservan Unknown. Un uso invalida
el contexto para usos posteriores por efectos no demostrados.
[Contrato y reproducción](../tests/Rag.Abl.InstanceHandleFlow.Tests/README.md).

Contraste propio AVM Windows 11.7 sin BD: recorrido ordenado positivo, uso externo
antes/después de inicializar, reinicialización y dos instancias del mismo archivo.
El error interno 2125 no se confunde con ERROR-STATUS del RUN externo. El positivo
indexa exactamente los bytes del propietario nativo, sin resultado esperado.

El ProDataSet sellado **no queda resuelto**: mismos fuente, perfil y oráculo,
**4 etapas, Partial, 2 candidatos desconocidos, cero hechos**. La primera guarda
de OrderEntity.p es ámbito/preprocesador no acreditado en esta capa:
`HANDLE_FLOW_SCOPE_OR_PREPROCESSOR_UNPROVEN`. fetchOrder entra desde otro
procedimiento, sin cadena local explícita que pruebe el orden. También existen
evento de cierre y llamadas dinámicas fuera del subconjunto. No se supone que
no reinicialicen, escapen o alteren la validez de hSourceProc.

Pendiente: conectar el mapeo físico de includes a ese ámbito y acreditar la
entrada/instancia entre procedimientos. DATASET permanece separado con **4
contratos Pending**, callbacks/FILL/acumulación sin vínculo semántico demostrado.
No se reinterpreta el informe v1 ni se convierte inventario en reglas aceptadas.

## Ámbito físico del receptor en el núcleo /3

La proyección perfilada de includes ahora es una dependencia de la extracción
dinámica. En el caso sellado, hSourceProc se enlaza a su **declaración del propio
OrderEntity.p, línea6**; no está declarado dentro del include. El include físico
permite reconstruir el contexto que antes impedía acreditar ese enlace. Se
guardan proyección/hash, rangos físicos, rutina y declaración; el grafo incorpora
la relación y la traza existente abre su cita. No se añadió otra pantalla.

La mejora es ámbito léxico, no identidad/valor del handle ni orden garantizado.
El contraste nativo usa derivados instrumentados explícitos del mismo caso:
normal, segundo pedido, ausente, dos instancias, reasignación, ruta sin inicializar
y solicitud BY-REFERENCE frente al formal BY-VALUE. Los handles se observan antes,
dentro y después de la llamada en el mismo proceso/hilo. Dos instancias del mismo
archivo difieren; reasignar cambia el destino; sin inicializar aparecen errores
5705/2125 y los contadores cero no se presentan como resultado confirmado.

Con Sports2000 real -RO -1 se conservan los resultados del oráculo previo:
6 líneas/4402.02 y 5 líneas/2812.98; el ausente devuelve 0 líneas. El DATASET
interno comparte handle durante la llamada y el del llamador externo es distinto,
incluso cuando solicita BY-REFERENCE: observación acotada del formal BY-VALUE,
no contrato general inferido de filas. El oráculo y las salidas no se indexaron.

El descubrimiento semántico sigue en **4 etapas/Partial**, con 2 candidatos
desconocidos y 0 hechos. DATASET conserva 4 contratos Pending. Falta un contrato
de admisión que ligue las observaciones de instancia instrumentada al expediente
runtime sin generalizarlas, y después firma/shape/transferencia DATASET. Los
callbacks/FILL/acumulación se mantienen separados. Las trazas nuevas son prueba
local de laboratorio, no una importación runtime ya soportada ni aceptación F2.
[Reproducción y límites](../tests/Rag.Abl.ReceiverScopes.Tests/README.md).
