# H6: dependencias de paquetes portables registrados

La exportación portable conserva intacto su origen. Un comando **separado y
explícito** registra las dependencias de un paquete que el producto verificó:

```powershell
# Misma configuración explícita utilizada para crear el paquete.
dotnet $cli pilot portable-preview --state $state --config $config
dotnet $cli pilot portable-create --state $state --config $config --preview REVISION --output $package --offline-confirmed true
dotnet $cli pilot portable-register --state $state --package $package --sha256 SHA256 --preview REVISION --offline-confirmed true
```

Es una operación local del operador, no una ruta de escritura Web/MCP ni un
lector. Requiere origen sin escritores activos, paquete/estado exactos y revisión
de preflight. No acepta rutas desde una consulta ni mueve índices o modifica ACL.

## Validación y procedencia

Se verifican paquete exterior, manifiesto portable y estado interior con los
validadores existentes. Se exige mismo origen normalizado, binario Core, identidad
de biblioteca/publicación/configuración y archivos actuales (longitudes/hashes).
Los registros propios previos se excluyen **sólo de esta comparación**, no se
ocultan dependencias de contenido. Se revalida el origen antes de guardar;
el guardado bajo el lock de estado existente rechaza una revisión o revocación
concurrente. La confirmación offline sigue siendo necesaria: no se excluyen
herramientas externas que ignoren los locks.

Desde la copia de estado se validan bundles y capturan biblioteca, publicación,
versión, IDs exactos de evidencia y hash del índice seleccionado si es SQLite.
Archivos interiores y miembros del paquete se identifican por ID opaco, rol,
tamaño y SHA-256. No se registran texto, nombres de documentos, rutas del paquete,
URLs ni secretos. La revisión exportada deriva del manifiesto y archivos
sellados; se distingue de la revisión mutable del origen.

El recibo `portable-reference-receipt/1` usa flush y publicación atómica en el
estado administrado; su nombre es su SHA-256. Repetir un paquete compatible
con preview vigente produce el mismo recibo. El primer registro cambia el
inventario de archivos: renovar el preview antes de repetir; un preview anterior
se rechaza sin duplicar el registro. Un temporal interrumpido o recibo corrupto queda
protegido/no clasificado. No es firma: exige protección de escritura del estado,
como los otros recibos locales. No prueba autenticidad frente al dueño del disco.

Presupuesto adicional: 256 referencias, 8.192 IDs de evidencia totales, 4.096
archivos interiores/exteriores combinados, recibo de 1 MiB. Rigen además los
límites del respaldo. Lo no cubierto se rechaza sin registrar parcialmente;
el paquete original no se borra.

## Administración y permisos

Administración → Mantenimientos → Almacenamiento → **Evidencia que protege las
generaciones**. Muestra paquete/recibo/revisión, referencias exactas o no
clasificadas y archivos necesarios desplegables. Coteja el conjunto exacto de
evidencias con publicaciones/versiones verificadas en cada generación. La
revisión sigue siendo readonly, admin-only, acotada y revalidable.

El registro sólo significa **dependencia protegida**. No prueba que el paquete
externo siga existiendo, que sea restaurable hoy ni que pueda abrirse con permisos
actuales. No hay expiración en este contrato: ningún plazo lo hace prescindible.
Una dependencia ausente, incompatible, duplicada o corrupta no hace elegible una
generación. Una revocación conserva la protección; la cita/figura comprueba ACL al
abrir. El registro nunca concede permisos ni acredita una copia independiente.

El ensayo restaura realmente en otra raíz y abre las mismas evidencias; luego
comprueba denegación al revocar en el destino. No acredita transferencia de
revocaciones posteriores entre equipos: restaurar conserva el snapshot de ACL
del respaldo y requiere preflight/autorización local vigentes.

## Frontera y reproducción

Exportaciones sin registro, enlaces reenviados, conversaciones/clientes externos,
copias manuales y productores WAL no participantes siguen sin acreditar. Falta
registro obligatorio completo, coordinación durable y restitución segura antes
de custodia. CanRetire/HistoryRegistryComplete siguen false. No se habilita
custodia, borrado, migración o limpieza.

```powershell
dotnet build tests/Rag.Library.Migration.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll portable-references artifacts/portable-references-nuevo
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/portable-references-edge-nuevo $pythonDocling generation
```

`--baseline` reproduce creación sin registro explícito. CLI/Core/handlers y
componentes reales, PDFs propios y vectores deterministas. Edge verifica registro
tras reinicio, citas/figuras históricas, revisiones, revocación y lector rechazado.
No acredita inferencia, otro equipo, biblioteca real o cierre de H6. Se cierran
los procesos temporales.
