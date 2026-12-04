# Durabilidad de publicación

Requisitos: Windows, .NET 10 SDK, Node con WebSocket, Edge y el Python Docling fijado ya instalado. No instala dependencias, descarga modelos ni usa datos empresariales. Ejecutar desde la raíz con salidas nuevas; no se eliminan evidencias existentes.

```powershell
dotnet build tests/Rag.Publish.Durable.Tests/Rag.Publish.Durable.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Publish.Durable.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/publicacion-durable-nueva
node tests/Rag.Publish.Durable.Tests/edge.cjs artifacts/publicacion-edge-nueva "$env:RAG_DOCLING_PYTHON"
```

La suite crea estados indexados propios y termina exclusivamente hijos de ensayo en barreras deterministas: antes de registrar, después del lote de registro, antes de sincronizar, antes del sello, después del sello y antes de preparar fichas. Un proceso fresco retoma el ID y opción originales. Incluye revocación durante interrupción, opción desmarcada, cancelación del productor, competencia de procesos, dos bibliotecas, fallos de guardado, perfil/espacio distintos, manifiesto A→B→A, integridad del diario y sesión legada. Los límites temporales acotan esperas; los retardos de sondeo no deciden el orden de las operaciones.

Windows/Bearer: credenciales de ensayo efímeras en memoria y política local sintética; se prueban anónimo, lector, contribuidor, administrador actual, token revocado, origen, ID incorrecto y rechazo de parámetros de visibilidad aportados al reanudar. No usa credenciales de laboratorio ni las del servicio normal.

El recorrido Edge sube dos PDF propios desde Documentos, publica, termina su propio host exactamente después del sello y lo vuelve a arrancar en el mismo puerto loopback. Retira visibilidad de un PDF y pulsa **Reanudar publicación** con teclado. Comprueba mismo ID/opción, no reconcesión, estado de fichas, pregunta normal, figura realmente decodificada con página, apertura de la cita pertinente y rechazo del replay cerrado. Usa sólo el perfil temporal propio; captura sintética y recibos locales. Cierra sus servidores/navegador al concluir. Excluye 5078, 5079 y 5197.

El host reducido reutiliza `ProductEndpoints`, `QuerySessionEndpoints`, evidencias y archivos estáticos de la Web; no devuelve respuestas fijas. El vectorizador de esa prueba es determinista en memoria, de dos dimensiones, y no mide calidad de inferencia. La prueba Windows/Bearer es independiente del Edge en modo local.

El modo histórico `baseline` se usó con el binario anterior a esta corrección para reproducir el fallo entre Sync y visibilidad por el callback ya existente de `FinishProductPublishAsync`. En la versión corregida esa ruta privada rechaza el flujo indexado. La regresión actual se ejecuta con `suite` y `edge.cjs`; no se considera un fallo de la solución que el modo histórico ya no reproduzca el defecto por ese camino.
