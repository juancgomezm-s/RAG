# Puntos desde Consulta

Consulta usa el cuadro normal (`#query` → `#submit`) para la forma acotada
«¿Cuántos puntos tiene NOMBRE, cómo los consiguió y cuál fue su último pedido?».
Reutiliza `PointsNameQuestion`, el lector autorizado y `/api/points-example/by-name`.
No se añade SQL, un LLM, otro catálogo de clientes ni una unión con Sports2000.
Sólo se intercepta la gramática que acepta el lector: se contrasta cliente/servidor
con preguntas documentales, formas incompletas, IDs inválidos y bordes Unicode.
Las preguntas documentales siguen su ruta existente. Los endpoints por ID permanecen.

La tarjeta muestra primero saldo, movimientos y último pedido, con citas independientes.
Las citas abren dato, fila, consulta, versión/corte, cobertura y huellas en Evidencia.
Si no hay fuente configurada se informa ausencia, sin una etiqueta de ejemplo que
sugiera que existe una fuente. Las solicitudes del cliente son relativas al mismo origen;
no se envía la identidad a un proveedor externo ni a la búsqueda documental.
El último pedido no explica por sí mismo el saldo. Los datos de este corte son ficticios.

## Ejecutar

Desde la raíz del repositorio, con .NET 10, Node y Edge ya instalados:

```powershell
dotnet build tests/Rag.Points.Query.Tests/Rag.Points.Query.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
dotnet artifacts/bin/Rag.Points.Query.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/points-query-core
node tests/Rag.Points.Query.Tests/run-smoke.cjs artifacts/points-query-browser
```

El destino de evidencia debe ser nuevo. `run-smoke` requiere aprobación normal de
conexiones loopback cuando el sandbox las restringe; una denegación no debe rodearse.
Usa perfiles nuevos de Edge, estado propio y HTTP 200 como preflight. Cierra sus
procesos al terminar. No usa 5079 ni 5197, perfiles del usuario, datos reales o modelos.
El host de escenarios vive exclusivamente en este proyecto de pruebas y no se publica
en Rag.Web. Su proveedor HTTP funciona en memoria, sin sockets hacia un proveedor.

El smoke compara los assets de `4ee735b` con el candidato. Después prueba el
`Program` real compilado de Rag.Web tanto con `--remote-database-fixture points`
como sin fuente configurada, en estados nuevos y un puerto disponible entre 5185 y 5193.

## Controles

- Identidad exacta y otro nombre de la fuente; homónimos sin cifras hasta aclarar.
- Autorización antes de resolver nombres, rechazo de selección ajena y de lectura sin permiso.
- Cero respaldado, ausencia de movimientos sin inferir cero y persona no encontrada.
- Fuente caída, datos parciales y cambio de versión/corte durante identidad o datos.
- Identidad que desaparece en un corte posterior: cambio de corte, no falso «no encontrado».
- Actualización a r2 sin mezclarla con r1. Todos los datos completos conservan el corte declarado.
- Primera respuesta real retenida hasta después de la segunda en Edge: el guardado de
  generación descarta la primera incluso si la cancelación del transporte no la detiene.
- Citas de identidad, saldo, movimiento y pedido; no quedan citas del resultado anterior.
- Escritorio 1440×1000 y emulación móvil 390×844, sin desborde horizontal.

## Alcance para una fuente real

El adaptador HTTP actual exige `IsFictional=true`. Esto verifica el flujo de producto,
no una conexión empresarial ni una fidelización en Sports2000. Hace falta un contrato
aprobado del proveedor real: identidad de cliente y alcance autorizado, movimientos
completos o saldo documentado, pedido con orden inequívoco, y un identificador estable
de corte/snapshot compartido por las cuatro lecturas. La mera igualdad de una etiqueta
de versión no acredita que un proveedor externo haya mantenido realmente ese corte.

La fixture SQLite es cerrada e inmutable y conserva sus citas por consulta/fila; no
declara un corte externo. Las pruebas de corte y procedencia HTTP se ejecutan aparte.
No se probaron teléfono físico, proveedor de fidelización real ni datos empresariales.
El futuro proveedor real queda desactivado: no se agrega una opción para activarlo
ni se conecta la fixture con OpenEdge. Este cambio no publica ni configura la instancia
de usuario y no cierra F2.

## Fallo después de resolver el nombre

`run-source-state.cjs` comprueba desde Consulta que un 503 de `example.points`
tras resolver el nombre y un `example.customer` vacío con cobertura incompleta
muestren el fallo, sin cifras/citas anteriores ni una invitación a una cita inexistente.
Una consulta posterior exitosa vuelve a mostrar sus datos y cita propia.

```powershell
node tests/Rag.Points.Query.Tests/run-source-state.cjs artifacts/points-source-states after
```

El argumento `before` es exclusivamente para acreditar la reproducción con el cliente
anterior; no debe usarse como criterio de éxito de un cliente corregido.

## Preguntas naturales acotadas

También se admiten «¿Cuántos puntos tiene NOMBRE?», «¿Cómo ganó sus puntos NOMBRE?»
y «¿Cómo consiguió sus puntos NOMBRE?» (o NOMBRE antes de «sus puntos»).
La primera muestra saldo y cita; las otras, movimientos y sus citas. No se consulta
el último pedido si no se pidió. La pregunta completa conserva las tres respuestas.
Una caída de pedidos no invalida una pregunta sólo de saldo o movimientos.

Los sujetos generales, manuales, criterios y referencias explícitas de código siguen
por búsqueda documental. Una forma personal con nombre inválido o contexto mezclado
pide aclaración sin enviar el nombre a inferencia ni sustituirlo con documentos.
El despacho es determinista y acotado, no un clasificador abierto de lenguaje natural.
El proveedor real sigue deshabilitado; hacen falta autorización, identidad y corte
consistente del proveedor, además de evidencias independientes de cada dato.

```powershell
node tests/Rag.Points.Query.Tests/run-natural-variants.cjs artifacts/points-natural-browser
python tests/Rag.Points.Query.Tests/make-manual.py artifacts/points-manual/input
& $env:RAG_QA_PYTHON -I -B workers/docling_pdf/extract.py artifacts/points-manual/input/manual.pdf > artifacts/points-manual/text.json
& $env:RAG_QA_PYTHON -I -B workers/docling_pdf/figures.py artifacts/points-manual/input/manual.pdf > artifacts/points-manual/figures.json
node tests/Rag.Points.Query.Tests/run-manual.cjs artifacts/points-manual-browser artifacts/points-manual
```

`RAG_QA_PYTHON` identifica el Python/Docling portátil ya instalado y autorizado;
no se descargan modelos ni dependencias. El PDF de control se genera con código propio.
La regresión usa ingesta y citas reales del Core, un vector determinista sólo de ensayo
y búsqueda léxica, que falla si intenta llamar inferencia. El arnés vive en tests,
no en el producto instalado. Todo listener y perfil de Edge pertenece al ensayo.
