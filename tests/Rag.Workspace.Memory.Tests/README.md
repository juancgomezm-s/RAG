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

También compara una primera lectura en dos procesos nuevos: la referencia
deserializa la envoltura desde un flujo y vuelve a convertir el payload UTF-16;
el producto reutiliza sus bytes UTF-8 para checksum y deserialización. La lectura
actual debe asignar menos del 93 % de la referencia fría. Ambos procesos se
acotan a 30 segundos, sin GC forzado ni herencia de credenciales. La medición
caliente anterior no detectaba ese buffer prestado por el pool.

Los JSON corruptos se contrastan con ambos lectores. Se incluyen Unicode literal,
un surrogate inválido y una escritura válida legible por la referencia anterior:
el cambio permite volver al binario previo sin convertir el estado. Estas pruebas
no sustituyen medir memoria privada, residente y física libre en el flujo Web.

Guardado: el control frío reproduce el escritor anterior; ambos procesos cargan
el mismo estado, incrementan la misma revisión y validan antes de guardar. La
salida nueva debe ser idéntica byte por byte, legible por el lector anterior y
asignar menos del 90 % de la referencia. El producto mantiene una sola instantánea
UTF-8 en bloques de 64 KiB y escapa la envoltura en ventanas pequeñas, sin formar
dos strings completos y un array completo adicionales. Conserva el mismo límite
de bytes de archivo y la misma confirmación atómica.

Se comprueban límites de snapshot/salida antes de una escritura parcial,
controles y Unicode en fronteras de bloques UTF-8 y pares UTF-16, y SHA-256 exacto
de la envoltura. En Windows se provoca un fallo real de reemplazo mediante un
handle propio sin compartir borrado: el estado anterior debe permanecer, el
diagnóstico debe describir el temporal conservado y el reintento es explícito.
No se cambian ACL o permisos del sistema para producir el fallo.
