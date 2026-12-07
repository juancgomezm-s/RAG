# Identidad nominal de tabla temporal en RUN local literal

Contratos nuevos: `abl-data-access/12` y `data-lineage/5`. Los resultados
guardados `/11` y `/4` se validan con sus contratos anteriores, sin añadirles
identidad ni reinterpretar sus relaciones. Las propiedades nuevas se omiten
cuando son null, conservando la serialización histórica. Los binarios anteriores
no soportan estos nuevos contratos; no se promete compatibilidad hacia atrás
del ejecutable antiguo con estado nuevo.

## Subconjunto

`RUN archivo.p (…, INPUT-OUTPUT TABLE nombre BY-REFERENCE)` y formal
`DEFINE INPUT-OUTPUT PARAMETER TABLE FOR nombre [BY-VALUE].` en procedimientos
externos simples. Firma posicional completa, mismo modo y tipos escalares,
perfil 11.7 conocido, PROPATH ordenado, snapshot y catálogo fijados. Debe
resolverse la misma declaración física de TEMP-TABLE por ocurrencia de un
include sólo declarativo; se conservan sus campos/tipos/extents. Dos declaraciones
independientes con campos iguales no acreditan esta identidad.

La localidad es **sintaxis de invocación literal sin ON/IN/ASYNC u otra cola**,
no una deducción por repositorio, conexión PASOE, ruta física o nombres iguales.
El destino del grafo sigue siendo candidato, no prueba del programa realmente
cargado. La arista describe el contrato si esa llamada local se ejecuta; no
importa una observación de otra sesión ni acredita ejecución del código analizado.

Código → Linaje muestra formal y real con citas de llamada, argumentos,
declaración e includes:

- `TableLocalSharedInstanceCandidate`: sin BY-VALUE en el formal, la instancia
  del llamador se comparte **durante la llamada local**.
- `TableFormalValueCopyCandidate`: BY-VALUE en el formal impone copia aunque el
  argumento use BY-REFERENCE. Se representan ambas direcciones INPUT-OUTPUT.
- `TableReturnCheck` Pending: firma, visibilidad, identidad de declaración,
  perfil o forma insuficientes. Nunca se elige por semejanza de filas.

Se mantiene OUTPUT TABLE nominal por copia y sus relaciones existentes. El
HANDLE escalar INPUT usado por el control de firma es un tipo nominal; su valor
no resuelve TABLE-HANDLE ni destinos dinámicos. Las asignaciones temporales no
se convierten en escrituras físicas ni las aristas de identidad en flujo de
valores/reaching definitions.

Fuera del corte: remoto, procesos distintos, RUN VALUE, destino ambiguo,
BIND, TABLE-HANDLE, REFERENCE-ONLY, firmas INPUT solas, macros/includes generales,
declaraciones independientes, contratos sin catálogo/perfil y otros modos.
Permanecen sin enlace de identidad/copia nuevo; Pending o incertidumbre existente.

## Referencia independiente y reproducción

La referencia indicada de [ABL 11.7, p. 954](https://docs-be.progress.com/bundle/oe-pdfs-117/raw/resource/enus/openedge-abl-reference-117.pdf#page=954)
se contrasta ejecutando el código propio, no con el parser del RAG. La explicación
de [BY-VALUE en el formal](https://documentation.progress.com/output/ua/OpenEdge_latest/dvref/parameter-definition-syntax.html)
también documenta la precedencia; esa página latest no sustituye la prueba 11.7.

`Invoke-IdentityNative.ps1` exige el AVM 11.7 fijado por hash, raíz local nueva,
INI/PF/PROPATH aislados y procesos limitados a 30 s. No conecta ninguna base.
Dos casos tienen caller, include, instanciación, parámetros y lógica iguales;
sólo cambia BY-VALUE en el formal. Dentro de la llamada compara dos handles
válidos de TEMP-TABLE. Ambos terminan con las mismas dos filas, pero sólo el
primero comparte handle. Las filas son control de copia/resultado, nunca oráculo
de identidad. Conserva PREPROCESS, XREF, DEBUG-LIST, diagnósticos, parámetros,
versión, PIDs cerrados y hashes locales; no se publica r-code ni capturas nativas.

Desde la raíz del checkout, PowerShell 7 y salidas nuevas:

```powershell
pwsh -NoProfile -File tests/Rag.Abl.TableReturn.Tests/Invoke-IdentityNative.ps1 `
  -InstallationRoot $env:DLC -OutputDirectory $nativeOutput
dotnet build tests/Rag.Abl.TableReturn.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false
dotnet artifacts/bin/Rag.Abl.TableReturn.Tests/Release/net10.0/Rag.IntegrationTests.dll `
  identity $coreOutput $nativeOutput
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll `
  prepare-table-identity "$coreOutput/shared"
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll `
  edge "$coreOutput/shared-browser"
```

Para la copia, usar `prepare-table-identity-copy "$coreOutput/forced-copy"` y
`edge "$coreOutput/forced-copy-browser"`. El runner emite credenciales lectoras
ficticias por stdin, usa Web completa y Edge con perfil de prueba, puertos
loopback efímeros y cierra sus procesos. No requiere modelos ni modificar 5079.
El tercer argumento opcional del modo identity permite verificar un baseline
guardado `/11`-/4. Para reproducir rojo usar la base anterior y `--baseline`
para capturarlo sin atribuir éxito; después ejecutar sin esa bandera.

La aceptación empresarial F2/19 ACE, corpus representativo, otros entornos y
parámetros de admisión siguen separados. Este laboratorio sin BD no demuestra
paridad con TAS/PASOE, identidad remota ni reglas empresariales.
