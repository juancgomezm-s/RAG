# Citas nativas offline

Pruebas propias, sin corpus de terceros, inferencia ni red externa. Usar destinos nuevos.

```powershell
dotnet build tests/Rag.Wikipedia.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/wiki-native-core
node tests/Rag.Wikipedia.Tests/edge.cjs artifacts/wiki-native-edge
```

Edge instalado, perfil temporal propio y Kestrel de prueba sólo en loopback; obtener
la aprobación normal del entorno para sockets si se requiere. El arnés cierra sus
procesos y nunca usa 5078, 5079 ni 5197. Emula escritorio 1365×1000 y móvil 390×844;
no acredita un teléfono físico. Los controles `/test/*` existen sólo en este ejecutable.

Prueba opcional con **capturas previamente obtenidas** por el operador (no descarga):

```powershell
dotnet artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll real artifacts/wiki-native-real RUTA_CAPTURA
node tests/Rag.Wikipedia.Tests/edge.cjs artifacts/wiki-native-real-edge RUTA_CAPTURA
```

Ese adaptador de QA requiere los tres `article-N.json` y su `requests.json` del
piloto documentado: Ciclo hidrológico 176222138, Agua 176581339 y Sistema climático
175843682. Verifica las huellas del recibo, conserva atribución CC-BY-SA-4.0 y secciones;
no distribuye sus textos en Git. La ingesta de producto acepta otros paquetes mediante
el contrato genérico de [Wikipedia offline](../../docs/WIKIPEDIA_OFFLINE.md).
Los vectores constantes aíslan el contrato y no prueban orden semántico ni redacción.
Seleccionar el pasaje del artículo esperado, no asumir que el primero sea ese artículo.

Se prueban publicación sin sello, revisión/sección/huellas, idempotencia, archivo
alterado, mismo oldid con bytes rehasheados, versión cruzada, licencia y rutas inválidas,
ancla falsa en script, permisos por audiencia, revocación/restauración, historial sin
enlace residual y cita local/nativa desde Preguntar. No prueba una figura nativa: es
el siguiente corte, separado de las regresiones existentes de PDF y Puntos.
