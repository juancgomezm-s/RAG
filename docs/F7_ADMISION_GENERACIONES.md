# H6: admisión entre procesos de generaciones SQLite

Este corte coordina **participantes de la versión actual en Windows local**.
No habilita retiro, custodia, limpieza, reemplazo de índices ni una exclusión global.
Las referencias históricas no clasificadas y puntos de recuperación se conservan.

## Activación y compatibilidad

Una nueva promoción explícita y confirmada usa `sqlite-index-generation/2` y
`library-index-generation-plan/2`. La biblioteca existente no cambia al arrancar
o consultar. Se conservan los formatos anteriores; éstos no acreditan esta barrera.
Una confirmación pendiente de plan /1 se rechaza, no activa otro protocolo.
Replay de un recibo ya confirmado conserva su resultado original.

Todos los procesos participantes deben actualizarse antes de activar /2. Los
binarios anteriores rechazan ese formato en vez de usar un índice plano antiguo.
Se sella la identidad de coordinación en el recibo/journal junto al puntero. La
reversión conoce el formato y sello anteriores: volver a una generación /2 no la
degrada ni omite su admisión. Los bytes de esquema/filas del candidato se verifican
por el contrato existente; no hay migración SQLite adicional por este protocolo.

Sólo Windows, unidad local fija, sin enlaces y fuera de raíces OneDrive conocidas
por el entorno. UNC se rechaza antes de abrir archivos de coordinación. Otros
sincronizadores, alias externos, red, otros sistemas operativos y herramientas
SQLite directas no quedan acreditados. No se cambia configuración ni ACL.

## Admisión y tenencia

El punto común es `LibraryIndexStore.Connect`, incluyendo conexiones readonly y
de mantenimiento. Una generación coordinada desactiva pooling nativo. La clase
de conexión conserva una tenencia compartida hasta que SQLite cierra la conexión
y sus lectores; Open/Close/Dispose, reapertura async y fallos pasan por el mismo
control. No se permite cambiar destino, habilitar creación ni pooling al reabrir.
La caché vectorial también comprueba admisión; conservar el objeto store en caché
no deja una conexión nativa o una admisión permanente sin identificar.

Los archivos de control están fuera del índice:
`document-library/generation-admission/<biblioteca>/<generación>/`.
`binding.json` identifica biblioteca/generación y su SHA-256 está fijado en estado.
`admit.lock` serializa identificación/admisión/cierre. El lector valida un snapshot
checksummed del estado, selección y sello **mientras mantiene ese mutex**, y toma
`readers.lock` compartido antes de soltarlo. No hay ventana con una barrera que
pueda declarar drenaje entre seleccionar y registrar tenencia.

La comprobación de selección reutiliza Load/Validate, con lectura de un snapshot
atómicamente publicado y FileShare.Delete; no anida `.workspace.lock` dentro de un
callback que ya lo tenga. No es una vía de escritura ni cambia los locks de los
Read/Update ordinarios. Selección obsoleta se rechaza: no redirige la conexión a
otra versión. Se mantiene fail-closed ante identidad ausente/incompatible, marcador
incompleto o estado no verificable. La lectura del snapshot tiene coste: este corte
se verifica en fixtures acotados, no acredita rendimiento de 20k/50k.

El cierre interno escribe y sincroniza `closed.json` bajo el mutex. Nuevas aperturas
se rechazan, incluso desde un proceso fresco. Intentar tomar `readers.lock` exclusivo
falla inmediatamente mientras haya tenencias: no espera indefinidamente ni cancela
lectores. Un lector/conexión ya abierto conserva su vista; **otra apertura** dentro
de una operación más larga se considera nueva admisión y puede fallar tras el cierre,
sin cambiar de generación. Las transacciones/lectores existentes no se cancelan.

No hay lista persistida de PIDs como prueba: las tenencias son handles del sistema
operativo, liberados al cerrar, desenrollar excepción/cancelación o terminar el
proceso. La muerte del coordinador libera sus handles pero **no reabre** el marcador
durable. Reabrir exige el ID de cierre vigente y tenencia exclusiva; un token anterior
tras un ciclo abrir/cerrar se rechaza. Un marcador roto falla cerrado y requiere
diagnóstico, no reparación automática.

No hay endpoints ni comandos de producto para cerrar/reabrir o retirar. Las
primitivas son internas para el siguiente corte de custodia. El arnés propio las
ejercita sólo en fixtures; no son una opción oculta de la Web ni del MCP.

La regresión entre dos generaciones /2 expuso variación física durante verificación
WAL sin pooling, aunque contenido/ROWIDs y MATCH coincidían. La reversión mantiene
una conexión admitida viva durante esa verificación para evitar un cierre nativo
intermedio. Conserva integridad, FK, FTS5 rank=1, huellas antes/después y comparación
completa; no acepta la variación omitiendo un control. El fence cierra su conexión
en finally aunque falle el cierre de su transacción.

## Matriz de entradas

