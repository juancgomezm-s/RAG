# Integración F7

Base de integración: Main `da46538`. Procedencia: recibo local `f7-producto-20261202/integracion.json`, 31/31 huellas contrastadas. Se importó el delta de producto y dos guías; se conservaron argumentos OpenEdge/QryInfo, navegación avanzada, Puntos y permisos de Main. No se importaron estado, binarios, corpus, recibos privados ni el ejecutor monolítico de la entrega. Este proyecto agrega cobertura focalizada propia.

Requisitos: Windows, .NET 10 SDK, Node 24 con WebSocket, Edge instalado y Python con las dependencias Docling ya disponibles. No instala ni descarga modelos. Los dos últimos argumentos de `run.cjs` son rutas elegidas por el operador al Python instalado y a `offline_embeddings.py` del paquete de pruebas existente. Ese proveedor usa hashing sintético, no inferencia generativa.

Desde la raíz del repositorio, con directorios de salida nuevos:

```powershell
dotnet build tests/Rag.F7.Product.Tests/Rag.F7.Product.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
node --test tests/Rag.F7.Product.Tests/product-ui.test.cjs
dotnet artifacts/bin/Rag.F7.Product.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/f7-access
node tests/Rag.F7.Product.Tests/run.cjs artifacts/f7-edge <python-instalado> <offline_embeddings.py>
```

El control C# tiene 20 comprobaciones: citas canónicas TXT/CSV/DOCX con homónimos, identidad Windows y credencial lectora efímera, rechazo anónimo/administración/revocación y cuatro herramientas MCP HTTP. El token de ensayo sólo vive en memoria. El protocolo se prueba con un cliente HTTP de ensayo, no con un segundo equipo físico.

El recorrido Edge tiene 35 comprobaciones desde la raíz de la aplicación: Documentos → subir PDF → vista previa → publicar → pregunta → figura y cita, homónimos en carpetas distintas y revocación, TXT, preguntas naturales de Puntos y ausencia de nombres en solicitudes/conversaciones documentales, Configuración con vista previa, Conectar, menú agrupado y Administración. Usa un perfil temporal propio, salida local con capturas y puertos loopback 5185–5193. Cierra sólo sus procesos. No usa 5079 ni biblioteca existente. La configuración guardada queda exclusivamente en el estado sintético y sus cambios requieren reinicio.

Regresiones focalizadas:

```powershell
dotnet build tests/Rag.Points.Query.Tests/Rag.Points.Query.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
dotnet artifacts/bin/Rag.Points.Query.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/points-regression
node tests/Rag.Pdf.Citation.Tests/run.cjs artifacts/pdf-regression <python-instalado> <offline_embeddings.py>
node tests/Rag.Pilot.Forms.Tests/run.cjs artifacts/f6-regression after
```

Ejecutar los arneses de navegador secuencialmente. Resultado de integración: Puntos 45/45; PDF 39/39; F6 32/32. El PDF histórico sustituido conserva el rechazo explícito de la política, nunca redirige silenciosamente a otra versión. Las fuentes subidas se resuelven por evidencia/publicación a su ruta publicada completa, sin ACL por coincidencia de nombre. La preparación visual reutiliza el flujo existente al publicar; abrir Preguntar no genera figuras.

No acredita proveedor empresarial, inferencia generativa, cliente MCP remoto físico, Server 2016 ni aceptación F2/F6/F7. No activa red, no instala confianza TLS, no despliega 5079 ni genera instalador. F7-H6 (capacidad/almacenamiento) sigue pendiente.
