# Includes y perfil de comparación

Regresión propia del resolvedor real `Workspace.Bind`; los inventarios con dos
grafías son sintéticos, no una prueba de un filesystem Unix. No ejecuta ABL ni
aprueba F2. Comprueba orden PROPATH, colisiones, sombras excluidas/inaccesibles,
perfil sensible, límites de alcance y compatibilidad del estado histórico.

```powershell
dotnet build tests/Rag.Abl.IncludeCase.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.IncludeCase.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/include-own-checks
```

Un segundo argumento opcional admite un sobre histórico `workspace.json` para
comprobar hash, validación sin reinterpretación y el caso público local fijado.
Ese control requiere los archivos autorizados que el sobre referencia; no se
redistribuyen aquí. `baseline` es exclusivamente el modo rojo sobre la base sin
la propiedad nueva, no un resultado verde.

## Política explícita

En el JSON de perfil admitido por `scan --profile`, puede declararse
`"includePathComparison": "windows-ascii-ignore-case"` después de verificar la
plataforma del corpus. Sólo cubre rutas/prefijos ASCII de includes; conserva la
grafía original, el PROPATH ordenado y la ruta canónica del inventario. Colisiones
se marcan `Ambiguous`, incluso si una coincide exactamente. Una sombra excluida,
inaccesible o inestable no permite saltar al siguiente directorio. No amplía RUN.
No se infiere esta política del host ni autoriza acceder a una fuente.

`"ordinal"` declara comparación sensible. Sin la propiedad se conserva exactamente
la comparación, serialización y huella históricas. Añadirla cambia la identidad
del perfil/snapshot: no se reinterpretan reportes existentes. Lectores antiguos
estrictos rechazan el campo desconocido. Los editores Web conservan la declaración
existente; este corte no añade un selector para decidirla automáticamente.

## Contraste nativo opcional, sin base

`Invoke-Native.ps1` requiere la instalación local autorizada OpenEdge Windows
11.7.0.1388 y su ejecutable fijado por hash. Usa sólo dos includes propios con
marcadores distintos, cambia el orden de PROPATH, comprueba `OPSYS=WIN32`,
`NUM-DBS=0`, finalización y cierre de los procesos con plazo de 30 segundos.
No instala, conecta una base ni ejecuta el programa público.

```powershell
./tests/Rag.Abl.IncludeCase.Tests/Invoke-Native.ps1 -InstallationRoot $openEdgeLocal -OutputDirectory $freshProof -SourceProbeRoot $authorizedSource
```

`SourceProbeRoot` es opcional: sólo hace `SEARCH("dsOrderTT.I")` contra el corpus
local ya autorizado y compara la identidad por hash con su archivo físico `.i`.
Con esa prueba completa, el harness ProDataSet admite el recibo como cuarto
argumento de `analyze`: verifica recibo, artefactos y fuente antes de declarar la
política. No lee respuestas esperadas para construir el análisis.

Conservar recibos, hashes y salidas; retirar únicamente los estados/perfiles
propios cerrados a Papelera. No usar 5079, bibliotecas vivas ni fuentes ajenas.
