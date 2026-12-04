# Recuperación portable de raíces ABL y Git locales

Fixtures propios, sin AVM, base, modelos o repositorios remotos. Un solo checkout RAG.
Requiere Windows, .NET10, Git, Node con WebSocket y Edge ya instalado. Usa solo un
output nuevo de ensayo en una unidad local, separado de toda instancia de usuario.
La aplicación nunca copia código: **el arnés** crea copias Git/ABL sintéticas para
representar raíces ya autorizadas en destino. Sólo se publica código de prueba.

```powershell
dotnet build tests/Rag.Portable.Code.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Portable.Code.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/portable-code-nuevo edge
```

El comando crea perfil/PROPATH (relativo y absoluto), catálogo, análisis y linaje con
citas verificables. Ejecuta preflight y restauración por CLI con `--root-map` JSON,
comprueba rollback y niega raíces omitidas, colisiones, escapes, escritura bajo origen,
commit/bytes distintos, perfil cambiado y modificación de includes. El arnés retira
su donante a `donor-offline` después de cotejar que el producto no lo escribió.
El análisis restaurado es de solo lectura; los permisos del catálogo siguen vigentes.
Se conserva la identidad histórica: las raíces físicas del destino no son un perfil
nuevo ni otra sesión observada de AVM. El servicio HTTP usa las rutas/assets reales
Web con proveedor de embeddings sintético no invocado y política/identidades de ensayo.

El hijo Edge usa un perfil propio, un puerto loopback libre (excluye5078/5079/5197)
y credenciales sintéticas recibidas por stdin. Comprueba rechazo anónimo/otro espacio,
Código → Linaje, resultado y cita original, proceso fresco y ausencia de código para
el lector sin permiso. Sus procesos se cierran en `finally`. Una restricción del
entorno se atiende por la aprobación normal; no se cambian red o protecciones.

Se guardan `checks.json`, `preview.json`, `cli.json`, `root-map.json`, `result.json`,
`edge/checks.json`, captura sintética, PIDs y recibo de cierre. Los directorios de
ensayo pueden contener tokens de prueba y no se incluyen en Git ni un instalador.
No se modifica5079, Ollama o la biblioteca real, ni se crean worktrees del RAG.
La regresión documental complementaria está en `Rag.Portable.Recovery.Tests`.
No acredita otro equipo físico, Server2016, repositorios materializados, nuevas
capturas AVM o aceptación F2. Consultar límites en `docs/RECUPERACION_PORTABLE.md`.
