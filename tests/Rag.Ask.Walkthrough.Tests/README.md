# Recorridos desde Preguntar

Prueba sintética propia, sin capturas de aplicaciones privadas, modelos ni datos del usuario.
Requiere .NET 10, Node con WebSocket y Edge instalado; no instala herramientas.

```powershell
dotnet build tests/Rag.Ask.Walkthrough.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Ask.Walkthrough.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/ask-walkthrough-core
node tests/Rag.Ask.Walkthrough.Tests/edge.cjs artifacts/ask-walkthrough-edge
```

Los destinos deben ser nuevos. El arnés usa un puerto aleatorio exclusivamente en
127.0.0.1, excluye 5078/5079/5197, y cierra sus procesos. Los sockets y Edge requieren
la aprobación normal del entorno si están restringidos; una denegación no se elude.
No es una instancia para uso diario. No cambia bibliotecas existentes.

Se ejercitan los assets reales de `/ask.html`, ProductEndpoints, QuerySessionEndpoints,
VisualEvidenceEndpoints y la biblioteca Core. El host reducido fija en el servidor
la audiencia sintética del lector: no implementa un login ni acredita un despliegue
con autenticación real. El proveedor de embeddings constante es de ensayo; no se
prueba inferencia. `/test/*` existe únicamente en este ejecutable de pruebas.

El control publica dos manifiestos del contrato existente `visual-walkthrough/1`,
uno por rol, con tres pasos, dos PNG dibujados por código y un paso sin captura.
Los PNG cambian según rol, versión y paso. Se actualiza sólo el manifiesto del
operador y se verifica que las citas anteriores no sustituyan su versión.

La prueba Edge escribe resultados, capturas y PIDs cerrados: selección, ambos roles,
ambigüedad, ausencia de permisos, enlace textual, imagen realmente decodificada,
versión, revocación, informe tardío tras navegar, origen de URLs y desbordes móviles.
Las comprobaciones de API/estado se registran aparte de las de navegador. Las imágenes
son paneles sintéticos, no evidencias de ejecución de una aplicación externa.
