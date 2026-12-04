# Memoria de lectura del estado

Ejecutar desde la raíz con .NET 10 y una salida nueva. No usa modelos, servicios,
datos de usuario ni una biblioteca existente.

```powershell
dotnet build tests/Rag.Workspace.Memory.Tests/Rag.Workspace.Memory.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Workspace.Memory.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/workspace-memory-nuevo
```

Registra 1.000 textos propios mediante mantenimiento por lote. Compara el estado
cargado y sus identidades con la lectura anterior, incluyendo BOM UTF-8, UTF-16
en ambos órdenes y UTF-32 en ambos órdenes. Comprueba checksum, formato,
propiedades desconocidas, truncamiento, valor nulo, JSON adicional, límite de
128 MiB y fallo antes de reemplazar el archivo. Los rechazos conservan el archivo.

La regresión de asignaciones calienta cada camino y mide tres lecturas síncronas
con `GC.GetAllocatedBytesForCurrentThread`. El control anterior reproduce
`ReadAllText → Decode → checksum → Decode → Validate`. La lectura de producto
debe asignar como máximo el 80 % de ese control; también incluye sus bloqueos y
comprobaciones de ruta. No se fuerza GC ni se exige un tiempo de ejecución. Esto
no mide memoria máxima de la Web, concurrencia, inferencia o capacidad de 50.000
documentos; esas mediciones requieren un ensayo de producto separado.

La escritura mantiene el formato existente. No hay caché de estado/ACL,
migración, cambio de límites, modificación del GC ni validaciones omitidas.
