# Ficha e ilustración desde Preguntar

Regresión sintética propia para una biblioteca de texto derivado con expediente de páginas,
el mismo contrato que consume la integración de PDF. No requiere modelos ni Docling,
ni usa la guía del usuario o datos empresariales.

```powershell
dotnet build tests/Rag.Ask.Pdf.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Ask.Pdf.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/ask-pdf-core
node tests/Rag.Ask.Pdf.Tests/edge.cjs artifacts/ask-pdf-edge
```

Los destinos deben ser nuevos. Usa .NET 10, Node con WebSocket y Edge ya instalado,
un perfil exclusivo y un puerto aleatorio 127.0.0.1 distinto de 5078/5079/5197.
Respeta el mecanismo de autorización de sockets y no elude denegaciones. Cierra
todos sus procesos. No inicia ni configura un motor de inferencia real.

El host reducido monta los assets reales de Preguntar, ProductEndpoints,
QuerySessionEndpoints y VisualEvidenceEndpoints con estado propio. El lector
sintético se fija en el servidor; esto no acredita un login productivo.
Los controles `/test/*` sólo existen en este ejecutable de pruebas.

El proveedor caído lanza excepciones desde las fábricas de generación/embeddings;
el funcional simulado responde una abstención válida por el transporte normal de
DocumentGeneration. Se preservan las validaciones de generación. La recuperación
léxica no llama al modelo. Se distingue el respaldo de pasajes de una respuesta generada.

Se comprueban ficha literal, figura decodificada y bytes, página física, apertura y
reapertura de cita, ausencia de figura, consulta en inglés, desconocido, revocación,
versión del PDF (incluso con el mismo texto derivado y los mismos píxeles), enlaces
guardados, caché de visibilidad por localizador y cancelación. Las capturas de Edge
son sólo sintéticas, en escritorio y móvil emulado; no acreditan un móvil físico.

Los turnos nuevos conservan la ficha ya verificada y añaden su cita a las fuentes
que se vuelven a autorizar al leer el historial. Los registros anteriores, sin
estos campos opcionales, siguen siendo legibles y no se reconstruyen por nombre.
Revocar o cambiar la versión oculta la ficha completa. Una imagen guardada incluye
la huella original del PDF, además de página y ancla; no se identifica una ocurrencia
sólo por el hash del PNG. No se regenera evidencia al abrir el historial.
