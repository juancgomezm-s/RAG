# Propagación de hechos en ingesta F2

Fixtures ABL y esquema propios; sólo análisis de texto. No ejecuta ABL, modelos, TAS ni datos reales. No instala herramientas, crea worktrees o toca el servicio 5079.

Desde la raíz del checkout, con SDK .NET 10, Node con WebSocket y Edge instalados:

```powershell
dotnet build tests/Rag.RulePropagation.Tests/Rag.RulePropagation.Tests.csproj -c Release --ignore-failed-sources -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.RulePropagation.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/rule-propagation-core-nuevo
dotnet artifacts/bin/Rag.RulePropagation.Tests/Release/net10.0/Rag.IntegrationTests.dll web-prepare artifacts/rule-propagation-core-nuevo
dotnet artifacts/bin/Rag.RulePropagation.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/rule-propagation-core-nuevo-browser
```

El directorio Core y su hermano `-browser` deben ser nuevos. La suite llama primero `Workspace.AnalyzeRuleIngestion` y conserva `dossier-before-query.json` antes de cualquier consulta. Prueba A→B→A/A→C, citas reales, un control de una visita que no lleva el hecho a C, dos órdenes de cola equivalentes, finitud, presupuestos, cancelación del productor con callback determinista, reinicio/replay, misma topología sin el hecho guardado, catálogo omitido/incompatible, destino dinámico sin resolver, perfil obsoleto y sello alterado. No usa sleeps para ordenar la cancelación.

Para verificar compatibilidad v1 puede darse un tercer argumento a `suite`: directorio de una corrida `baseline` **de la versión anterior** con su `dossier-before-query.json` y `state`. Se preserva el expediente v1 y se genera `/2` con otro id. No convertir un expediente v2 a v1 a mano.

La captura roja original se obtuvo en Main `9b930ca`: modo `baseline` terminó con error esperado después de guardar `baseline.json`, porque el inventario estaba completo y contenía AlreadyVisited pero el expediente no tenía contexto B en C. En la versión nueva ese modo deja de servir de rojo; no se simula una ejecución antigua.

`web-prepare` registra la fuente sintética mediante el control existente de fuentes administradas y monta su estado de análisis en lectura. `edge` usa el binario Web real, puertos aleatorios de loopback (excluye 5078/5079/5197/11434), un perfil Edge propio y credenciales lectoras efímeras con/sin permiso de esa fuente. Los tokens viajan por stdin y se revocan al terminar, nunca por argumentos/chat/Git. Requiere Windows y permiso normal para procesos/sockets locales; una denegación se informa sin eludirla.

La prueba navega Código → Esquemas → Usos → expediente sellado → contexto C → cita B; comprueba identidad de perfil/generación, ausencia de generación al abrir, permiso negativo y retiro de fuente/cita directa. La operación interna `retire` sólo modifica el registro de esa fixture, no es un endpoint nuevo del producto. Guarda capturas y `closed.json`; detiene únicamente sus procesos. No acredita un teléfono, otro equipo físico o runtime ABL.

Regresión afectada:

```powershell
dotnet build tests/Rag.F2.Verification.Tests/Rag.F2.Verification.Tests.csproj -c Release --ignore-failed-sources -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.F2.Verification.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/f2-regresion-nueva
```

Contrato y límites: [F2_DES012_PROPAGACION.md](../../docs/F2_DES012_PROPAGACION.md). Son controles de ingeniería de una clase de contextos potenciales, no reglas empresariales adjudicadas ni aceptación F2.
