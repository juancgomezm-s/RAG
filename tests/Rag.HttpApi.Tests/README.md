# Prueba del adaptador HTTP OpenAPI

Sólo datos propios sintéticos. No usa Memgraph, Bolt, inferencia ni bibliotecas del usuario. No instala dependencias ni modifica red o servicio activo. Ejecutar desde la raíz del checkout.

```powershell
dotnet build tests/Rag.HttpApi.Tests/Rag.HttpApi.Tests.csproj -c Release --ignore-failed-sources -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.HttpApi.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/http-api-core-nuevo
dotnet artifacts/bin/Rag.HttpApi.Tests/Release/net10.0/Rag.IntegrationTests.dll prepare artifacts/http-api-web-nuevo
dotnet artifacts/bin/Rag.HttpApi.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/http-api-web-nuevo
```

Los directorios de `suite` y `prepare` deben ser nuevos; `edge` recibe el de `prepare`. El arnés deja resultados y capturas locales en `edge/`. Cierra sólo sus procesos Web/Edge y sus dos servidores al concluir; `closed.json` recoge el cierre. El perfil Edge es temporal y propio, no el perfil del usuario.

La prueba Core usa `HttpMessageHandler` controlado, con orígenes HTTPS ficticios; no es un handshake TLS. Cubre límites, parámetros, procedencia, referencias remotas, respuestas inválidas, cambio contractual, repetición, revocación en vuelo, reinicio y corrupción del catálogo.

La prueba Edge requiere Windows, identidad Windows de prueba, Node con `fetch`/`WebSocket` y Edge ya instalados. Arranca el binario Web construido, con política de administrador únicamente para la identidad que ejecuta el ensayo y una credencial lectora sintética que se revoca al terminar. Usa autenticación Negotiate real, un perfil de navegador aislado y puertos aleatorios en `127.0.0.1`; no usa 5078/5079/5197/11434. La opción de autenticación del perfil propio se limita a loopback. Los proveedores son HTTP con la excepción explícita `fixture-*`, no APIs reales.

Recorrido: Administración → Conectores, importar JSON, revisar exclusiones, aprobación explícita sin HTTP, revisión de parámetros sin HTTP, lectura visible y procedencia de dos servicios diferentes, cambio de fuente sin residuos, denegación anónima/lectora, revocación y reinicio. Captura a 1440×1100 y 390×844 emulados; no es prueba en teléfono físico.

La aplicación no debe estar ejecutándose desde esos directorios de prueba. El arnés necesita permiso para sus sockets loopback y procesos propios; si la política lo deniega, se informa como prueba no ejecutada, sin otra vía para eludirlo.
