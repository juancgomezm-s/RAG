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
enlace residual y cita local/nativa desde Preguntar.

Figuras v2 (las pruebas v1 anteriores se conservan):

```powershell
dotnet artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll figures artifacts/wiki-figures-core
node tests/Rag.Wikipedia.Tests/figures-edge.cjs artifacts/wiki-figures-edge
dotnet artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll real-figures artifacts/wiki-figures-real RUTA_CAPTURA
node tests/Rag.Wikipedia.Tests/figures-edge.cjs artifacts/wiki-figures-real-edge RUTA_CAPTURA
```

Para el control real se requieren además `commons-metadata.json`, `figure.json` y
`usgs-es-960.png` del recibo local previo. Se cotejan huellas, captura Commons y
ocurrencia en la **introducción** de Ciclo hidrológico. Se añade esa sección al
paquete; Fases queda sin imagen. No se descarga el original de 14,997,575 bytes: se
muestra y etiqueta la miniatura capturada de 960×657. Ningún corpus o PNG real se
incluye en Git. El control Edge comprueba hash PNG, píxeles RGB mediante canvas,
decodificación/tamaño, crédito, permisos, revocación, ausencia de figura y casos no
confirmados, escritorio/móvil emulado y cero peticiones a Wikimedia. Las dos
versiones y cambio sólo de imagen se prueban con material propio sintético.

Admisión desde Documentos, sin ZIP ni rutas aportadas del servidor:

```powershell
dotnet artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll import-suite artifacts/wiki-import-core
node tests/Rag.Wikipedia.Tests/import-edge.cjs artifacts/wiki-import-edge
# Opcional: carpeta de entrada ya capturada, con package.json y sus archivos exactos.
node tests/Rag.Wikipedia.Tests/import-edge.cjs artifacts/wiki-import-real-edge RUTA_PAQUETE
```

La suite comprueba selección/plan compartido, límites e integridad, rechazo de
traversal y archivos ajenos, fallo después de crear el sello y antes del reemplazo
atómico del estado, reanudación del mismo trabajo, idempotencia, conservación de
la publicación anterior y de la procedencia en publicaciones ordinarias, vista
previa obsoleta y retirada sin restaurar ACL. Edge usa el selector real de carpeta
de Documentos, rechaza una copia alterada, fuerza un fallo antes del sello, reanuda
con el botón existente y consulta desde Preguntar como lector: PNG decodificado,
huella/dimensiones, revisión, variante y ausencia de peticiones a Wikimedia.
El selector se maneja por CDP en un perfil propio; no usa el perfil del operador.
Los permisos usan el predicado del servidor con identidades de ensayo, no una
cuenta empresarial. La publicación Web está limitada a SQLite; la prueba heredada
sólo revisa y bloquea la confirmación sin migrar. No se prueba captura online ni
calidad de embeddings: el proveedor de ensayo es constante y local.

Captura del paquete con transporte controlado (sin red ni corpus de terceros):

```powershell
dotnet artifacts/bin/Rag.Wikipedia.Tests/Release/net10.0/Rag.IntegrationTests.dll capture-suite artifacts/wiki-capture-core
```

Comprueba bytes/huellas, ausencia de descarga de medios por defecto, miniatura
explícita con sección/crédito/licencia, respuesta auxiliar de revisión conservada
en el recibo, salida exacta aceptada por Documentos y publicación SQLite con cita.
Incluye reintentos 429/maxlag acotados, redirección, namespace/revisión/sección
erróneos, exceso de secciones/tamaño, host o licencia ajenos, PNG inválido,
cancelación y destino existente. Las respuestas y las esperas son controladas;
esto se distingue de una captura HTTP real.

Prueba real opcional: ejecutar el comando `documents wikipedia capture` con el
spec explícito documentado y guardar stdout fuera de la carpeta de salida. Después
pasar esa carpeta como `RUTA_PAQUETE` a `import-edge.cjs`: usa el selector de
Documentos, vista previa/publicación y Preguntar, no una respuesta fija del CLI.
No subir las capturas/medios reales ni su estado a Git.
