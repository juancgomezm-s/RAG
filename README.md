# RAG

Plataforma local de conocimiento en C# y .NET 10. Combina recuperación documental y citas, ilustraciones opcionales de PDF, análisis de código e importación explícita de evidencia de ejecución. Conserva la distinción entre posibilidades estáticas y observaciones capturadas.

Conector opt-in OpenEdge 11.7 con ODBC x86 desde la Web x64: [configuración y prueba contra Sports2000 real](tests/Rag.OpenEdge.Odbc.Tests/README.md). Mantiene TLS validado, catálogo SELECT del host y el flujo de revisión/auditoría de Bases remotas.

Este árbol público contiene código de aplicación, adaptadores del worker PDF y pruebas sintéticas. Las bibliotecas, documentos, índices, estados guardados, credenciales, pesos de modelos, ejecutables nativos, capturas de laboratorio y corpus externos se suministran por separado. Los arneses históricos vinculados a esos insumos quedan excluidos.

## Compilación

La plataforma validada es Windows x64 con el SDK .NET 10 seleccionado por global.json. Compilar no necesita modelos ni servicios. La solución incluye el adaptador MCP de solo lectura y pruebas de contratos y proveedores.

El adaptador opcional de inferencia nativa fija un inventario de runtime. Proporciona un directorio local autorizado con los archivos relativos bin/... enumerados en src/Rag.Inference.OmniIk/native/omniik-runtime-manifest.json:

```powershell
./tools/Prepare-NativeRuntime.ps1 -RuntimeDirectory $env:RAG_NATIVE_RUNTIME_DIR
dotnet build Rag.sln -c Release --nologo -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false
dotnet artifacts/bin/PublicSourceChecks/Release/net10.0/Rag.IntegrationTests.dll
dotnet artifacts/bin/Rag.RemoteData.ContractTests/Release/net10.0/Rag.RemoteData.ContractTests.dll
```

El preparador verifica las huellas fijadas, conserva cualquier archivo existente que no coincida y no descarga ni ejecuta componentes. Los binarios nativos están excluidos de Git. Se conserva su aviso de licencia; los binarios no se redistribuyen aquí. Los paquetes Python y su implementación son dependencias externas; sus versiones están en workers/docling_pdf/requirements.txt.

## Abrir un espacio local vacío

Elige un puerto loopback libre y un directorio de estado nuevo:

```powershell
$demoState = Join-Path ([IO.Path]::GetTempPath()) ('rag-empty-' + [guid]::NewGuid().ToString('N'))
dotnet artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll init --state $demoState
dotnet artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll --state $demoState --port 5088
```

Esto abre una interfaz vacía. Consultar requiere fuentes y proveedores autorizados configurados explícitamente. El repositorio no trae una biblioteca ni credenciales. Usa la interfaz normal y --help para configurarlos. Detén el proceso en primer plano con Ctrl+C.

## Alcance del snapshot

Se conserva el código de producto desplegado salvo una corrección de portabilidad: el demo sintético de Puntos usa el temporal del sistema operativo en lugar de una ruta del desarrollador. Mantiene su prefijo dedicado, modo explícito y marcador; no afecta al arranque Web ordinario.

La licencia existente del repositorio se conserva sin cambios. El éxito de pruebas sintéticas no acepta un corpus empresarial representativo ni autentica evidencia capturada.
