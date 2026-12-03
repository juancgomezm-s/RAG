# MCP de ThinkPad a Zephyrus

El cliente ejecuta el puente por **STDIO**. El puente llama a las APIs de lectura
del RAG por **HTTPS con Bearer**. No es un servidor MCP Streamable HTTP.
Se conservan los cuatro tools actuales; ninguno administra el RAG.

## Confianza sólo de este cliente

Si el servidor ya tiene un certificado de una CA confiable para el cliente, no
se necesita ninguna opción nueva. Para una CA privada aprobada, el puente admite:

```text
Rag.Mcp.LocalReadOnly.exe --scope personal-local --rag-web https://NOMBRE-O-IP:PUERTO/ --token-env RAG_SERVICE_TOKEN --trust-ca RUTA-ABSOLUTA-AL-CERTIFICADO-PUBLICO --trust-ca-sha256 HUELLA-SHA256-DEL-CERTIFICADO --protocol 2025-11-25
```

Los valores en mayúsculas son marcadores, no un destino disponible. El nombre o
la IP debe figurar en el SAN del certificado servidor; para IP, SAN de tipo
`iPAddress`. Verificar la huella pública por el canal privado autenticado antes
de fijarla en la configuración. Es la huella SHA-256 del certificado DER, no el
hash textual de un archivo PEM. Se obtiene, por ejemplo, con
`X509Certificate2.GetCertHashString(HashAlgorithmName.SHA256)`.

`--trust-ca` y `--trust-ca-sha256` se proporcionan juntos y sólo con HTTPS.
El archivo debe ser público DER/PEM, raíz CA vigente, local y regular, sin claves
privadas. Se rechaza una huella distinta. Su directorio/configuración debe tener
escritura restringida al administrador del despliegue. El token sólo se obtiene
del entorno protegido del proceso; no va en JSON, argumentos, Git ni logs.
No se comparte el entorno completo del servidor con el cliente.

Esto no instala una raíz en Windows/Android, ni cambia almacenes de confianza.
La confianza queda en el HttpClient del puente y reemplaza los roots del sistema
para ese cliente. El origen es fijo; no se admiten URLs por herramienta ni
redirecciones. SslStream sigue comprobando nombre, vigencia, firma y cadena con
`VerificationFlags.NoFlag`; no se usa un callback que acepte certificados inválidos.
El modo privado no consulta CRL/OCSP: requiere certificados de vida acotada y
rotación explícita; la revocación de la credencial se comprueba en cada petición.
Confiar en una CA no la limita intrínsecamente a una IP; la restricción del puente
al origen configurado es independiente de la autoridad que tiene esa CA.

El runtime completo del cliente debe copiarse junto al ejecutable, no sólo el EXE.
`mcp-config.client.example.json` muestra la forma STDIO sin credenciales ni una
dirección atribuida por suposición a ThinkPad. El entorno protegido del programa que
lanza MCP debe proporcionar `RAG_SERVICE_TOKEN` por el mecanismo autorizado del
operador; una referencia de entorno no es un almacén de secretos por sí sola.

## Preflight y activación pendiente

1. Confirmar ThinkPad conectada mediante el canal de gestión autenticado existente;
   comprobar en ella identidad, IP actual y ruta a Zephyrus. No deducir su IP de
   cachés/DHCP históricos ni abrir un rango como sustituto.
2. Fijar IP/interfaz de Zephyrus, origen HTTPS/SAN y certificado vigente. El kit
   antiguo de noviembre estaba vencido; no reutilizarlo sin rotación aprobada.
3. Disponer de un **receptor de lectura que aplique autenticación y ACL**. El
   gateway anterior usa cookies y no reenvía Bearer; su contrato rechaza upstream
   5079. No es ese receptor. El RAG 5079 mantiene identidad local desactivada:
   enviarle un token no activa autorización. No publicarlo detrás de un proxy que
   sólo valide el token y pierda los permisos por documento/audiencia.
