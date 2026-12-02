# OpenEdge ODBC real, con auxiliar x86

El host .NET 10 sigue siendo x64. El conector ejecuta una instancia de Windows PowerShell x86 por consulta para usar el driver **Progress OpenEdge 11.7 Driver** ya instalado. No instala runtimes ni drivers, crea DSN, abre un listener auxiliar o activa un simulador. `workers/openedge_odbc/read.ps1` se verifica por SHA-256 antes de cada lectura.

El host registra destino, nombre TLS, truststore, consultas SELECT y presupuestos. La petición del navegador solo selecciona una consulta registrada y sus parámetros tipados. SQL, rutas, ejecutables y credenciales no se aceptan desde esa petición. Se conserva el dispatcher, vinculación opaca de credencial, publicación/versionado del catálogo, revisión previa, auditoría y control de revisiones existentes. Las contraseñas pasan al auxiliar por stdin, nunca por argumentos ni respuestas. Los errores nativos no se devuelven al cliente.

El host pasa explícitamente las referencias `userEnvironment` y `passwordEnvironment` al ejecutor. Este elimina ambas del entorno del hijo antes de arrancarlo, con coincidencia de nombres sin distinción de mayúsculas. Conserva el resto del entorno ordinario que necesita el driver. Una prueba con un proceso x86 real verifica que los nombres y valores canario no se heredan, que stdin sí los recibe y que una variable ordinaria se conserva; no vuelca entornos ni valores en el reporte.

**Requisito de despliegue:** el archivo de configuración del host, el helper, el truststore y sus directorios padre deben estar en rutas cuya escritura esté restringida al administrador del despliegue; la identidad de servicio solo necesita lectura. El SHA-256 del helper no sustituye esa protección, pues quien pueda modificar también la configuración podría cambiar la huella o el destino. Este cambio no modifica ACL ni pretende comprobarlas automáticamente. Revisarlas antes de habilitar el proveedor; no usar carpetas editables por usuarios de consulta para esos tres recursos.

## Prueba reproducible, únicamente laboratorio

Requiere Windows, SDK .NET 10 y assets nativos fijados ya disponibles para compilar, PowerShell 7, Node con WebSocket incorporado y Edge instalados, y una instalación legítima OpenEdge 11.7 con el driver ODBC x86 y Sports2000 de ejemplo. El arnés falla si sus puertos dedicados están ocupados; no detiene procesos ajenos. No descarga componentes.

```powershell
dotnet build Rag.sln -c Release --nologo -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false
dotnet artifacts/bin/Rag.OpenEdge.Odbc.Tests/Release/net10.0/Rag.OpenEdge.Odbc.Tests.dll .
./tests/Rag.OpenEdge.Odbc.Tests/Run-Sports2000.ps1 -OpenEdgeHome $env:RAG_OPENEDGE_HOME
```

El arnés crea un directorio nuevo en el temporal del usuario, copia Sports2000 con PRODB y crea allí un certificado de ensayo de dos días para `localhost`. Su clave privada es exclusiva del laboratorio; no se instala confianza en Windows ni se altera la instalación OpenEdge. Inicia el broker SQL con ese almacén separado y TLS, enlazado a loopback. Puertos reservados del ensayo: 51237–51239 para SQL, 5186 para la Web y 53286 para Edge con perfil temporal. Nunca usa 5079.

Solo en esa copia vacía de cuentas SQL prepara primero un DBA explícito y luego una cuenta con únicamente SELECT sobre `PUB.Customer`. La aplicación recibe exclusivamente la cuenta lectora mediante variables de entorno del proceso de ensayo. El DBA no se entrega a la aplicación. No se ejecuta ABL ni una sentencia de modificación de filas de negocio.

La prueba pasa por la Web normal, Mantenimientos → Bases remotas → perfil de ensayo → Ver consultas autorizadas → Revisar consulta → Ejecutar lectura. Comprueba filas 1–3 y rango vacío real, denegación del motor para `PUB.Order`, límites sin resultados parciales, parámetros inválidos, revisión ausente/obsoleta y filas de referencia sin cambios. Edge comprueba tabla visible, vaciado del resultado anterior y denegación. El estado, respuestas y capturas se conservan **solo localmente** en el directorio indicado por el arnés; no deben añadirse a Git. Los procesos propios se cierran en `finally`.

También se comprueba rechazo nativo con nombre de certificado incorrecto y fallo seguro desde la aplicación después de apagar únicamente el broker de ensayo. Los controles de frontera de C# no contactan una base; se reportan por separado de la prueba real.

## Habilitación en un host autorizado

`Rag.Web --state DIR --port PUERTO --openedge-odbc-host CONFIG.json` es opt-in. No cambia el arranque normal ni habilita consultas por defecto. El JSON local del host tiene contrato `openedge-odbc-host/1`, `providerId`, `label`, `bridge` (`helperScript`, `helperSha256`, `trustStore`, `destination` con `host/port/database`, `expectedServerName`), nombres de variables `userEnvironment`/`passwordEnvironment`, y una lista `queries` con `query` (contrato AuthorizedQuery existente) y `sql` SELECT del host. El arnés genera un ejemplo completo sin secretos en su `host.json`.

En Bases remotas, guardar proveedor/destino/nombre TLS exactos, catálogo `<providerId>.DataRead`, límites compatibles y referencia `secret-ref:openedge-host` con modo Reemplazar. No pegar una contraseña ni una cadena ODBC. El catálogo de esquema solo aparece si el host registra consultas `SchemaRead` propias; el ensayo acredita `DataRead`.

TLS es obligatorio: `EncryptionMethod=1`, `ValidateServerCertificate=1`, nombre de certificado y truststore explícitos. No existe opción para desactivarlo. El certificado de ensayo y la cuenta de Sports2000 no habilitan un entorno empresarial. Para otro destino hacen falta certificado/cadena válidos, cuenta SELECT limitada, catálogo revisado, arquitectura compatible y pruebas de ese entorno; no se declara paridad con PASOE/TAS ni aceptación F2.

## Reversión

Detener solo el proceso candidato y omitir `--openedge-odbc-host` restaura el comportamiento previo. No se requiere migrar el índice ni modificar bibliotecas. El arnés cierra su Web, Edge y broker; verificar sus puertos antes de retirar manualmente el estado de laboratorio. No borrar instalaciones ni bases existentes.
