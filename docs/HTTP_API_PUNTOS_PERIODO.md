# Preguntar: periodo de puntos por HTTP (sólo demostración)

Este corte añade **Puntos por periodo · demostración ficticia** dentro de Preguntar. Es un formulario estructurado opt-in, independiente de la pregunta documental y de Puntos por nombre. No interpreta texto libre, no usa inferencia, no sustituye datos faltantes con documentos y no permite elegir una URL, operación, red o sujeto arbitrarios.

El contrato y las reglas son explícitamente ficticios: puntos ganados entre ambas fechas inclusive, en UTC; fecha del último pedido pagado y no cancelado dentro del mismo periodo. El último pedido no explica los puntos. El proveedor devuelve un resumen tipado; el RAG valida su ámbito, periodo y estados, pero no acredita reglas empresariales ni una transacción real de Memgraph. Bolt es un transporte distinto. F2 sigue sin aceptación.

## Habilitación del operador

Por defecto no hay formulario ni llamadas. Requiere la [configuración HTTP existente](HTTP_API_OPENAPI.md), una operación previamente aprobada, `--identity windows --access-policy ARCHIVO` y `--loyalty-http-demo CONFIG_LOCAL.json`. No admite modo sin identidad, concesión implícita del administrador, credencial de servicio ni identidad/red tomada de cabeceras o del cuerpo del cliente.

Ejemplo de la forma de configuración; sustituir los marcadores por la revisión/huella real de un catálogo aprobado y una ruta local del operador. No es una configuración de servicio real:

```json
{
  "version": "loyalty-http-demo/1",
  "syntheticOnly": true,
  "scopeFile": "C:/RagDemo/period-scopes.json",
  "mapping": {
    "sourceId": "fixture-loyalty",
    "sourceRevision": 1,
    "catalogVersion": "<huella real del catálogo aprobado>",
    "operationId": "<id real de la operación aprobada>",
    "parameters": { "network": "net", "subject": "who", "start": "from", "end": "to" },
    "fields": {
      "network": "network", "subject": "subject", "start": "start", "end": "end",
      "dataCut": "cut", "complete": "complete", "pointsKnown": "pointsKnown", "points": "points",
      "lastOrderKnown": "orderKnown", "lastOrderDate": "lastDate"
    }
  }
}
```

El mapeo se fija al arrancar y se vincula a revisión, versión y forma del catálogo: cuatro parámetros obligatorios de texto y un objeto de diez campos requeridos. Los nombres pueden variar mediante el mapeo; su significado no se deduce con un modelo. Puntos es un entero nullable; fecha del pedido, texto nullable; estados de conocimiento y completitud, booleanos. Un contrato incompatible bloquea la habilitación o lectura; no se sigue automáticamente una nueva operación.

El archivo de concesiones es local al operador, no una ruta elegida en la petición. Vacío significa ningún acceso:

```json
{ "version": "loyalty-http-scope/1", "revision": 1, "grants": [] }
```

Cada entrada que decida conceder el operador requiere `id`, `principalSid` de una persona Windows, `network`, `subject`, `label`, `permission: "loyalty.period.read"`, `enabled` y `expiresUtc`. Máximo 256 entradas, sin duplicar id ni principal/red/sujeto. No existen comodines, grupos, principal `local` o autorización por pertenecer a una LAN. **Red es un ámbito de datos**, no una IP ni una afirmación del usuario. El operador mantiene estos archivos con escritura restringida al administrador del despliegue y los reemplaza de forma atómica al cambiar/revocar concesiones; nunca incluir credenciales.

El lector necesita además su permiso vigente del espacio de la Web. La pantalla sólo recibe ids/etiquetas de sus concesiones activas y sus huellas de revisión; no recibe el inventario de otras personas, destinos o consultas administrativas. El servidor deriva de esa concesión el par red/sujeto y la capacidad `DataRead` que entrega al dispatcher. El permiso genérico de lector o `DataRead` por sí solo no autoriza este resumen. Las rutas HTTP administrativas continúan prohibidas al lector.

## Consulta y garantías

En **Preguntar**, desplegar el bloque de demostración, elegir una concesión y fechas, y pulsar **Consultar periodo**. Se admiten fechas ISO entre 2000 y 2100, un máximo de 366 días inclusive. La consulta documental y Puntos por nombre conservan su recorrido; este bloque no intercepta sus preguntas. No se guarda el resultado de demostración como conversación documental ni se envía al modelo.

Antes de llamar se verifican persona, rol del espacio, concesión exacta no caducada, huella del archivo de ámbitos, mapeo y catálogo aprobados. La operación y parámetros salen del mapeo/servidor, no de una herramienta libre del cliente. Después del transporte se vuelven a verificar concesión, persona/rol y revisiones. Revocación, caducidad, cambio de ámbito, mapeo obsoleto o cambio contractual impiden devolver el resultado. La comprobación de rol usa la política vigente del RAG; no acredita notificación inmediata de una baja de cuenta en el dominio Windows.

La fuente debe devolver exactamente la red, sujeto y fechas solicitados y un corte declarado no vacío. Ese corte se muestra separado de la revisión del contrato: una etiqueta de corte no demuestra por sí sola aislamiento transaccional en la base. La procedencia incluye consulta, versión, hashes de contrato/respuesta y fecha de recuperación; no contiene parámetros de otras personas ni SQL.

- Completa + puntos conocidos + valor 0: **cero confirmado por la fuente**.
- Puntos desconocidos: valor null y estado desconocido; nunca se representa como cero.
- Pedido conocido con fecha null: la fuente completa declara que no hubo pedido elegible.
- Pedido desconocido: no se afirma su fecha ni su ausencia.
- Fuente parcial: no se confirman cifras ni fecha, aunque contenga valores.
- Fuente caída, respuesta inválida, otro ámbito/periodo o revisión cambiada: sin datos confirmados ni evidencia residual. No hay reintento con otra operación ni sustitución documental.

Las concesiones se releen desde archivo antes/después de cada lectura; una revisión obsoleta requiere **Actualizar ámbitos**. Cambiar los datos de entrada, cancelar o refrescar borra el resultado anterior y descarta respuestas tardías. El servicio mantiene los límites HTTP existentes: 100 filas (aquí se exige un solo objeto), 64 KiB, 5 segundos y concurrencia acotada por operación/proceso. La autorización se comprueba también al devolver; no promete impedir efectos de un GET incorrectamente declarado de lectura por el proveedor.

## Pruebas y frontera

[Arnés reproducible](../tests/Rag.LoyaltyHttp.Tests/README.md): transporte controlado y Web completa con lector Windows, Edge propio y proveedor ficticio HTTP loopback con dos redes. Contadores de proveedor/modelo, rechazo sin ámbito, revocación durante transporte, cambio contractual, cero/desconocido/parcial, error y recuperación. No instala nada ni toca el servicio en uso.

Faltan una API real, autenticación del proveedor, reglas verificadas por su dueño y contraste con datos autorizados. El modo sólo admite `syntheticOnly: true`; no es habilitación de fidelización empresarial, validación de Memgraph, prueba física de otro equipo o aceptación F2. HTTPS del proveedor real tampoco se acredita con el ensayo HTTP loopback.
