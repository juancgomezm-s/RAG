# Recuperación de catálogos de repositorios

Requiere Windows/ACL, .NET10, Git, Node/WebSocket y Edge ya instalados. Un solo Main.
No usa AVM, modelos, datos reales, una conexión Git remota ni servicios del usuario.

```powershell
dotnet build tests/Rag.Portable.Repositories.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Portable.Repositories.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/portable-repositories-nuevo edge
```

Usar salida nueva en una unidad local, dentro de `artifacts`. El arnés crea dos
repos Git ficticios y sirve el protocolo de descarga sólo mediante HttpMessageHandler
local en memoria. Se generan commits Git reales locales y archivos ABL propios;
no se simula una base de datos ni se presenta esto como ejecución OpenEdge.
El producto confirma y analiza esos snapshots antes del respaldo, separando los
metadatos del catálogo de los árboles. El arnés, no la aplicación, prepara las
copias externas y retira su donante tras comprobar que el producto no lo escribió.

Cubre exportación sin árboles/.git, CLI v3 con mapa, commit alterno con mismos
bytes, raíz ausente, ACL ampliada (cambio temporal sólo sobre archivo ficticio,
con restauración SDDL en finally), falta de anclaje, reversión y no rematerialización.
Cada fuente conserva sus propios IDs, tabla, archivo homónimo y cita. Un archivo
extra de la copia Git no entra al análisis. Se rechaza activar sincronización.

Edge usa el Web real, puerto loopback temporal y perfil propio. Las credenciales
sintéticas sólo llegan al hijo por stdin y se revocan al salir. Prueba Código/Linaje,
lectura de los dos resultados y citas, controles de escritura deshabilitados,
reinicio, anónimo/otro espacio denegado y revocación de la cita guardada. El helper
`retire` opera exclusivamente sobre el fixture local dentro de artifacts.

El estado, ZIP, capturas y tokens de ensayo quedan fuera de Git. Se guardan
`preview.json`, `checks.json`, `cli.json`, `result.json`, `edge/checks.json`, capturas
y `edge/closed.json`. El arnés cierra sus hosts/Edge. No modifica5079, Ollama, ZIP
ni red; no crea worktrees RAG. Las aprobaciones de sockets siguen el mecanismo
normal del entorno; un rechazo no se sortea.

Complementar con `Rag.Portable.Code.Tests` y `Rag.Portable.Recovery.Tests` para
raíces locales v2 y bibliotecas legacy/SQLite v1. No acredita otro equipo físico,
identidades distintas, servidor Git real, PASOE/TAS o aceptación F2.
