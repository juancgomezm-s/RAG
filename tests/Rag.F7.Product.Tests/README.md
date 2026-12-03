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

## Menú de tres destinos (3-dic)

Desde Main `99e1a57`, la barra de producto agrupa cinco entradas en Preguntar, Documentos y Administración. Se reutiliza `admin.html`; Configuración, conexión MCP HTTP y herramientas avanzadas siguen en sus rutas originales. Cada enlace depende de su propia capacidad, sin exigir `can.configure` para entrar al destino común. El directorio de mantenimientos se conserva plegado para administración avanzada; sus enlaces apuntan explícitamente a `index.html`, porque la raíz abre Preguntar. La guía MCP STDIO sigue siendo una función distinta de la conexión HTTP. No se fusionaron las herramientas de consulta del banco avanzado, cuyos destinos son distintos.

Para incluir el recorrido de roles en el control C# anterior:

```powershell
$env:RAG_MENU_EDGE_QA = '1'
try {
  dotnet artifacts/bin/Rag.F7.Product.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/menu-access
} finally {
  Remove-Item Env:RAG_MENU_EDGE_QA
}
```

`menu-edge.cjs` es lanzado por el host de ensayo y recibe sus credenciales efímeras por stdin, sin archivos de tokens ni argumentos secretos. Prueba lector/aportador con Bearer y administrador con Negotiate de Windows en loopback. El permiso de autenticación automática se limita al perfil Edge propio y a `127.0.0.1`. No cambia la política del equipo ni del servidor. Las ocho combinaciones de `configure/connect/advanced` se prueban interceptando únicamente la respuesta `/api/product` del host de ensayo: son controles de presentación independientes de los rechazos reales de API.

Cobertura: 60 controles Edge (1440×1000 y 390×844 emulado), teclado Tab/Enter, `aria-current`, rutas anteriores, ausencia de desbordes y capacidades parciales. El control C# añade tres verificaciones del aportador y una del recorrido Edge a las 20 anteriores. El flujo completo de producto cubre además entrada a herramientas desde Administración, ausencia de destinos duplicados en su menú y apertura del enlace guardado de fidelización dentro del bloque plegable. Se conservan las capturas y recibos en la salida local elegida, fuera de Git. El móvil es emulado; no acredita un teléfono físico.

## Enlace guardado con render asíncrono

La regresión `fragment-edge.cjs` desactiva la caché y retiene `/api/product` hasta que el documento termina de cargar sin el destino del fragmento. Después libera la solicitud y mide la posición real del encabezado y el siguiente Tab. También sigue el enlace después del render, mueve el foco durante la espera y comprueba un lector autenticado sin permiso. Son 14 controles Edge entre escritorio y móvil emulado, sobre el mismo host aislado de identidad anterior.

```powershell
$env:RAG_FRAGMENT_EDGE_QA = 'after'
try {
  dotnet artifacts/bin/Rag.F7.Product.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/fragment-after
} finally {
  Remove-Item Env:RAG_FRAGMENT_EDGE_QA
}
```

Antes de la corrección, en Main `80d3770`, el encabezado quedaba en y=1604,55 px (escritorio) y y=3854,44 px (móvil), fuera del viewport; Tab volvía al comienzo. El modo `before` preserva esa medición al probar una copia de la base anterior. Después pasan 14/14: el encabezado está visible, Tab sigue dentro de la sección, se conserva el foco que el usuario movió y el lector no obtiene el destino. Un observador espera la existencia del fragmento autorizado, abre el bloque y enfoca su encabezado sólo si la persona no ha interactuado o cambiado de foco desde esa navegación. No depende de terminar todas las peticiones del panel.

## Carreras de Preguntar y conversaciones

`race-run.cjs` arranca el Program real con estado, texto y personas ficticios en un puerto propio 5185–5193. Sólo necesita Python y el proveedor de hashing local ya instalado; no usa Docling, modelos reales ni 5079. `race-edge.cjs` usa Edge con perfil propio y barreras de promesas alrededor de fetch. Los éxitos llegan a los endpoints reales de sesiones/Core; se inyecta un 503 antes de crear y una pérdida de entrega de respuesta después de que el servidor haya contestado. La cancelación de la prueba deja terminar una petición ya completada en el servidor y comprueba que el sondeo informa su estado, sin confundir dejar de esperar con cancelar el trabajo.

```powershell
node tests/Rag.F7.Product.Tests/race-run.cjs artifacts/ask-race-after <python-instalado> <offline_embeddings.py> after
```

Compilar Web con las opciones indicadas al principio antes de ejecutar. Usar una salida nueva; no ejecutar los arneses de navegador simultáneamente. El modo `before` sirve para reproducir sobre una copia de Main `03fef2e`, antes de modificar `ask.js`.

La base falló 24 de 32 controles: dos creaciones/preguntas al pulsar Enter mientras se crea, B tardía reemplazando A, recarga/sondeos ligados a B, navegación rápida obsoleta, foco robado, ausencia de Detener durante creación y sustitución de Puntos. El fallo confirmado de creación y su reintento ya conservaban el borrador y siguen cubiertos; no se atribuye ese comportamiento a la corrección. Después pasan esos 32 y dos controles adicionales: tras detener la creación, reutilizar la conversación confirmada y enviar una única pregunta en el reintento.

El envío se reserva antes del primer await y conserva su sesión y requestId hasta completar la recarga. Una nueva selección, nueva conversación o envío (también Puntos) invalida aperturas anteriores. El refresco no enfoca el cuadro y conserva los botones de sesión cuando es posible; no borra un borrador distinto del texto enviado. Detener durante creación suprime la pregunta, conserva el borrador y espera la confirmación del alta; no promete deshacer una creación que ya pudo llegar al servidor. Si no se confirma el alta, informa el resultado incierto y no la repite automáticamente. No añade idempotencia durable al contrato de creación ni cambios de permisos.

Recibos de llamadas/render/foco, capturas sintéticas y huella del asset probado quedan en la salida local. Es una prueba de navegador de escritorio y endpoints reales con proveedor ficticio, no de un teléfono, un LLM ni una fuente empresarial. La regresión general de producto continúa en `run.cjs` y cubre PDF con imagen/cita, Puntos, Configuración y MCP.