4. Usar el receptor separado `Rag.Mcp.HttpsReadOnly`: abre el workspace con
   `Workspace.OpenReadOnly`, reutiliza `ReadOnlyDocumentLibraryAdapter` y la
   autenticación/ACL existentes, sin reenviar al 5079 sin identidad. Sólo mapea
   POST `/api/search`, con búsqueda léxica y citas de originales verificadas. No
   tiene UI ni administración, archivos completos o endpoints de operación/escritura.
   Rechaza credenciales que no sean exactamente `reader` de la biblioteca fijada;
   las audiencias y la revocación se aplican de nuevo en cada consulta/cita. Un
   cambio de revisión durante la lectura hace descartar la respuesta. Se probó con
   biblioteca sintética real de Core, no se activó contra la biblioteca viva.
5. Emitir sólo la credencial lectora de ese espacio, con caducidad y revocación.
   Transferirla por el canal privado autorizado una vez que ThinkPad esté disponible;
   no crear ni exportar credenciales productivas hacia un equipo desconectado.
6. Listener sólo en la IP LAN concreta y cliente exacto `/32` verificado. Si hace
   falta regla de firewall, debe ser específica por proceso, puerto, interfaz e IP
   del cliente mediante el procedimiento de aprobación del sistema. No hacer bind
   a todas las interfaces, ni abrir Internet/router, ni cambiar el perfil completo.
7. Desde ThinkPad: initialize/tools/list, consulta permitida con citas; negativos
   anónimo, token inválido/revocado, biblioteca ajena y administración. TLS normal,
   sin omitir nombre/cadena y sin instalar confianza global. Registrar cliente,
   versiones, SHA del ejecutable/DLL, origen, resultados y sólo metadatos del token.

Hasta completar los pasos 1–5 no se abre un listener LAN. No se solicita una nueva
autorización genérica: Juan ya autorizó MCP por HTTPS de ThinkPad a Zephyrus. La
identidad/dirección del cliente y un receptor que preserve ACL son requisitos
técnicos concretos, no una ampliación implícita de la exposición.

Rollback de la activación futura: detener sólo el receptor creado para MCP,
revocar su credencial, retirar sólo su regla de firewall si se creó y quitar del
cliente la entrada MCP y sus archivos públicos de confianza. No hay raíz global
instalada por este procedimiento que deba desinstalarse. Nunca detener 5079 como
parte de este rollback.

## Prueba aislada reproducible

Con .NET 10 y los componentes ya disponibles:

```powershell
dotnet build tests/Rag.Mcp.Bridge.Tests/Rag.Mcp.Bridge.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
dotnet publish src/Rag.Mcp.LocalReadOnly/Rag.Mcp.LocalReadOnly.csproj -c Release -r win-x64 --self-contained true -o artifacts/mcp-client -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
dotnet publish src/Rag.Mcp.HttpsReadOnly/Rag.Mcp.HttpsReadOnly.csproj -c Release -r win-x64 --self-contained true -o artifacts/mcp-reader-server -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
dotnet artifacts/bin/Rag.Mcp.Bridge.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/mcp-proart-qa artifacts/mcp-client/Rag.Mcp.LocalReadOnly.exe artifacts/mcp-reader-server/Rag.Mcp.HttpsReadOnly.exe
```

Usar evidencia nueva y aprobación normal de sockets loopback cuando corresponda.
La suite usa datos inventados, claves CA/servidor de ensayo en memoria, certificado
público en la evidencia, credenciales efímeras revocadas y middleware real de acceso
Windows/servicio. El ejecutable autocontenido hace initialize/tools/list y consulta
real por HTTPS con la CA acotada. El resultado de búsqueda es sintético: no prueba
la biblioteca viva, un teléfono ni un equipo cliente físico. Los controles de IP
usan contextos sintéticos; no abren una interfaz LAN. No hay copia de datos ni
modificación de 5079, firewall, perfiles, DNS, Tailscale o confianza global.

## Receptor separado

Publicar `src/Rag.Mcp.HttpsReadOnly` como aplicación propia (sin sustituir Rag.Web)
y configurar `mcp-reader-https/1` con estas referencias locales absolutas:
`bindAddress` (IP privada exacta de Zephyrus), `clientAddress` (IP exacta verificada
de ThinkPad), `port` (distinto de 5079/5197), `state` (workspace existente, siempre
abierto en sólo lectura), `library` (ID fijo), `credentialDirectory` (separado del
workspace), `accessPolicy` (política de audiencia compatible), `certificate` y
`certificatePasswordEnvironment` (nombre de variable, nunca su valor).
No se copian datos, ni se reindexa ni se cargan modelos. El directorio de configuración,
credenciales y PFX requiere permisos de escritura limitados al administrador del
despliegue. No dar una audiencia a la credencial por inferencia: una fuente restringida
que no le corresponda debe permanecer invisible.

