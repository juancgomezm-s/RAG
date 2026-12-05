# H6: plan de lote e intención durable, sin retiro

Administración → Mantenimientos → Almacenamiento → **Lote de generaciones**.
La revisión agrupa una biblioteca completa: revisión, familia, formato, sello,
archivos/huellas, referencias de evidencia exactas, dependencias y puntos de
recuperación. Es readonly y sólo administrativa, sin selección de archivos
arbitrarios ni opciones nuevas de menú. Revalidar un plan obsoleto limpia el
detalle. No se exponen texto, imágenes, URLs o rutas del equipo en este plan.

## Frontera deliberada

No existe una acreditación exhaustiva de participantes externos. Por eso ninguna
familia se presenta elegible, aunque un participante conocido pueda drenarse.
Activa, última reversión/respaldo, evidencia histórica/no clasificada y formatos
o binarios no amparados permanecen protegidos. EligibleGenerations está vacío;
CanRetire y ParticipantCoverageVerified son false. ExclusionProof dice
NotAccredited: no se fabrica un comprobante de exclusión a partir de PIDs,
versiones declaradas, una casilla offline o el hash del preparador.

Este corte termina el **cierre de compatibilidad que faltaba** y una intención
pre-movimiento verificable. No es un lote autorizado para mover generaciones.

## Contratos y compatibilidad explícita

`library-generation-batch-plan/1` fija la biblioteca/revisión, guard de estado,
snapshot de evidencias/archivos y SHA-256 del Core preparador. Ese hash observa
el binario de preparación, no certifica otros procesos ni exclusión externa.
El protocolo obligatorio es `generation-native-and-file-tenure/1`.

Guardar la intención es opt-in local y exige confirmación de ventana offline
y del cambio de compatibilidad. No sucede al consultar, arrancar o revisar.
Se guarda `retirementBatch` con versión `library-generation-batch-intent/1`
dentro del envelope checksummed del estado, usando flush/reemplazo atómico.
Clientes anteriores de lectura estricta rechazan la propiedad; no pueden
omitirla y escribir un estado que pierda la intención. No cambia SQLite.

Se ejecutaron CLI y MCP anteriores reales, conservados sólo como artefactos
de ensayo con hashes: ambos abren antes de preparar y rechazan después.
El CLI previo informa contrato JSON desconocido; MCP previo no inicia. El
backup previo no sella el estado desconocido. Esto prueba esa compatibilidad
concreta, **no** todas las versiones históricas ni herramientas de disco ajenas.
La propiedad no existe en la serialización cuando no hay intención, conservando
el contrato anterior. No se exige actualizar bibliotecas al arrancar.

## Preparación, verificación y reversión de la intención

```powershell
dotnet $cli pilot generation-batch-plan --state $state --library $library
dotnet $cli pilot generation-batch-prepare --state $state --library $library --plan PLAN_ID --confirm-no-moves true --offline-confirmed true
dotnet $cli pilot generation-batch-verify --state $state --library $library --operation OPERACION --receipt-sha256 RECIBO
dotnet $cli pilot generation-batch-rollback --state $state --library $library --operation OPERACION --receipt-sha256 RECIBO --confirm-no-moves true --offline-confirmed true
```

Se reutilizan guardas de sync/acceso y transacción de estado. Preparar exige
formato /2, inventario acreditado dentro del subconjunto, ninguna intención
existente, trabajo/bloqueo/migración pendiente ni raíz no soportada. La intención
se limita a 1 MiB, 16 familias, 64 archivos por familia, 256 referencias, 512
dependencias y 128 puntos de recuperación. Los límites del inventario siguen
vigentes; se bloquea lo no cubierto. No se acepta una lista de participantes
del cliente por Web ni un objeto de intención arbitrario en la CLI.

Preparar confirma **sólo guardar la intención bloqueada**, no el retiro. El
recibo liga operación, plan y revisión preparada. Verificar vuelve a leer
estado/evidencias/familias: cambio de revisión, permisos, fuente o huellas
invalida confirmación. Incluso si SnapshotUnchanged es true, ConfirmationAllowed
es false por la falta de acreditación. No existe endpoint de aplicación o
movimiento. La Web sólo revisa; preparación/verificación/reversión usan Core/CLI
local. El lector no recibe el plan administrativo.

Tras una caída después del guardado, otro proceso conserva y verifica la misma
intención antes de cualquier movimiento (que aquí no está implementado).
Repetir prepare no crea otra intención: exige resolver primero la ya guardada.
Rollback con recibo válido retira **sólo esa intención v1 sin movimientos** y
conserva el estado actual, incluidas revocaciones posteriores; no repone ACL,
índices, documentos o configuración del snapshot. No admite versiones futuras o
estados de intención desconocidos. Se restauró compatibilidad con el lector
anterior tras esa reversión, manteniendo la denegación de acceso vigente.

## Siguiente requisito real

Para pasar de este lote bloqueado a confirmable falta acreditar un ámbito
operativo cerrado: conjunto concreto de participantes compatibles y referencias/
recuperación clasificadas que permita excluir generaciones protegidas. Lo no
acreditado queda fuera/protegido, sin perseguir herramientas externas ni usar
su ausencia momentánea como prueba. Entonces podrá implementarse la transacción
de custodia/restitución con evidencia de exclusión vigente; este corte ya aporta
el plan/recibo previo y su barrera de compatibilidad. No declara H6 aceptado.

## Pruebas

`tests/Rag.Library.Migration.Tests` modo `retirement-batch SALIDA_NUEVA
BINARIOS_PREVIOS` usa fixtures propios y copia de binarios previos (subcarpetas
cli/mcp, no se incluyen en Git). Prueba plan readonly, protecciones, cliente
antiguo positivo/negativo, stale/ACL, admisión cerrada, muerte después de guardar,
reinicio/revalidación, protocolo inválido, reversión y respaldo protegido.
Edge `generation` recorre Administración, intención durable tras reinicio,
cita/figura/original correctos, revocación, plan obsoleto y lector rechazado.
Host reducido con rutas/assets de producto, roles y embeddings sintéticos;
no acredita login productivo, inferencia ni otro equipo. No se toca 5079,
Ollama, biblioteca real, red o instalador.
