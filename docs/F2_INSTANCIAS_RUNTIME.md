# RUN por handle: evidencia de una ejecución instrumentada

El contrato opt-in `abl-instance-laboratory/1` conecta un RUN por handle con
el expediente de Código → Linaje → Llamadas dinámicas → Ver ejecuciones
observadas. No cambia el grafo estático, ni los formatos históricos de RUN sin
base o del laboratorio anterior. El host selecciona el paquete; el lector no
aporta rutas ni ejecuta ABL desde la Web.

Este primer formato admite el laboratorio ProDataSet instrumentado, OpenEdge
11.7, un hilo, perfil ISO-8859-1 y PROPATH raíz explícito. No es un importador
general de logs, una firma del custodio ni una prueba de producción. La
instrumentación y los hooks adicionales se declaran; no se afirma que el
derivado tenga todos los comportamientos del original.

## Qué comprueba el producto

- Expediente de ingesta exacto y su sello, checkpoint/reporte vigentes; rechaza
  otro expediente o sello aun con idéntico inventario. Contabiliza en servidor
  las etapas estáticas y las invocaciones/vínculos runtime, sin reescribir el
  reporte estático ni convertir el vínculo en convergencia semántica.
- Snapshot, generación, perfil y fuentes originales actuales; proyección
  insertion-only línea a línea hacia los archivos ejecutados y sus hashes.
- Recibo, inventario de artefactos compilados, ejecutor 11.7 fijado, procesos
  cerrados y argumentos del laboratorio `-RO -1`. El nombre de la base del log
  no se usa para resolver identidad de esquema o de base empresarial.
- Ancla original del RUN, declaración del receptor mediante include físico,
  DEBUG-LIST y PREPROCESS; la línea nativa expandida se muestra por separado.
- Inicio de ejecución, PID/hilo único, hash de la traza y marcadores completos.
  Creación RUN → retorno → probe; después before → dispatch nativo → entrada
  al destino → retorno nativo → after. Los probes verifican expresiones de
  THIS-PROCEDURE/SOURCE-PROCEDURE y receptor, no etiquetas arbitrarias.
- Una identidad opaca por ejecución, traza y handle. Dos instancias del mismo
  archivo no se fusionan; el creador puede diferir del llamador tras reasignar.
  Captura mezclada, incompleta, alterada o sin ancla se rechaza.
- Usa la autorización existente del servidor; el scope y perfil se comprueban
  también después de correlacionar. Retirar la fuente niega nuevas lecturas.
  La respuesta no contiene rutas del host ni parámetros/filas.

Los ocho tipos de eventos correlacionados **no son ocho nuevas etapas de
descubrimiento semántico**. El caso sigue en cuatro etapas estáticas/Partial.
La ruta sin inicializar queda sin dispatch admitido; sus contadores no
acreditan cero filas ni ausencia global de ejecución.

## Primer vínculo DATASET admitido

Para la forma física exacta de dos parámetros (INPUT escalar INTEGER y después
INPUT-OUTPUT DATASET nominal), el producto enlaza argumento/formal por posición
y modo con citas de fuente y huellas. El argumento debe ser explícitamente
BY-REFERENCE y el formal default. Los handles iguales antes/dentro/después
acreditan `ObservedReferenceSubset` durante esa invocación, no igualdad por filas.
El formal debe ser código activo según el lexer compartido y aparecer activo en
PREPROCESS; comentarios y contexto condicional desconocido no acreditan firma.

Cuando el marcador fijado del driver y el formal exterior BY-VALUE están
disponibles, se conserva además la diferencia observada de instancia exterior,
incluso en el control que solicita BY-REFERENCE. Se registran huellas del driver
y del marcador. No se infiere copia por coincidencia de contenido ni se generaliza
a BIND, TABLE-HANDLE, procesos distintos o parámetros dinámicos.

La compatibilidad/shape de DATASET sigue Unknown y los contratos estáticos
Pending no se promueven. Este corte no acredita attach, pares efectivos de
DATA-SOURCE, lecturas, FILL, activación de callbacks o acumulación. El diagnóstico
DATA-SOURCE-COMPLETE-MAP es un gate posterior distinto de ATTACHED-PAIRLIST;
deberá contrastar el default ExtendedPrice y Customer.Name → CustName sin
convertir ese mapa en ejecución observada.

## Reproducir

Usar fuentes públicas y referencia previamente congeladas del laboratorio
autorizado, sin indexar el oráculo. Los scripts propios no redistribuyen las
páginas completas, binarios ni Sports2000. El recibo local identifica instalación,
fuentes y artefactos; no se incluye el corpus en Git.

```powershell
dotnet build tests/Rag.Abl.ReceiverScopes.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
# Capturar con Invoke-ProDataSet.ps1; parámetros locales explícitos, salida nueva.
# Repetir analyze del harness Rag.ProDataSet.Discovery.Tests con el perfil sellado.
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll instances $salidaNueva $capturaNativa $replayNuevo
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge $replayNuevo
```

`instances` crea el paquete host-configurado `runtime-instance-linked.json` en la
captura y guarda referencias de lanzamiento en el replay. No modifica el
workspace analizado. `edge` usa sólo loopback/credenciales de ensayo, abre la
cita original, prueba otras sesiones y revocación y cierra host/navegador.
Las variantes de corrupción son sintéticas y se guardan separadas de la captura
nativa. Retirar a Papelera sólo los estados/profiles/DB de ensayo una vez cerrados;
conservar recibos y evidencia necesaria. Nunca aplicar sobre la biblioteca viva.

F2 empresarial y los 19 ACE permanecen separados y abiertos.
