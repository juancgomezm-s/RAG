# RUN VALUE e includes: regresión

```powershell
dotnet build tests/Rag.Include.Run.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Include.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/include-run-qa
dotnet artifacts/bin/Rag.Include.Run.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/include-run-qa
```

Requiere salida nueva. La primera orden de ejecución fabrica fuentes y estados,
sin AVM ni base. Para contrastar el laboratorio existente del generador
`tests/Rag.Sports2000.ReadOnly.Pilot`, agregue su raíz local como segundo
argumento de esa orden (contiene `source`, `capture`, `hashes.json` y recibo).
Fija hashes de fuentes, PREPROCESS, DEBUG-LIST, trazas y referencia antes de
comparar. No abre/copia la base ni vuelve a ejecutar OpenEdge. No publique las
salidas de laboratorio o sus rutas.

Sobre Main 1fcbb44 se reprodujo `Unknown`/cero candidatos y ausencia de la nueva
lectura por reflexión, antes de modificar producto. El arnés actual conserva
ese control inicial; con el nuevo método comprueba ambos nombres y mantiene
selección desconocida. Los contratos y mapas históricos no cambian.

Edge usa la Web completa, perfil propio, puerto loopback libre distinto de
5078/5079/5197 y credenciales efímeras por stdin, revocadas al concluir. El
proveedor de embeddings de montaje no se usa: no hay inferencia. Valida el
recorrido Código → Linaje → llamadas → orígenes → cita, autorización real y
rechazo después de cambiar perfil/retirar fuente. Cierra sus procesos. Requiere
Windows, Edge instalado y autorización del listener de prueba; respeta una
denegación. El arnés retira su fuente al final: repetir requiere otra salida.

En Core se verifican también PROPATH AB/BA, defines distintos o ausentes,
argumentos/rutas, Windows-1252 con `€`/acentos, fuentes/activaciones cambiadas y
asignaciones de otro procedimiento o posteriores a la llamada. La referencia
nativa queda como contraste, nunca como selección de la consulta estática.

Ver [contrato y alcance](../../docs/F2_RUN_INCLUDES.md).
