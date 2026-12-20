# Expediente parcial accesible desde Código

Regresión propia del acceso de revisión a un expediente sin mapa de esquema.
No incluye código, HTML, base, esquema ni trazas de Progress. No ejecuta ABL ni
modelos; la prueba de compatibilidad AVM del caso oficial fue separada y local.
Ver [diagnóstico y fuentes](../../docs/F2_PRODATASET_PUBLICO.md).

Desde el checkout, .NET10/Node/Edge existentes, directorios nuevos:

```powershell
dotnet build tests/Rag.ProDataSet.Discovery.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.ProDataSet.Discovery.Tests/Release/net10.0/Rag.IntegrationTests.dll fixture artifacts/prodataset-own artifacts/prodataset-own-analysis
dotnet artifacts/bin/Rag.ProDataSet.Discovery.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/prodataset-own artifacts/prodataset-own-analysis
```

`fixture` crea únicamente variables, un manejador CLOSE propio con receptor
handle no confirmado y un catálogo ficticio mínimo. Usa Scan/AnalyzeRuleIngestion reales, sin oráculo ni explicación
como entrada; conserva un expediente Partial antes de abrir la Web. No afirma
que esa fixture sea el ejemplo oficial o una regla de negocio.

Edge levanta la Web real en loopback/puerto efímero, con estado, documentos y
perfiles QA separados del código. Las credenciales de lectura ficticias van por
stdin y se revocan al terminar; no se guardan en el repositorio ni se imprimen.
Comprueba el enlace visible, ausencia de reporte distinguida de vacío, API
autorizada, denegación por otra fuente, perfil/generación obsoletos, estado sin
mutaciones al leer y retiro del origen que niega metadatos también tras recarga.
El cierre usa CDP Browser.close sobre el perfil propio y cierra el host propio.

Produce `checks.json`, `result.json`, `rendered.json`, captura y `closed.json`.
El estado Web QA se crea en `<output>/web-state`, y sus documentos vacíos en
`<output>/web-state-documents`, sin compartir configuración entre ensayos.
Los recibos históricos conservan sus rutas originales. Tras conservar la evidencia, retirar sólo estados,
perfiles y temporales propios cerrados a Papelera. No tocar 5079 ni servicios.

Para un corpus **local ya autorizado**, `analyze <record> <output>` acepta
`<record>/assembled` con `entry.p`, sus `.p/.i` y `schema.df`. Debe prepararse y
sellarse una referencia independiente **antes** de esa llamada. El analizador
no abre el archivo de referencia. `prepare` sólo sirve para terminar el catálogo
QA de un análisis existente sin regenerarlo; no repetir sobre un catálogo ya
registrado. `edge ... baseline` registra la ausencia del enlace en una versión
anterior, no se usa como prueba verde de producto.

La clase de prueba preserva el comportamiento seguro actual. Si el parser llega
a soportar el bloque en otro contrato, habrá que adaptar el control para probar
otro expediente genuinamente parcial; no forzar Partial artificialmente ni
convertirlo en una regla validada.

Desde estructura /11 el receptor literal THIS-PROCEDURE ya se delimita; la
regresión parcial usa el receptor no confirmado en vez de fingir que esa forma
continúa fallando. El `recipe.Key` fija también el contrato estructural usado,
para no reutilizar un expediente anterior de otro contrato.

`analyze <record> <output> <native-receipt.json>` admite opcionalmente el
[contraste nativo de includes](../Rag.Abl.IncludeCase.Tests/README.md). Verifica
versión, cierre, resultados, hashes y fuente antes de fijar la política Windows
ASCII en un **perfil nuevo**. Sin recibo no cambia el perfil histórico. Las
pruebas Edge incluyen ahora que editar el perfil existente en Código/repositorio
y normalizar una carga conserva esa declaración; no se guarda un cambio real.

Control /3 permite ahora un reporte presente pero desconocido: Edge coteja la
presencia y estados con el expediente sellado antes de abrir la Web, en vez de
exigir siempre `report=null`. La clave del recipe incluye las versiones de
estructura y control; un cambio de contrato prepara un expediente distinto,
sin reinterpretar el anterior ni cambiar fuentes/referencia esperada.
