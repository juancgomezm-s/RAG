# BUFFER-COPY con selector y campos temporales explícitos

`abl-data-access/7` añadió `EXCEPT` y `USING` con 1-256 nombres simples,
distintos y literales antes de `TO`, con `NO-ERROR` opcional. Los selectores
conservan sus bytes originales como citas. ASSIGN dentro de BUFFER-COPY,
NO-LOBS, abreviaturas, nombres calificados de campo, extents y expresiones
dinámicas quedan fuera de este corte. No se evalúan valores.

Código → Linaje añade `BufferCopyFieldCandidate` solamente para un origen
nominal único del esquema seleccionado y una temp-table global con campos
escalares INTEGER/CHARACTER explícitos del mismo tipo. Requiere perfil completo 11.7; no expande
LIKE, clases, rutinas, includes, alias, referencias ambiguas, tipos distintos
o no acreditados, ni arrays. Solo muestra campos con declaraciones compatibles presentes en
la selección; no presume un esquema completo ni que sea la base efectiva.
La copia permanece potencial, separada de ejecución y escritura persistente.
Las asignaciones previas opacas no se usan como prueba de valor o binding.

El analizador actual `/9` conserva ese alcance de campos y corrige la precedencia
de alias/homónimos en el mapa nominal; véase [su regresión](../Rag.Abl.BufferAlias.Tests/README.md).
Los resultados `/1`-`/8` se conservan y no se reinterpretan. Crear `/9` es
explícito y no migra bibliotecas. No se importan trazas como prueba de campo:
el contraste nativo es una referencia independiente del ensayo, no un cambio
de soporte estático a observado. Las citas y el linaje siguen sujetos a
revisión, perfil, alcance y permiso de la fuente. La UI permite abrir las
citas restantes en lotes de cinco, sin perderlas por el orden del hash.

## Core, sin motor ni base

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Fields.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.Tests/Release/net10.0/Rag.Abl.BufferCopy.Fields.Tests.dll artifacts/copy-fields-new
```

Exige una salida nueva. Usa exclusivamente código y esquema ficticios propios.
Incluye selección/exclusión, campo renombrado sin inferir equivalencia, tipos,
arrays, alias/homónimos, perfil incompleto, gramática inválida, presupuesto
atómico, reapertura, citas y rechazo de mezcla de perfiles.

## Referencia nativa opcional y explícita

Con permiso para ejecutar OpenEdge 11.7 local y su Sports2000 instalado:

```powershell
./tests/Rag.Abl.BufferCopy.Fields.Tests/Invoke-Native.ps1 -InstallationRoot '<instalación local 11.7>' -OutputDirectory '<salida local absoluta nueva>'
```

Reutiliza el lanzador aislado de `Rag.Sports2000.ReadOnly.Pilot`, su huella
fijada y sus límites de 30 segundos por hijo. Copia Sports2000 a una raíz
temporal propia y usa exclusivamente `-RO -1`; no configura ni arranca un
servidor. Consulta directamente el diccionario y Customer para congelar la
referencia ANTES de ejecutar tres fuentes propias mínimas: copia simple,
EXCEPT Name y USING CustNum Name. Guarda XREF, PREPROCESS, DEBUG-LIST,
contenido de la temp-table, recibo y hashes. No ejecuta código donante ni
lee bibliotecas empresariales. Cada proceso propio se cierra incluso en error.

La ruta obtenida en `native-root.txt` puede pasarse como segundo argumento al
ejecutable Core. El control verifica recibo/huellas, tipos escalares reales,
contenido temporal contra consulta independiente y campos ACCESS del XREF
en la línea exacta de BUFFER-COPY. Analiza los mismos bytes de fuente y
un subconjunto de esquema comprobado; el perfil estático de selección se
distingue del contexto de ejecución nativo. No publica registros ni capturas.

La documentación [oficial de BUFFER-COPY](https://docs.progress.com/bundle/abl-reference/page/BUFFER-COPY-statement.html)
describe más gramática y otras versiones. El ensayo nativo 11.7 es el
contraste de este subconjunto; no declara paridad con otras versiones,
PASOE/TAS, corpus empresarial o aceptación F2.

## Edge con la Web completa

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare '<salida Core>/native-using'
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge '<salida Core>/native-using-browser'
```

Repetir con `native-except` en su propio estado. Requiere Edge instalado y
autorización normal de loopback. Usa Web de producto, catálogo propio,
credenciales lectoras efímeras por stdin y perfil Edge nuevo. Comprueba
campos/citas/recorrido, generación equivocada, lector sin permiso y retirada
de fuente, y cierra hosts/Edge y revoca sus credenciales. No toca 5079,
Ollama, bibliotecas reales, LAN ni instaladores. No es prueba móvil física.
