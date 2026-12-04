# Recuperación portable — prueba local aislada

Requiere .NET 10, Node con WebSocket, Edge y el Python/Docling ya instalado.
No descarga dependencias, inicia modelos, ejecuta ABL o usa documentos del usuario.
El PDF de control lo genera código propio. Nunca usar un perfil, biblioteca o puerto
operativos; no se modifica 5079, LAN o el instalador.

```powershell
dotnet build tests/Rag.Portable.Recovery.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
& $env:RAG_QA_PYTHON -B tests/Rag.Pdf.Citation.Tests/make-fixtures.py artifacts/portable-fixtures-nuevos
$env:RAG_PORTABLE_QA_PARENT = 'C:\RutaLocalPermitida\Ensayos' # padre existente, fuera de sincronización
dotnet artifacts/bin/Rag.Portable.Recovery.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/portable-suite-nueva artifacts/portable-fixtures-nuevos/v1.pdf $env:RAG_QA_PYTHON
node tests/Rag.Portable.Recovery.Tests/edge.cjs artifacts/portable-suite-nueva/lab.json artifacts/portable-edge-nuevo
```

Los destinos de evidencia deben ser nuevos. Seleccionar explícitamente un padre que
persista entre procesos: algunos sandboxes eliminan su Temp al terminar cada comando.
No modificar ACL para sortear un rechazo: el arnés crea datos con los permisos heredados,
y el producto exige que el destino no los amplíe. Los sockets/Edge requieren la aprobación
normal de ejecución cuando la política los restringe; una denegación no se rodea.

`suite` genera dos bibliotecas, legacy y SQLite, extrae un PDF propio e ingiere su figura,
revoca un documento y restringe el PDF por audiencia. Ejecuta la CLI real de exportación,
preflight/restauración y sus negativos. Tras comprobar que las operaciones no cambiaron
bytes del origen, **el arnés**, no el producto, renombra su donante ficticio para demostrar
que las rutas antiguas están ausentes. Conserva el donante retirado y el recibo local.
Contrasta publicación, citas, PNG, ACL, configuración y borrador de conector deshabilitado.
Prueba reversión a cuarentena y rechazo ante trabajo nuevo. El respaldo legacy también
debe seguir restaurándose únicamente en su ruta original ausente.

`edge` abre Preguntar con el estado recuperado y procesos frescos. Comprueba ambas
bibliotecas, reinicio, píxeles de la figura, página, cita guardada y lector sin audiencia.
Se usan assets/rutas/Core reales en un host reducido con audiencia sintética fijada
por el servidor y embeddings constantes. No prueba un login productivo ni un modelo,
conector o equipo remoto. La configuración de generación se conserva como dato de
ensayo, sin activarla. Las figuras se leen del respaldo sin otra extracción.

El arnés detiene sus procesos y deja `checks.json`, capturas, PIDs y metadatos. Los
datos sintéticos se conservan en la ruta de `lab.json` para inspección/reproducción;
no constituyen worktrees ni otra instancia de uso diario.
