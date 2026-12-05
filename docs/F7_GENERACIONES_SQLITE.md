# H6: promoción recuperable de una generación SQLite

Administración → Mantenimientos → Almacenamiento de biblioteca → **Promoción
recuperable por generación** → **Revisar generación compacta**. Revisar el plan
no ejecuta mantenimiento. El administrador debe confirmar biblioteca, revisión
y cambio de formato; la reversión tiene su
propia confirmación. Requiere el host de mantenimiento ya autorizado.

## Contrato del primer corte

La operación crea una instantánea mediante Backup API y un candidato mediante
VACUUM INTO. Verifica esquema, todas las filas y ROWIDs (también tablas no
clasificadas), integridad, FK, FTS5 externo con rank=1 y MATCH. Conserva versiones,
vectores, originales y figuras. Una generación incompleta no se selecciona.

El estado durable contiene conjuntamente el puntero de generación y su recibo.
La confirmación queda vinculada a revisión del workspace, biblioteca completa y
huella lógica del índice; no acepta rutas del cliente. El archivo candidato y el
respaldo se sincronizan a disco antes de actualizar el estado por el mecanismo
existente de WorkspaceStore. Un fallo anterior deja seleccionado el índice viejo;
un fallo posterior permite leer el recibo y repetir sin producir otro resultado.

Todos los selectores Core usan la generación de su snapshot de biblioteca, con
caché por ruta física. No reemplazan un archivo abierto, ni retiran WAL/SHM, ni
vacían pools globales. Se reutilizan exclusiones de publicación, sincronización y
acceso; transacciones SQLite BEGIN IMMEDIATE excluyen escritores nativos del
origen y candidato durante la promoción. Si no se obtiene la barrera, falla.
Un lector previo puede completar su snapshot en la generación conservada.
No soporta herramientas externas que modifiquen manualmente índices o estado.

**Compatibilidad:** sólo al confirmar se cambia el almacenamiento a
`sqlite-index-generation/2`, con [admisión de conexiones entre procesos](F7_ADMISION_GENERACIONES.md).
El plan también es /2: una confirmación anterior no activa este formato. /1 sigue
siendo legible sin acreditar la nueva barrera. Todos los procesos RAG/MCP que lean ese estado deben
estar actualizados; los clientes anteriores rechazan el formato, evitando usar
silenciosamente el archivo plano anterior. Sin promoción, el formato existente
permanece igual. No hay cambio automático al arrancar ni migración de biblioteca.
La generación seleccionada ausente provoca error, nunca fallback ni recreación.

Este corte admite únicamente bibliotecas SQLite publicadas, sin trabajo pendiente,
sin montaje de sólo lectura y sin punto de migración/reversión protegido. Límites:
32 MiB lógicos, WAL 64 MiB, 200 versiones, 32 publicaciones, 128 objetos de esquema,
100.000 filas por tabla y presupuesto de comparación de 64 Mi caracteres
serializados. Rechaza ROWIDs ambiguos. Reserva conservadora de 64 MiB dentro de
una cuota de generaciones retenidas de 256 MiB/16 archivos; puede rechazar antes
de alcanzar esa cuota. No acredita capacidad de 20k/50k documentos.

## Reversión y espacio

Revertir cambia sólo el puntero y recibo con los permisos **actuales**. Verifica
contenido/MATCH de ambas generaciones y huella del respaldo. Una nueva publicación,
mantenimiento o cambio de contenido desplaza la reversión; una revocación exige
revisar de nuevo el plan y sigue vigente al volver. Respaldo o generación anterior
no verificables deshabilitan la reversión. No se restaura un workspace antiguo.

La [revisión de generaciones conservadas](F7_REVISION_GENERACIONES.md) distingue
dependencias conocidas y sin clasificar, con registro durable de recibos y sin
ofrecer retiro. El registro no acredita lectores ni historia completa.

Se conservan la generación anterior, la instantánea y candidatos abandonados por
interrupción. No hay retirada automática ni limpieza al arrancar. La diferencia
del tamaño del archivo activo no es ahorro neto: `NetReclaimedBytes=0`. El recibo
separa bytes de instantánea/candidato y observaciones de los archivos de índice,
WAL/SHM y generaciones antes/después de preparar. Son muestras de longitudes,
no pico transitorio, bloques físicos del volumen ni ahorro total. El coste puede
aumentar. Retirar generaciones y compactación general requieren otro contrato.

## Verificación reproducible

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll generation artifacts/generacion-core-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/generacion-edge-nueva "$env:RAG_DOCLING_PYTHON" generation
```

Sólo fixtures propios y salidas nuevas, Edge/Docling instalados, loopback de QA y
embeddings deterministas. Core prueba escritor nativo en proceso independiente,
lector concurrente, hijos terminados antes/después de promover, reintento,
cancelación, fallo de guardado, candidato incompleto, respaldo ausente y publicación
posterior que escribe exclusivamente la nueva generación. Edge usa endpoints y
componentes reales desde Documentos/Publicar/Preguntar y Administración, dos PDFs
de versiones distintas, promoción, reinicio, cita/imagen histórica y revocación
con reversión. La suite separada usa autenticación real Windows y roles negativos.

No es prueba de corte eléctrico, red/OneDrive, otro equipo, Server 2016 ni MCP
físico concurrente. No toca bibliotecas de usuario, 5079 ni inferencia. El ensayo
previo de [medición y candidato](F7_COMPACTACION_SQLITE.md) permanece separado:
su endpoint de preview no es un plan de promoción y sigue sin aplicación.
