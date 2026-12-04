# RUN observado de laboratorio

Prueba del contrato `abl-laboratory-runs/1` en Core y en la Web completa, con Edge
headless instalado y perfil propio. No descarga componentes ni ejecuta OpenEdge.

```powershell
dotnet build tests/Rag.Laboratory.Run.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Laboratory.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/run-lab-synthetic
```

Para contrastar una captura nativa **ya generada** por
`tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1`, pase su raíz local como tercer
argumento de `suite`. Debe contener `source`, `capture`, `receipt.json` y
`hashes.json` originales. Sólo se copian fuentes, recibos y artefactos acotados de
traza/anclas al estado descartable; no se abre ni copia la base.

```powershell
dotnet artifacts/bin/Rag.Laboratory.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/run-lab-native $rutaLaboratorio
dotnet artifacts/bin/Rag.Laboratory.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/run-lab-native
```

Las salidas deben ser nuevas. `edge` usa puerto loopback libre, middleware real de
identidad, credenciales lectoras efímeras por stdin y las revoca al terminar.
Retira únicamente la fuente de prueba al final: para repetir se requiere otra
salida de `suite`. Cierra sus procesos y guarda controles/capturas locales. No
usa el perfil Edge personal ni 5078/5079/5197. Requiere Windows y permiso para el
listener y navegador de pruebas; no elude una denegación.

El modo sin tercer argumento fabrica **todos** los artefactos y el recibo: prueba
validación y presentación, nunca acredita una ejecución nativa. El modo nativo
importa las capturas originales; tampoco vuelve a ejecutar AVM. No suba las
salidas ni el laboratorio a Git. La QryInfo nativa se contrasta sólo si el
laboratorio adjunta los artefactos de `probe` esperados por este generador.

Ver [contrato y límites](../../docs/F2_RUN_LABORATORIO.md).
