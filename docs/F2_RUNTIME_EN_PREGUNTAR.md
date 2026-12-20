# F2: captura ProDataSet en Preguntar, sin generador

## Contrato y habilitación

El adaptador es **opt-in del host**, apagado por defecto. La opción avanzada
`--code-runtime-observations PAQUETE` por sí sola no habilita este recorrido.
El operador añade `--query-code-runtime CONFIGURACION` junto al mismo paquete
instrumentado `/3` ya admitido. No hay una herramienta de ejecución, selector
de archivos, nuevo menú ni parámetro de sesión runtime controlado por el lector.

La configuración `query-runtime-relations/1` contiene `entries` (1–8). Cada entrada
tiene `id` (SHA-256 único), `sourceId`, `configuration`, `snapshotId`, `generation`,
`profileId`, `dossierId`, `admissionId`, `packageId`, `packetSha256` y `runIds`
(1–8 identificadores de captura distintos). Todos los IDs/sellos provienen del
expediente y paquete congelados antes de preguntar. No se incluyen traducciones
de conceptos, reglas, explicaciones del proveedor ni resultados esperados.

Configuración y paquete deben ser archivos locales regulares sin enlaces,
de hasta 64 KiB cada uno; no se aceptan rutas de red. La configuración se sella
al cargar y se revalida por bytes, igual que la huella fijada del paquete. Un
cambio requiere revisión y recarga explícita del host. Sus rutas no se entregan
a la UI. Las rutas/archivos de despliegue deben ser escribibles sólo por el
operador autorizado, nunca por lectores. Los hashes detectan cambios; no son
una firma de procedencia externa ni convierten un log ajeno en captura confiable.

Se reutilizan la admisión `conditioned-rule-admission/1`, hipótesis congeladas,
perfil/generación, evidencia original, esquema/mapa efectivo y correlación de
sesión/ejecución/instancia del contrato `/3`. Se leen archivos; no se ejecuta ABL,
no se conecta a una base de datos ni se consulta Ollama. El permiso `code:ID`
se exige además del acceso a Consulta. La configuración no concede permisos.

## Qué ve el lector

En el caso público conocido, el nombre fuente `OrderTotal` acredita sólo el alias
léxico `Order Total`. La pregunta española «¿Cómo se calcula Order Total?» puede
recuperarlo; no se inventa la traducción comercial «importe de la compra».

- Una sola captura habilitada y una sola invocación/callback correlacionados:
  párrafo con la explicación admitida de selección por padre, suma directa de
  `ttOline.ExtendedPrice`, efecto temporal y mapa `OrderLine.ExtendedPrice`.
  Se identifica como **explicación determinista de una captura de laboratorio**,
  sin generación. El mapa no demuestra por sí solo lectura física ni la
  observación aprueba una regla general o calcula un importe para la pregunta.
- Captura admitida sin callback: mensaje explícito; no permite afirmar un total,
  ni cero, ni ausencia global. Sin citas de una activación positiva ajena.
- Varias capturas/invocaciones posibles: sólo la relación fuente propuesta con
  citas y frontera explícita, o abstención. Nunca se elige la primera captura.
- Impuesto sobre el total, número de pedido agregado a una pregunta libre,
  significado no respaldado, conflicto, contexto obsoleto o falta de evidencia:
  no producen un resultado afirmativo por esta vía.

El ámbito de una captura lo fija el operador, no una inferencia sobre el pedido
del usuario. La UI no muestra filas, parámetros ni importes capturados; la
cantidad de términos observados es un conteo de evidencia, no las filas crudas.
Las citas abren las cláusulas originales autorizadas, no el log de ejecución.

## Sesiones y verificación

La referencia tipada conserva fuente/revisión, perfil, snapshot/generación,
expediente/hipótesis, pregunta, sello de configuración y huella de la proyección
runtime (incluidas identidades efímeras y etapas admitidas). No usa la igualdad
de filas o de importes para probar identidad.

Cada lectura reconstruye **una prueba fresca del turno completo**: respuesta,
estado, mensaje y conjunto íntegro de citas, sin duplicados o pregunta prestada.
No hay caché entre peticiones. El consumidor recibe respuesta y admisión de una
misma reconstrucción Core; la API histórica de respuesta sola conserva su
contrato. Esto evita repetir la lectura semántica de todas las capturas por cada
cita, conservando checks de bytes, admisión, perfil, fuente y permiso.

Incluso un turno negativo sin citas tiene contexto tipado. Si se revoca acceso,
se retira la fuente o cambia configuración/evidencia, se ocultan respuesta,
mensaje de observación, contexto y metadata de citas. No se reinterpreta contra
otra captura. Sin verificador runtime, la sesión falla cerrada. Las sesiones
documentales y propuestas LABEL anteriores mantienen sus verificadores.

## Evidencia de desarrollo y aceptación pendiente

La prueba reutiliza el ProDataSet público y la captura nativa 11.7 ya sellada:
sin nueva ejecución AVM. El manifiesto de descubrimiento admite sólo seis
archivos fuente/esquema; el oráculo independiente previo, las páginas narrativas,
trazas y resultados esperados permanecen fuera del índice/prompt. Son casos de
desarrollo conocidos, **no reserva EVA-019**.

Se prueba el formulario normal `ask.html`, positivo, captura ausente, ámbito
ambiguo, impuesto secundario, selector libre rechazado, citas y revocación
(también del turno sin citas). Se conservan la reproducción roja sin adaptador,
medidas antes/después y resultados de todos los intentos.

El corte no aumenta las cuatro etapas estáticas del ProDataSet ni aprueba sus
contratos generales. DES-014 sigue parcial: nombre léxico no equivale a significado
comercial descubierto. Para aceptación independiente siguen pendientes corpus
público distinto no usado para ajustar, referencia ejecutada independiente,
matching/adjudicación/denominadores y protocolo previamente aceptado conforme a
[los 19 ACE](F2_FRONTERA_INTENCION_Y_PENDIENTES.md). No se pide un corpus corporativo
para continuar y no se cambian umbrales para declarar un pase.
