# Construcción y validación pendiente — corte 5 de diciembre de 2026

Consulta incorpora ahora [capturas runtime ProDataSet opt-in](F2_RUNTIME_EN_PREGUNTAR.md)
en el turno estándar, con separación de relación propuesta/observación y sin
ejecución o importes. Sigue pendiente aceptación independiente y significado no
declarado; este caso público conocido no se convierte en reserva EVA-019.

La [frontera de intención y matriz de 19 ACE](F2_FRONTERA_INTENCION_Y_PENDIENTES.md)
separa la derivación del concepto de otra regla que sólo lo usa como base. El
adaptador de [relaciones propuestas en Consulta](F2_RELACIONES_EN_CONSULTA.md)
ya proyecta evidencia tipada y autorizada de paquetes LABEL congelados en el
turno estándar, con revisión y revocación. Sigue pendiente ampliar sólo con
evidencia los contratos no adaptados y validar descubrimiento/semántica sobre
una referencia pública independiente; no se adjudican los 19 ACE.

El [puente de significado por LABEL](F2_SIGNIFICADO_DESDE_FUENTE.md) permite
preguntas en español sin identificador técnico en un subconjunto explícito,
con propuesta/citas y abstención por falta o ambigüedad de evidencia. No acredita
significado no declarado, ejecución general ni aceptación reservada EVA-019.

Actualización F2: [relaciones propuestas e hipótesis](F2_RELACIONES_PROPUESTAS.md)
conserva cláusulas y alias léxicos antes de preguntar y permite consultar su
acumulación en el panel existente. DES-014 sigue parcial y EVA-019 pendiente;
no equivale a descubrimiento semántico reservado ni adjudica los 19 ACE.

Inventario conciliado con Main tras FIELD LIKE /9 y expansión de TEMP-TABLE LIKE
/10, y con los anexos actuales enlazados debajo. El plan histórico del17-nov y
sus 19 ACE se consultaron en lectura: varias casillas PDF/F3–F6 describen el estado
de noviembre y no constituyen prueba de que falte hoy ese código. No se cambian
sus criterios, umbrales, decisiones ni aceptación. Este inventario distingue
construcción concreta, límites deliberados y comprobaciones externas; no promete
implementar todo ABL ni convierte omisiones de un subconjunto en defectos.

## Construcción pendiente, por orden de ejecución

**Escalabilidad y memoria de proyectos, prioridad de Juan.** El [plan de escalabilidad y memoria](PLAN_ESCALABILIDAD_Y_MEMORIA.md) amplía F7-H6 con catálogo transaccional, carga masiva, recuperación acotada por recursos, memoria compartida y alternativas de persistencia. Los incrementos se validan localmente antes de integrar a Main.

**Bloque 2, catálogo por filas:** construido y validado localmente; falta decidir la migración de las bibliotecas ya indexadas. [Detalle y límites](F7_CATALOGO_SQLITE.md).

**Bloque 3, alimentación de gran volumen:** construido y validado localmente. Actualizar una instalación exige copiar antes su estado, porque un binario anterior no abre documentos publicados por partes. [Detalle y límites](F7_CARGA_GRAN_VOLUMEN.md).

**Bloque 4, búsqueda con memoria acotada:** construido y validado localmente con datos sintéticos; falta medir la calidad con preguntas revisadas y vectores reales. [Detalle y límites](F7_BUSQUEDA_MEMORIA_ACOTADA.md).

**Bloque 5, memoria del equipo:** construida y validada localmente en pantalla y por MCP. Queda pendiente consultar desde ella el análisis de código. [Detalle y límites](F7_MEMORIA_EQUIPO.md).

**Bloque 6, operación y escala:** construido y validado localmente con datos sintéticos, hasta 100.000 documentos. Quedan pendientes PostgreSQL, la limpieza de versiones antiguas en índices de más de 32 MiB y los ensayos con un modelo real. [Detalle y límites](F7_OPERACION_ESCALA.md).

