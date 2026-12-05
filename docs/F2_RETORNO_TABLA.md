# Retorno nominal de tabla entre módulos

Contratos nuevos: `abl-data-access/11` y `data-lineage/4`. No se reinterpretan
mapas /10 ni linajes /3 guardados. La interfaz escalar de módulos sigue siendo
otra capacidad: su chequeo Pending no se transforma en un puente escalar falso.

Desde Código → Linaje se muestran `TableOutputFormal`, `TableOutputActual` y
`TableReturnCopyCandidate`. Las escrituras temporales explícitas pueden alcanzar
la salida mediante `TableOutputBufferCandidate`. Son relaciones **estáticas y
candidatas**, sin valores calculados, reaching definitions, ejecución de todos los
caminos ni escritura física. La traza y las filas del control AVM son evidencia
separada, no importada a esas aristas como ejecución observada.

## Subconjunto cerrado

- `DEFINE OUTPUT PARAMETER TABLE FOR nombre.` y `RUN archivo.p (..., OUTPUT TABLE nombre)`;
  sólo copia normal. INPUT escalar explícito y argumento nominal/literal de tipo
  compatible, sin conversiones supuestas. Posición, cantidad y modo deben concordar.
- Ambos extremos deben resolver **la misma declaración física** de TEMP-TABLE,
  en la misma revisión/perfil, antes de usarla. El include es nominal, resuelto por
  el PROPATH ordenado de ese perfil y el grafo léxico ya fijado. Una ocurrencia
  identifica el rango de invocación, el archivo incluido y su declaración.
- Includes de un nivel, que contengan sólo declaraciones de temp-table; sin
  macros, directivas, argumentos, declaraciones escalares, código ejecutable,
  ciclos o rutinas/clases. Se conservan esas fronteras como Pending.
- Catálogo seleccionado completo y fijado al perfil. TEMP-TABLE LIKE plenamente
  calificado y campos locales AS o FIELD LIKE calificado, con tipos y EXTENT
  conocidos. Se compara el conjunto completo; como máximo 256 campos. Una falta,
  colisión, tipo o extensión desconocida impide el puente.

No se deduce compatibilidad por ordenar nombres: el orden de campos de dos
definiciones independientes **no se considera acreditado**. Incluso con los
mismos bytes y tipos, dos declaraciones físicas distintas quedan Pending en este
corte. Exigir la misma declaración evita inventar equivalencia de ordinales,
atributos, defaults o índices. El catálogo es nominal seleccionado, no prueba de
la conexión/alias efectivos de una instalación empresarial.

BY-REFERENCE, BIND, TABLE-HANDLE, INPUT-OUTPUT, formas dinámicas, firmas no
contabilizadas y ámbitos/alias no justificables no producen puente. Una firma
no soportada no permite aceptar un prefijo de parámetros. Cambiar perfil o
revisión invalida la selección actual; conserva el resultado histórico sin
redirigirlo silenciosamente a la nueva declaración.

El analizador estructural anterior conserva su diagnóstico sobre TABLE FOR.
La sintaxis tipada nueva está explícitamente versionada en el resultado de datos,
con sus propios rangos y evidencias; no se cambia el significado del parámetro
escalar desconocido de una captura anterior. Los includes de declaración probados
permiten clasificar el destino temporal sin convertirlo en tabla física homónima.
Con include no confirmado se retiene la incertidumbre de escrituras no calificadas.

## Citas, permisos y prueba

Las citas conservan llamada completa, argumento real, formal, declaración de tipo
escalar, invocaciones de include de ambos módulos, declaración temporal y catálogo.
Son rangos originales, no líneas del PREPROCESS atribuidas al original. Se
reutilizan autorización por fuente, revisión/perfil y visor existentes. No se
introducen permisos ni transportes nuevos. La fuente retirada deja de exponer
resultado y enlaces de evidencia por las entradas protegidas existentes.

```powershell
pwsh -NoProfile -File tests/Rag.Abl.TableReturn.Tests/Invoke-Native.ps1 -InstallationRoot <OpenEdge-11.7-local> -OutputDirectory <salida-native-nueva>
dotnet build tests/Rag.Abl.TableReturn.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.TableReturn.Tests/Release/net10.0/Rag.IntegrationTests.dll <salida-core-nueva> <native-root> --bridge <caso-v10-v3-guardado-opcional>
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-table-bridge <salida-core>/original
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge <salida-core>/original-browser
```

El runner propio repite Sports2000 físico en copia `-RO -1`, NO-LOCK, con ejecutable
11.7 fijado, referencia directa independiente congelada antes del RAG, XREF,
PREPROCESS, DEBUG-LIST, comparación de claves/campos/peso y traza. La Web/Edge de QA
usa estado, credenciales de prueba, perfil y puerto loopback propios. Los artefactos
de BD, filas, fuentes generadas y logs quedan fuera de Main. [Caso y referencias
oficiales de origen](F2_BUFFER_COPY_ASSIGN.md).

No acredita PASOE/TAS, empresa representativa, paridad de todas las modalidades
de parámetros o aceptación F2. Quedan pendientes equivalencia de declaraciones
independientes con orden/atributos probados, includes generales y modos adicionales,
sólo cuando un corpus/contraste autorizado justifique el siguiente subconjunto.
