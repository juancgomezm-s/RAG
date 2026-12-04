# Migración administrada de biblioteca

Requisitos: Windows, .NET 10 SDK, Node con WebSocket, Edge y Python Docling ya instalado. No instala ni descarga dependencias, no inicia modelos y no usa documentos de usuario. Ejecutar desde la raíz, con directorios de evidencia nuevos.

```powershell
dotnet build tests/Rag.Library.Migration.Tests/Rag.Library.Migration.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Migration.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/migracion-nueva
node tests/Rag.Library.Migration.Tests/edge.cjs artifacts/migracion-edge-nueva "$env:RAG_DOCLING_PYTHON"
```

Core: vista previa sin mutación, confirmación, mismo manifiesto/cita, público/denegado/audiencias, cambio de versión, acceso ABA, revisión intermedia, cancelación, fallo de guardado, reintento, reversión, corrupción, dos bibliotecas, host de lectura y sesiones nuevas. Usa hijos propios con barreras de archivo/evento para mantener un productor, publicar por el flujo Web y terminar un proceso antes/después del sello. Los sondeos acotan esperas; no ordenan las operaciones mediante sleeps. Los hijos tienen plazos y cierre en finally.

Permisos: middleware Windows/Negotiate real en loopback; política de ensayo del usuario actual y credenciales Bearer efímeras para lector/contribuidor. Se prueba también anónimo, origen, JSON desconocido, confirmación ausente e intento sobre otra biblioteca. No se guardan tokens en código ni se usan credenciales de laboratorio.

Edge: perfil temporal propio a 1440×1000, Documentos → añadir/publicar PDF ficticio → Preguntar con imagen/cita → Administración → vista previa/confirmación. Inyecta un fallo Core antes del sello, verifica conservación, reintenta desde proceso fresco, rechaza vista previa obsoleta, migra, reinicia y revierte. Verifica que el punto local incluye el original y el expediente visual, bloquea si falta el expediente retenido, y conserva imagen/página al reparar exactamente el fixture. Una revocación posterior bloquea reversión y enlace directo; el rol de lector no ve ni puede usar la función.

El host reducido de QA reutiliza ProductEndpoints, QuerySessionEndpoints, evidencias, figuras y archivos estáticos reales, con embeddings deterministas de dos dimensiones en memoria. El modo de fallo/rol pertenece sólo al ejecutable de ensayo, no a argumentos o rutas del producto. No mide calidad de inferencia ni es una prueba física de identidad desde otro equipo. La suite de autorización es independiente del modo local de Edge.

Los servidores/navegadores de ensayo se cierran. Los resultados, respaldos y capturas son locales y deben permanecer fuera de Git/instaladores. Se excluyen 5078, 5079 y 5197. Contrato, límites y diferencias respecto a recuperación integral: [documentación](../../docs/F7_MIGRACION_BIBLIOTECA.md).