| Entrada | Punto compartido / cobertura | Prueba y límite |
| --- | --- | --- |
| Preguntar, citas y figura Web | Core → LibraryIndexStore.Connect /2 | Edge real en host reducido, datos propios, cierre/reapertura, figura/cita histórica, reinicio y revocación. No 5079. |
| CLI documents library cite | Core y misma fábrica de conexión | Proceso CLI real: cita positiva, cierre negado, revocación negada tras reabrir. No modelos/proveedor externo. |
| MCP local de biblioteca | Adaptador → Core → misma fábrica | Proceso STDIO real: tools/list y open_citation, cierre y revocación. Protocolo stateless vigente, sin fingir initialize. Fixture creado por flujo legado y convertido por Core existente. |
| MCP local sobre SQLite creado directamente sin staging | Preflight Core por almacenamiento seleccionado, conexión readonly y misma fábrica /2 | Proceso STDIO real: búsqueda, cita y contexto sin staging, cambio de generación, cierre/reapertura y revocación. No crea locks ni staging. Formatos inseguros, publicación ajena, estado/original/binding ausentes o corruptos se rechazan. |
| MCP de proyecto readonly | Workspace.OpenReadOnly y Core compartido | Readonly Core comprobado; bootstrap completo de proyecto/código no ejecutado en este corte. |
| Puente MCP Web | API de lectura del servidor → Core | Ruta de código revisada y fábrica Web probada; no prueba física/TLS desde otro equipo en este corte. |
| Medición, retención y promoción/reversión | OpenReadOnly/OpenRetentionWritable → Connect | Suites Core/regresiones y reversión a generación /2 retenida. Scope interno de mantenimiento permite sólo la ruta/sello autorizados, conserva tenencia y nunca salta un cierre. |
| Candidato en construcción y backup separado | Preparación verificada antes de seleccionar /2 | El candidato se vincula antes de su apertura final coordinada. Copias/archivos previos sin binding y backups separados no acreditan exclusión mediante esta barrera. |
| Hashes, copia de archivos, originales/figuras, herramientas SQLite ajenas | No son conexiones participantes | No cubiertos por una afirmación de drenaje global. Deben coordinarse/protegerse antes de custodia. Ningún archivo se mueve. |

## Pruebas reproducibles

### MCP local sin staging

El bloqueo heredado exigía `document-library/state/.workspace.lock` para toda
biblioteca, aunque SQLite ya conserva los bundles de extracción. El adaptador
monta ahora **siempre** un Workspace readonly de la ruta fija configurada, incluso
si una integración le pasa un objeto Workspace escribible. El arranque y cada
operación validan archivos regulares y el estado checksummed existente; Core toma
el lock compartido de acceso y comprueba el almacenamiento de la biblioteca
seleccionada, sin inferir el formato por la mera presencia de un `.sqlite`.

SQLite abre sólo el índice ya seleccionado en modo ReadOnly, verifica formato y
que acredite publicación/espacio/conteos; /2 conserva binding, selección y admisión
en cada conexión, sin bypass de mantenimiento. La apertura real posterior vuelve
a validar acceso/selección; el preflight no es un permiso ni un snapshot permanente.
Legado y external-v1 siguen necesitando su staging original con estado/lock válidos.
No se crea un staging ficticio ni se inicializa un índice faltante. Las operaciones
de cita conservan además revalidación de bytes, hashes y autorización vigente.

`personal-local` es el alcance del dueño del proceso y su lista fija de bibliotecas,
no identidad remota por usuario. La revocación probada es la del acceso documental
vigente; no se incorpora suplantación ni autenticación nueva. El transporte local
vigente se prueba con `tools/list` y `tools/call` y su metadata de protocolo, sin
presentarlo como initialize de otro transporte ni como prueba física en ThinkPad.
No agrega herramientas de escritura, permisos, red ni retiro de generaciones.
`sqlite-index/1` sigue consultable con su contrato anterior: no acredita la barrera
entre procesos de /2. No se promete inmutabilidad de archivos auxiliares WAL/SHM
gestionados por SQLite ni exclusión de clientes ajenos a este protocolo.

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll mcp-indexed artifacts/mcp-indice-nuevo
# Uso del cliente real, sobre estado ya publicado por su dueño:
dotnet artifacts/bin/Rag.Mcp.LocalReadOnly/Release/net10.0/Rag.Mcp.LocalReadOnly.dll --scope personal-local --state <estado-existente> --library <biblioteca-fija>
```

El arnés crea sólo fixtures propios: índice directo, legado y external-v1 y sus
migraciones; verifica búsqueda/cita/contexto, integridad, recuperación del acceso,
cambio de generación en cliente persistente y rechazo de admisión cerrada o rota.
Las pruebas de barreras/lectores entre procesos siguen en el modo `admission`.

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll admission artifacts/admision-core-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation artifacts/admision-generacion-nueva
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation-review artifacts/admision-inventario-nuevo
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/admision-edge-nueva "$env:RAG_DOCLING_PYTHON" generation
```

Barreras de eventos/archivos deterministas, plazos acotados e hijos propios. Se
retiene la ventana exacta selección→tenencia, un lector anterior, drenaje bloqueado,
selección vieja en store cacheado, proceso fresco, muerte de lector/coordinador,
marcador incompleto, identidad ausente, cancelación, excepción, reader vivo y pooling.
El cierre/reapertura no cambia índices/WAL/SHM; las operaciones SQLite normales
pueden gestionar su WAL sin que el coordinador lo toque ni lo limpie.

## Requisito siguiente para custodia

La [admisión de archivos](F7_ADMISION_ARCHIVOS.md) amplía el punto común a hashes,
copias y pins controlados, con tenencia hasta cerrar el stream. No basta un
cliente anterior que sólo protegía Connect; ver matriz y frontera del corte.

Falta un contrato que reúna esta coordinación con exclusión de productores y
operaciones de archivo no cubiertas, compatibilidad obligatoria de todos los
clientes/raíces, referencias históricas verificables y respaldos/reversiones.
Debe preservar lo no clasificado y registrar intención/resultado/recuperación del
movimiento y restitución con ACL vigentes. Un drenaje de participantes por sí solo
no acredita redundancia ni permite mover índices/WAL/SHM. Este corte no retira ni
libera espacio y no declara aceptado H6 o F2.
