# Citas PDF guardadas: revisión, página e ilustración

Control de integración por la Web real, con dos PDF generados por código propio.
No cambia la política del producto ni habilita lectura histórica o permisos nuevos.

## Contrato que se verifica

- La consulta normal de «Prisma Control» devuelve ZX30 y figura roja en página física 2.
- Una URL guardada abre esa cita y la imagen de esa versión antes del reemplazo.
- El mismo archivo lógico se actualiza a ZX45, figura azul y página física 3.
  La consulta nueva conserva su propio hash de PDF, versión, página, región y PNG.
- Una publicación anterior cuyo contenido cambió **no tiene acceso histórico** por
  el contrato actual de `ResolveDocumentLibraryCitation`. Sus rutas de cita, figuras,
  imagen, visor y original responden 409 con un error explícito; no redirigen ni
  sustituyen bytes por la revisión vigente. Edge muestra ese estado al abrir el enlace.
- Revocar el acceso bloquea todas esas rutas directas y elimina citas/figuras de búsqueda.
  Volver a concederlo recupera sólo la versión vigente; no habilita la sustituida.
- Retirar el documento mediante Mantenimientos también cierra las rutas y la búsqueda,
  aunque el indicador de acceso individual siga concedido.

Una publicación anterior sólo es equivalente si coinciden contenido y permisos según
`Workspace.DocumentLibraryHistory.cs`. Conservar versiones en disco no concede acceso
histórico. Si se requiere visualizar una revisión sustituida, hace falta definir esa
política expresamente; este control acredita rechazo honesto, no un visor de historial.
Una revocación impide nuevas lecturas: no borra píxeles ya entregados al navegador.

## Ejecutar

Requiere .NET 10, Node con WebSocket, Edge instalado y el Python/Docling portátil autorizado.
No descarga modelos, instala dependencias, ejecuta ABL ni usa documentos de usuario.

```powershell
dotnet build src/Rag.Web/Rag.Web.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
node tests/Rag.Pdf.Citation.Tests/run.cjs artifacts/pdf-citation-qa $env:RAG_QA_PYTHON $env:RAG_QA_OFFLINE_EMBEDDINGS
```

`RAG_QA_PYTHON` apunta al ejecutable portátil ya instalado; `RAG_QA_OFFLINE_EMBEDDINGS`
al `offline_embeddings.py` del paquete autorizado. El destino de evidencia debe ser nuevo.
Se usa el adaptador de hashing autenticado de ensayo, sólo en loopback; no es un LLM
ni una comprobación semántica. Docling y las rutas de publicación/citas son reales.
El arnés genera un token efímero en memoria; no lo guarda ni lo imprime.

El sandbox puede requerir su aprobación normal para listeners loopback y Edge de ensayo.
Una denegación debe respetarse. Se elige un puerto libre entre 5185 y 5193: nunca 5079/5197.
Todos los procesos pertenecen al arnés y se cierran al terminar. No modifica instalaciones,
credenciales, certificados, configuración de red ni biblioteca activa.

La evidencia incluye hashes de originales y PNG, metadatos de cita guardada, respuestas
HTTP, píxeles realmente renderizados, capturas de Edge y cierre de procesos. La igualdad
exacta del PNG se comprueba por SHA-256; el control de color permite hasta dos niveles
RGB por redondeo del extractor/perfil de color. No se confunde un HTTP 200 con render.