**Calidad:** banco de preguntas para saber si RAG mejora o empeora, y revisión semanal de los documentos. Construido y validado localmente con datos sintéticos. Las respuestas se midieron aparte con [un modelo real y una guía de productos](PREGUNTAR_CALIDAD_CONSULTAS.md#medido-con-un-modelo-real); faltan las preguntas de la organización en el banco. [Detalle y límites](F7_CALIDAD.md).

Contraste actualizado de F2: [FIELD LIKE escalar y frontera de aceptación](F2_LIKE_ESCALARES.md).

Caso público posterior medido: [ProDataSet de pedidos](F2_PRODATASET_PUBLICO.md).
Compiló/ejecutó el subconjunto capturado en AVM 11.7; el descubrimiento se detuvo
en estructura ON CLOSE antes del reporte. La Web ya permite revisar ese
expediente parcial sin mapa de esquema. Esto no cierra handles/callbacks,
acumuladores ni F2; no exige un módulo/revisor corporativo para continuar.

Estructura /11 ya delimita el CLOSE local sin acreditar activación/efectos.
El mismo caso recuperó 5/5 estructuras y avanzó 1 etapa; el bloqueo siguiente
es el include `.I` no resuelto frente al archivo `.i`. La referencia/captura
siguen intactas y el expediente permanece Partial, sin regla descubierta.

El corte siguiente ya verificó el include con OpenEdge Windows 11.7 sin BD e
incorporó comparación explícita ASCII por perfil, con PROPATH ordenado y
ambigüedad conservadora. Mismos archivos/referencia: 5/5 proyecciones completas,
**2 etapas** frente a 1; perfil nuevo por su política declarada. El bloqueo actual
es control de flujo `ON`/includes de `OrderEntity.p`, no resolución de `.I`.
Sigue Partial sin reporte ni prueba del callback/acumulador. No se amplió RUN ni
se reinterpretaron perfiles/reportes históricos. [Evidencia y límites](F2_PRODATASET_PUBLICO.md).

**19-dic-2026, decisión posterior de Juan:** para puntos/último pedido se usa un
[benchmark público reproducible Odoo 18 + Sports2000](../tests/Rag.PublicPoints.Benchmark/README.md),
sin exigir módulo ni revisor corporativo para ese hito. Fuente, reglas acotadas,
entradas y referencia exacta se fijan antes de ejecutar el RAG. La prueba valida
el lector/presentación y linaje estático del selector ABL, no descubrimiento de
reglas Odoo en ABL ni aceptación general de los 19 ACE. La suite oficial Odoo no
se ha ejecutado; no confundir su revisión con una ejecución.
La expansión TEMP-TABLE LIKE ya existe; Linaje /6 añade DECIMAL/DATE escalares sin reinterpretar historia.

El corte [BUFFER-COPY ASSIGN /10](F2_BUFFER_COPY_ASSIGN.md) separa copia y fórmula.
El [retorno nominal /11 y Linaje /4](F2_RETORNO_TABLA.md) añade OUTPUT TABLE por copia,
con firma por posición/modo/tipo y la misma declaración física de temp-table,
resuelta por ocurrencia de include/PROPATH y catálogo fijado. Conserva citas, ACL,
historia y Pending ante incompatibilidad. No convierte LIKE en lectura ni CREATE
temporal en escritura física, ni el control AVM en prueba de todos los caminos.
Quedan fuera declaraciones independientes de igual apariencia (orden/atributos no
probados), includes generales/macros y otros modos de tabla. El siguiente corte
debe justificar un subconjunto con corpus y contraste, sin ampliar esas garantías
por coincidencia de nombres o tipos. El modelo escalar anterior sigue siendo distinto.
El [corte nominal local /12 y Linaje /5](F2_IDENTIDAD_TABLA_LOCAL.md) distingue
INPUT-OUTPUT TABLE BY-REFERENCE de la copia impuesta por BY-VALUE en el formal,
con contraste AVM 11.7 sin BD. No resuelve BIND, TABLE-HANDLE, RUN dinámico,
remoto ni identidad por igualdad de filas; no cierra F2 empresarial.

| Orden | Hito | Delta o límite real frente a Main | Criterio de cierre del siguiente corte |
| --- | --- | --- | --- |
| 1 | F2 herencia de campos estática | Este corte expande el conjunto completo **del catálogo seleccionado** y campos locales simples; otros ámbitos, FIELD LIKE con tipos/EXTENT fuera del subconjunto, opciones/overrides, índices y formatos conservan límites. | Elegir sólo una forma justificada por el corpus autorizado; referencia nativa independiente, tipos/EXTENT, citas, negativos de ambigüedad y ACL; conservar informes históricos y nunca convertir dependencia de esquema en acceso a filas. No requiere expandir todas las variantes para usar el corte actual. |
| 2 | F7-H6 memoria de publicación | 15k documentos verificados con fixture; dominador del pico pre-embeddings de20k no demostrado. Persisten materialización/serialización/validación del manifiesto y metadatos en workspace. | Identificar objetos y ruta retenida con carga comparable, cambio acotado con antes/después, integridad, cancelación/recuperación y publicación previa consultable. Sin nuevas corridas grandes mientras comprometan inferencia. 20k/50k sólo tras ejecución completa y verificación de consulta. |
| 3 | F7-H6 retención/compactación | Aplicación puntual recuperable de metadatos redundantes SQLite; 0 versiones/archivos retirados. Publicar conserva historia/no clasificados; cita/figura históricas con ACL vigente. Promoción manual recuperable de generación compacta en el subconjunto acotado: puntero/recibo durable, barreras de escritores, lectores previos conservados, reversión con ACL actual y formato explícito que exige clientes actualizados. Retiene índice anterior y respaldo; ahorro neto declarado 0. No hay reemplazo de archivos abiertos. [Generaciones y límites](F7_GENERACIONES_SQLITE.md). | Pendientes política general, retirada segura de generaciones y ahorro neto, tratamiento de puntos de migración/reversión protegidos e índices fuera del corte de 32 MiB/200 versiones. No ampliar sin dependencias/referencias clasificadas y pruebas de fallo/concurrencia/recuperación. FTS5 rank=1, FK, MATCH, citas/figuras y continuidad tras reiniciar probados en fixture. No limpiar al arrancar. [Retención](F7_RETENCION_BIBLIOTECA.md) y [medición](F7_COMPACTACION_SQLITE.md). |
| 4 | F2 brechas del subconjunto | [DES-012 técnico](F2_DES012_PROPAGACION.md) añade cierre por cambios de contextos potenciales de asignaciones con guarda, sin reinterpretar el walker. Includes/macros generales, handles/dispatch, nombres construidos y propagación de valores/reaching definitions no están resueltos globalmente. Excepciones/transacciones lexicales no prueban efectos runtime; descubrimiento de un concepto de negocio no se demuestra con estructura/citas. | Priorizar el primer caso representativo anotado que falle; implementar un subconjunto contrastable o mantener desconocido con frontera y evidencia. No usar una traza como regla general ni exigir compilar todo corpus. [Límites RUN](F2_RUN_INCLUDES.md). |

H6 incorpora una [revisión administrada de generaciones conservadas](F7_REVISION_GENERACIONES.md):
activa, dependencias de recibo/reversión/respaldo, promociones registradas y artefactos
sin clasificar. El registro de promociones conocidas se confirma con el puntero y
conserva procedencia al revertir; no acredita historia completa ni lectores/citas
externos. Revisar no escribe ni mueve archivos. El retiro a custodia sigue bloqueado:
falta completar la coordinación de todas las rutas/clientes y la clasificación
de todas las referencias y puntos de recuperación. Ninguna generación se presenta
como retirable, ni por antigüedad ni por ausencia momentánea de lectores.
El [inventario acotado de referencias y recuperación](F7_REFERENCIAS_GENERACIONES.md)
ya relaciona manifiestos/bundles con copias de generaciones, originales/figuras
compartidos y recibos/respaldos. Administración explica historia, duplicados y
dependencias no clasificadas, con revisión revalidable y ACL vigentes. No acredita
historia global ni independencia por duplicación; productores WAL ajenos,
respaldos no atribuibles y clientes externos siguen protegidos. No habilita retiro.
El [registro explícito de paquetes portables](F7_REFERENCIAS_PORTABLES.md) acredita
un productor controlado: paquete/estado verificados, evidencia exacta y archivos
necesarios, con restauración de ensayo y revisión administrativa. Sigue siendo
protección, no autonomía ni cierre global; exportaciones sin registro y productores
externos requieren clasificación/coordinación antes de custodia.
La [admisión de archivos de generación](F7_ADMISION_ARCHIVOS.md) cierra la brecha
reproducida de hash y copia de backup fuera de Connect: cubre su handle real,
caída/cancelación y cierres durables. No acredita clientes /2 anteriores ni
productores externos, ni autoriza mover generaciones; resta delimitar cobertura
completa y unir referencias, recuperación y diario de restitución.
El [plan de lote y su intención durable](F7_LOTE_GENERACIONES.md) ya conservan
familias/sellos/evidencias y un requisito explícito de cliente; CLI/MCP anteriores
rechazan el estado opt-in sin perderlo. Reinicio, stale, revocación y reversión de
la intención se prueban sin movimientos. Sigue bloqueado el retiro: falta
acreditar el ámbito operativo y clasificar dependencias, no crear otro inventario
ni repetir una lista de PIDs como exclusión.
La [admisión entre procesos /2](F7_ADMISION_GENERACIONES.md) ya coordina la fábrica
SQLite compartida en Windows local, con tenencia hasta cierre, sin pooling y cierre
durable de admisión; prueba lector previo, selección obsoleta, intervalo de admisión,
caídas, reinicio, CLI/MCP y Edge en fixtures. No acredita exclusión global ni elimina
el pendiente de referencias históricas. MCP local sobre índice creado directamente
sin staging ya valida el almacenamiento seleccionado desde Core en modo readonly,
sin fabricar locks; conserva legado/external-v1, controles /2 y revocación vigente.
No acredita una identidad remota por usuario ni exclusión para formatos anteriores.
Espacio movido y ahorro neto: 0. Antes de custodia falta
coordinación de productores/archivos no cubiertos, todos los clientes y referencias,
más intención y recuperación del movimiento/restitución con ACL vigentes.

F7-H6 ya tiene una [sonda por fases](../tests/Rag.Manifest.Phases.Tests/README.md)
que registra lectura, validación, las dos comparaciones y escritura/reemplazo,
con mantenimiento, historial y diario reales del flujo sintético. Pasó 27 controles,
más 37 de persistencia y 75 de publicación durable, sin GC inducido en la medición.
La muestra 128→160 no demuestra el dominador del pico de20k: las asignaciones se
reparten y los privados permanecen casi constantes durante la transacción.
No hay una optimización nueva acreditada ni extrapolación de capacidad.

El siguiente corte de memoria requiere una captura representativa con margen
operativo que distinga objetos vivos, buffers del pool y fases acumuladas antes
de elegir una corrección. La sonda queda preparada; no se repiten20k/50k mientras
puedan desplazar inferencia. Se conservan15k verificados y pendientes20k/50k.
La [ventana completa de la sonda](../tests/Rag.Manifest.Phases.Tests/README.md)
ya cubre plan, registro y primer lote de embeddings nuevos, con ambos almacenes
y sondeo del arnés separados y eventos por streaming. Las muestras 128→160 y
512→640 pasan con historia/mantenimiento/diario reales de fixture; no acreditan
el objeto dominante de 20k ni una optimización. [Medidas y frontera](F7_H6_CAPACIDAD.md).
La migración administrada del formato intermedio ya no es un pendiente de
construcción. Medidas y límites: [capacidad SQLite](F7_H6_CAPACIDAD.md).


## Ya construido; no duplicar

- Documentos → publicación, fichas PDF/imagen/cita, revisión/revocación e ingesta
  de catálogos; [recorridos versionados en Preguntar](PREGUNTAR_RECORRIDOS.md).
- Wikipedia: captura acotada, paquete offline, vista previa/publicación Web,
  cita de revisión/sección y figura local sellada; [contrato](WIKIPEDIA_OFFLINE.md).
- Consulta de fidelización por nombre y variantes, cifras/citas del mismo corte,
  errores parciales; conector OpenEdge de laboratorio optativo. No es una fuente
  empresarial de fidelización por tener Sports2000.
- Migración administrada external-v1→SQLite con respaldo de índice, originales,
  extracción/figuras, ACL, preflight, reversión a32 y reinicio; no automática.
- Administración/configuración/MCP, menú agrupado, publicación durable y
  migración explícita; [F7](F7_PRODUCTO_20261202.md), [diario](F7_PUBLICACION_DURABLE.md).
- Recuperación portable de bibliotecas, raíces ABL mapeadas y catálogos Git
  administrados; no clona repos externos ni transporta secretos. [Contrato](RECUPERACION_PORTABLE.md).

## Validación, decisiones o dependencias externas (no nuevo código por defecto)

| Frente | Pendiente y condición verificable |
| --- | --- |
| F2/19 ACE | Corte representativo autorizado; perfil efectivo con PROPATH/defines/codificación/esquema; referencia independiente reservada y custodia; protocolo/matching/presupuesto previos y dictamen humano. No se selecciona reserva ni se inventan umbrales. Sports2000/OpenEdge11.7 sólo son laboratorio conocido. PASOE/TAS aislado autorizado si el criterio lo exige; no se presume disponible. |
| F4 datos de negocio | Proveedor real autorizado de sólo lectura, correspondencia de identidad/campos y corte común; probar exactitud/negativos contra referencia real sin enviar personas a inferencia. Si el contrato no alcanza, ese fallo define el siguiente incremento; no activar una conexión por defecto. |
| MCP físico | Cliente/equipo autorizado disponible, TLS/nombre y credencial lectora por canal aprobado; initialize/tools/list/consulta/cita y negativos desde ese equipo. El arnés local no lo sustituye. |
| Recuperación y operación | Otro equipo/ruta con dependencias locales, cuentas/ACL y secretos aprovisionados fuera del paquete; salud, consulta, figuras/citas, denegación y RTO/RPO observado. Los objetivos empresariales requieren aceptación, no extrapolación del ensayo. |
| Instalación | Windows Server2016, drivers/licencia ODBC, OCR/modelos/dependencias del destino no quedan acreditados por pruebas Windows de desarrollo. El ZIP conserva su recibo propio; no se regenera en este corte. |
| PDF/aplicaciones | Calidad del corpus autorizado, OCR si hay escaneados, capturas/transiciones reales autorizadas y validación móvil física. OCR avanzado, visión sin texto y descubrimiento automático de recorridos quedaron fuera de la primera entrega: requieren alcance explícito antes de diseñarlos. |
| Despliegue | Main publicado no equivale a versión servida en5079. Promoción, migración real o red requieren su corte operativo separado; este inventario no las ejecuta. |

Detalle de accesos, límites y cierre físico:
[validación de entornos pendiente](VALIDACION_ENTORNOS_PENDIENTE.md).
Memoria/escala medida y método: [capacidad SQLite](F7_H6_CAPACIDAD.md).
No se declara F2/F6/F7 aceptada ni calidad semántica empresarial por tests sintéticos.

### F2: frontera posterior al cierre de control /3

ON CLOSE local ya se representa como región separada sin caída normal o dispatch
inferido, manteniendo activación/efectos desconocidos y resultados históricos.
El caso público ProDataSet avanzó 2 -> 4 etapas con fuente/perfil/oráculo intactos;
expediente y propagación Partial, dos candidatos desconocidos, cero hechos.
El próximo corte debe contrastar la frontera RUN por handle persistente y firma
DATASET, antes de ligar callback AFTER-FILL, instancia y acumulación. No convertir
los cuatro contratos Pending ni las 35 preguntas abiertas en reglas confirmadas,
ni ampliar a todos los handles por este ejemplo. [Medidas y límites](F2_PRODATASET_PUBLICO.md).
### F2: origen literal de handle, con identidad aún desconocida

Ya existe una lectura/cita del candidato de creación PERSISTENT SET adyacente en
el principal, con guardas ante alias/escritura/escape y sin cambiar los reportes
históricos. El mismo ProDataSet muestra hEntity/OrderEntity.p, pero conserva
Unknown y DATASET sin analizar. La llamada posterior por hSourceProc dentro de
una rutina queda fuera del corte. Pendientes: instancia y alcance de handle
entre rutinas, contrato/transferencia DATASET con vínculo verificable y después
callback/data-source/acumulación; no resolver por coincidencia de nombres.
Contraste nativo propio sin BD y Edge documentados en [ProDataSet](F2_PRODATASET_PUBLICO.md).
No confundir este origen estático con una etapa extra ni con aceptación F2.

### F2: contexto condicionado en el núcleo, sin identidad de instancia

`abl-dynamic-origin/2` conserva origen de creación entre rutinas por un recorrido
local literal comprobable, con citas, sin promover dispatch ni contratos. El
informe v1 permanece histórico. ProDataSet sigue en 4 etapas/Partial: hSourceProc
carece de ámbito/preprocesador acreditado en esta capa y de orden local probado
para su entrada externa. No se infiere ausencia de alias/reinicialización/escape.
Siguiente requisito: mapeo físico de includes y entrada/instancia entre módulos;
DATASET, callback y acumulación siguen separados. No es aceptación F2 ni cambio
de 5079. [Alcance](F2_PRODATASET_PUBLICO.md).

### F2: include físico enlazado; identidad observada aún separada

Dinámica /3 ya vincula el receptor con la declaración del procedimiento mediante
la proyección física perfilada, dentro del subconjunto 11.7 documentado. No es
una nueva vista ni resolución general del handle. ProDataSet continúa en 4
etapas/Partial; las observaciones nativas con dos instancias/reasignación y
DATASET referencia/copia están capturadas sin indexar el oráculo. Siguiente
construcción: admitir ese vínculo runtime por sesión/ejecución con garantías,
después contrato DATASET (4 Pending) y callbacks por separado. No se declara
F2 aceptada. [Prueba reproducible](../tests/Rag.Abl.ReceiverScopes.Tests/README.md).

### F2: instancia runtime enlazada, DATASET acotado

El contrato opt-in `abl-instance-laboratory/1` enlaza los probes de la ejecución
instrumentada a la llamada original y su declaración de receptor. Distingue dos
instancias, reasignación y falta de inicialización; la incógnita estática permanece.
El vínculo DATASET acredita sólo identidad por referencia durante la invocación,
posición/modo de la forma soportada y la diferencia exterior observada con formal
BY-VALUE. Shape/compatibilidad estática, mapa efectivo de DATA-SOURCE, callbacks,
FILL y acumulación siguen como gates separados. No implica aceptación F2 ni
cambio de 5079. [Contrato y límites](F2_INSTANCIAS_RUNTIME.md).

### F2: esquema/mapa efectivo y acumulación de laboratorio

Los contratos runtime /2 y /3 enlazan firma compilada antes del alias, esquema del
argumento/callee, declaraciones físicas y catálogo fijado; separan identidad de
compatibilidad y de lectura. Mapa por buffer con default/pares explícitos y una
rutina acumuladora temporal observada por padre/términos/retorno; registro no se
cuenta como ejecución. 4 etapas estáticas y 4 contratos Pending no se reescriben;
8 llamadas añaden 8 comparaciones de esquema, 24 mapas y 6 acumulaciones del caso.
Quedan equivalencia de declaraciones distintas/arrays, firmas generales,
atribución física y otros operadores/dispatch; no aceptación F2 ni PASOE.
[Alcance y reproducción](F2_DATASET_MAPA_CALLBACK.md).

El panel Código → Linaje ya explica determinísticamente la selección por padre,
operando y efecto de la acumulación admitida, con citas de cláusulas originales
y abstención si falta el callback. No es generación en Consulta ni cierre de
DES-014: sigue pendiente extraer/admitir ese candidato semántico antes de la
pregunta y contrastarlo independientemente, sin convertir este caso conocido
en una muestra reservada o declarar aceptados los 19 ACE.

DES-014 incorpora ahora [registro previo de candidato condicionado](F2_CANDIDATO_CONDICIONADO.md):
Condition/Effect/Scope y citas fuente, activaciones admitidas aparte, registro
inmutable/idempotente ligado al expediente existente y visible en su panel.
Mantiene Concept/Validity desconocidos y State Partial. No resuelve aún concepto,
alias/relaciones fuera de la clase técnica reconocida, revisión/conflictos
semánticos ni prueba reservada; tampoco cambia las cuatro etapas estáticas.
