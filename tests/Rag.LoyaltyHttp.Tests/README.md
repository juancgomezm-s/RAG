# Puntos por periodo HTTP: pruebas propias sintéticas

Desde la raíz del único checkout, con .NET 10, Node con fetch/WebSocket y Edge instalados. No se instala nada, no se descarga un modelo y no se modifica 5079, Ollama, firewall, red o biblioteca del usuario.

```powershell
dotnet build tests/Rag.LoyaltyHttp.Tests/Rag.LoyaltyHttp.Tests.csproj -c Release --ignore-failed-sources -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.LoyaltyHttp.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/loyalty-core-nuevo
dotnet artifacts/bin/Rag.LoyaltyHttp.Tests/Release/net10.0/Rag.IntegrationTests.dll prepare artifacts/loyalty-web-nuevo
dotnet artifacts/bin/Rag.LoyaltyHttp.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/loyalty-web-nuevo
```

`suite` y `prepare` necesitan directorios nuevos. El primero utiliza un transporte controlado y barreras `TaskCompletionSource`, no sleeps para provocar carreras. Verifica ámbito/identidad antes de la llamada y al devolver, incluyendo revocación de rol simulada, concesión caducada sin llamadas, mapeo/catálogo, respuestas cruzadas, tipo/fecha/corte, cero frente a desconocido y rechazo del dispatcher sin capacidad de lectura. El contador de modelo de esta prueba Core es estructural: la clase no depende de inferencia. El contador de red/modelo efectivo se prueba en Edge.

`prepare` requiere Windows. Crea una política exclusivamente sintética: identidad actual como lector de `library:qa` y SID administrador de recuperación ficticio no utilizado. No cambia usuarios ni permisos de Windows. La autorización de consulta usa concesiones explícitas de SID/red/sujeto. La credencial lectora adicional se entrega a Node por stdin y se revoca al terminar; no se imprime ni se pasa en argumentos.

`edge` arranca la Web real desde el build y dos servidores propios loopback: proveedor ficticio y contador de llamadas a modelos. Usa puertos aleatorios excluyendo 5078/5079/5197/11434, perfil Edge aislado y Negotiate sólo en 127.0.0.1 para ese perfil. Si la política deniega sockets, se informa como no ejecutado sin eludirla. Un servidor externo representa la fuente; no es Memgraph ni un simulador de su API propietaria. Los modos internos `seal`/`change-contract`/`revoke` preparan o cambian sólo el catálogo ficticio por la clase real del producto; no son comandos de administración publicados al usuario.

Recorrido real: `/ask.html` → bloque de periodo → sujeto/fechas → Consultar periodo → fuente/corte; luego segunda red/cero, desconocido, parcial, caída, recuperación, revocación de la concesión con respuesta retenida mediante barrera, actualización y cambio real del contrato, reinicio con opción apagada. El lector no accede a `/api/http-api/sources`. El servidor fija red/sujeto, no confía en un campo de red del cliente. Se comprueba que denegaciones/cambio contractual no llamen al proveedor y que ninguna lectura llame al modelo.

Los resultados/capturas y `closed.json` quedan en la salida `edge/`, ignorada por Git. Se cierran únicamente los procesos propios. Escritorio 1440×1100 y móvil 390×844 emulado; no acredita teléfono físico ni identidad de un segundo equipo. El host usa una biblioteca sintética inicialmente vacía; ese estado se muestra separado del resumen transaccional. Las reglas y datos ficticios de ambas redes están sólo en el arnés.

Regresión focalizada:

```powershell
dotnet build tests/Rag.HttpApi.Tests/Rag.HttpApi.Tests.csproj -c Release --no-restore -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.HttpApi.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/http-api-regresion-nueva
node --test tests/Rag.F7.Product.Tests/product-ui.test.cjs
```

Guía de habilitación y límites: [HTTP_API_PUNTOS_PERIODO.md](../../docs/HTTP_API_PUNTOS_PERIODO.md).

El mismo Edge incluye la [fixture propia de corrección tardía](late-correction.fixture.json):
mismo período, dos cortes fechados, corrección de puntos/cancelación posterior,
replay del corte anterior y límites inclusivos. El proveedor calcula sus respuestas
con versiones por fecha de registro; las expectativas son literales y anteriores
al RAG. Se conserva el hash del fixture y de cada respuesta/corte. El cliente no
elige `as-of`; sólo el proveedor de prueba cambia de instantánea. Esto no acredita
historia ni transacciones de una API real. [Expediente F2](../../docs/f2-admision/puntos/README.md).
