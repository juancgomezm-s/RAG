# Actualización integrada con estado persistente

Este es un control histórico congelado de `4ee735b` a `da46538`, con cobertura en el commit `7679c7d`. Su comprobación de paridad rechaza deliberadamente versiones posteriores: no acredita la actualización de Main actual. Para reproducir aquella evidencia, ejecutar el arnés en esa revisión conservada; las instrucciones de abajo corresponden a ese alcance. Se integra aquí para conservar el control y su procedencia, sin modificar el producto ni volver a desplegarlo.

Este control arranca la entrega 4ee735b y después el producto da46538 sobre **la misma ruta de estado, configuración, fuente sintética y origen loopback**. Finalmente vuelve a arrancar la entrega anterior sobre el estado usado por el candidato. No genera ZIP ni instala/promueve nada.

El baseline debe ser una aplicación ya compilada cuyo recibo indique la revisión y SHA-256 de Rag.Web.dll; el arnés coteja ambas antes de copiarla a su directorio propio. El candidato se compila desde da46538 (o este commit de cobertura, sin delta de producto). Sólo se inicia una Web de ensayo a la vez; nunca se usan 5079/5197. Todos los procesos son propios y se cierran al terminar. Requiere Node, Edge, .NET 10 y Python/Docling ya disponibles; no descarga ni instala componentes.

```powershell
dotnet build src/Rag.Web/Rag.Web.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
dotnet build src/Rag.Mcp.LocalReadOnly/Rag.Mcp.LocalReadOnly.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
node tests/Rag.Integrated.Upgrade.Tests/run.cjs $env:RAG_QA_NEW_OUTPUT $env:RAG_QA_PYTHON $env:RAG_QA_OFFLINE_EMBEDDINGS $env:RAG_QA_BASELINE_APP $env:RAG_QA_BASELINE_RECEIPT
```

Todos los parámetros de archivos deben ser rutas absolutas existentes, salvo la salida que debe ser nueva. El helper de embeddings es el `offline_embeddings.py` ya autorizado; el baseline es `payload/app` y el recibo `build-receipt.json` de la entrega 4ee735b. No apuntar a la biblioteca o perfil de trabajo. Los listeners loopback y Edge requieren el mecanismo normal de aprobación si el entorno los restringe; no eludir denegaciones.

## Comprobaciones

- Ingresa el PDF propio del control Prisma mediante la ruta real de Documentos, desde el contexto del navegador. Consulta, abre la cita y la página original, comprueba versión/página física 2/huella del PNG y píxeles rojos renderizados. La respuesta no contiene PDF incrustado.
- Aplica por la ruta soportada el perfil de generación de prueba: 512 tokens y huella sintética fijada. El proveedor ficticio sólo acepta el esquema de prueba de configuración; **no genera respuestas**. Los embeddings son hashing autenticado sintético, no evaluación semántica; Docling y el índice son reales.
- Guarda objetivos e incidente mediante los formularios F6 antes del cambio de aplicación. Tras arrancar el candidato, compara el contenido de todos los archivos persistidos y la configuración; confirma el perfil activo, la publicación y la cita original. No reindexa para arrancar el candidato.
- En la misma Web, verifica Administración, sondeo del control ficticio cerrado, preguntas completas/cortas de Puntos, desconocido/ambigüedad/inexistencia sin cifras residuales y vuelta a consulta documental con imagen.
- Ejerce los dos formularios F6 con respuestas reales entregadas en orden invertido, conserva foco/borrador y comprueba recuperación con guardados válidos.
- Arranca el MCP STDIO compilado, acotado a la misma biblioteca local. El protocolo nativo es **stateless 2026-07-28** (`server/discover`, `tools/list`, `tools/call`), no `initialize` del puente Web legado. Comprueba búsqueda/cita, ausencia de administración, falta de escrituras y revocación/restauración de acceso; Edge también abre el enlace guardado revocado y muestra el error explícito.
- Arranca otra vez 4ee735b y comprueba conservación del estado producido por el candidato, perfil, objetivos/incidente, cita/ilustración originales.

`checks.json`, `edge-*/checks.json`, capturas, metadatos de procesos/binarios, hashes antes de actualizar, frames de MCP y `closed.json` constituyen la evidencia. No confundir el sondeo de configuración ficticio con una respuesta generativa ni el cliente Node STDIO local con una prueba física desde otro equipo.

## Pendientes de entrega

Pendientes al ejecutar este control histórico: identificar la rama/SHA/parche estable de Claude; aprobar sondeo sin personas y contrato de corte de fuente empresarial; probar MCP desde el equipo cliente real con TLS/autorización previstos; y probar instalación/ejecución en Windows Server 2016. La entrega posterior de Claude F7/F8 ya se concilió en Main; este resultado histórico no acredita los demás puntos ni acepta F2/F6.