```powershell
Rag.Mcp.HttpsReadOnly.exe --config C:\Apps\RAG-MCP-Server\reader.json
```

El arranque falla cerrado si faltan publicación, lector vigente del espacio exacto,
CA/servidor válido para la IP, referencias o configuración. No inventa un token ni
un scope. El único tool que este receptor habilita funcionalmente es
`rag_search_library`; el puente conserva su catálogo anterior para otros servidores,
pero los endpoints de operaciones no se habilitan en este receptor.

La suite adicional publica un Markdown sintético en Core, consulta su original con
cita, comprueba que ninguna lectura modifique los hashes del estado, retira acceso y
cambia audiencia para probar la no exposición, revoca el token y rechaza anónimo,
otra biblioteca y credencial contribuidora. No es una prueba física de ThinkPad.

La preparación local de la credencial se hace con `scripts/mcp/New-ReaderCredential.ps1`
(PowerShell 7), sólo una vez que se haya verificado el destino y el scope:

```powershell
./scripts/mcp/New-ReaderCredential.ps1 -ApplicationDirectory C:\Apps\RAG-MCP-Server -Config C:\Apps\RAG-MCP-Server\reader.json -Name thinkpad-reader
```

El script usa un pipe privado al modo local `--create-reader`, no imprime el token,
lo guarda cifrado por DPAPI en LOCALAPPDATA con ACL de usuario/SYSTEM/administradores
y sólo informa ID, caducidad y ruta del archivo cifrado. La concesión está fijada a
`reader` de la biblioteca del config y siete días; no admite administrador, comodín
ni SQL como parámetros. El almacén del receptor conserva sólo la huella del token.
No ejecutar el modo interno directamente ni redirigir su salida a archivos/logs.
El archivo DPAPI es de ese usuario/equipo: copiarlo a ThinkPad no la configura. La
entrega posterior del token debe usar el canal privado autenticado autorizado y
terminar en el entorno protegido del cliente; nunca chat/Git/Biblioteca/OneDrive.

La revocación local usa la misma concesión fija y sólo acepta un ID emitido por el
usuario actual; no devuelve el secreto y no se expone por HTTP/MCP:

```powershell
Rag.Mcp.HttpsReadOnly.exe --revoke-reader C:\Apps\RAG-MCP-Server\reader.json --id ID-DE-LA-CREDENCIAL
```

Las escrituras administrativas locales de este almacén separado se serializan con
un lock exclusivo; nunca se comparte el almacén de credenciales del 5079. Si la
preparación cifrada falla, revocar su ID antes de reintentar. La revocación se aplica
al siguiente acceso sin reiniciar el receptor. Después de revocar, retirar sólo
el archivo DPAPI propio si ya no se necesita. No editar el JSON a mano.

Con el tercer argumento de la suite se ejecutan ambos paquetes como PIDs separados:
cliente STDIO → HTTPS → receptor → biblioteca Core real de ensayo, con cita literal.
El PFX cifrado de prueba sólo existe temporalmente en el TEMP local y se retira al
cerrar; no se escribe una clave privada en los artefactos de entrega o OneDrive.
El receptor de ensayo se cierra por su stdin local con `stop` (no es una ruta HTTP
ni una herramienta MCP). En producción, el supervisor local conserva ese canal de
cierre o detiene exclusivamente el PID del receptor; nunca 5079.

## Cambio de cliente de esta ronda

La validación física pasó de ProArt a ThinkPad por instrucción de Juan. La ThinkPad
no aparece aún en el canal de gestión. No se abrió un listener ni una regla para
ProArt y no se transfirieron credenciales; no hay una ruta ProArt que retirar.
Las pruebas locales usan clientes genéricos y permanecen válidas como aislamiento,
no como evidencia de una ThinkPad conectada. Antes de cualquier activación, verificar
la identidad y dirección actual de ThinkPad por el canal autenticado; nunca usar la
IP de ProArt ni toda la red como sustituto. El código no reconoce un equipo por su
nombre escrito en la configuración: IP exacta más credencial lectora y TLS son
controles adicionales al reconocimiento del equipo por el operador.
