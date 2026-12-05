# BUFFER-COPY con asignaciones y retorno de tabla: corte /10

Actualización: el corte posterior [/11 y Linaje /4](F2_RETORNO_TABLA.md) incorpora
el puente nominal por copia con declaración física compartida y catálogo fijado.
Las limitaciones descritas debajo corresponden al corte /10 y su diagnóstico;
el modelo escalar anterior sigue sin representar ese parámetro como variable escalar.

El contrato `abl-data-access/10` conserva la copia nominal de registro y separa
las asignaciones explícitas que siguen a `ASSIGN`. Cada asignación conserva su
rango original, extremo escrito y nombres leídos; el enlace
`CopyAssignmentDependencyCandidate` describe una dependencia textual, no el valor
calculado, orden efectivo, ejecución o escritura persistente.

Subconjunto: origen/destino nominal, selector EXCEPT/USING simple opcional,
asignaciones únicas a campos del mismo destino y RHS plano de nombres/literales
con operadores `+ - * /` separados. No funciones, handles, macros, índices,
asignaciones a otro buffer, conversiones inferidas ni expresiones generales.
Se valida toda la forma y reserva el presupuesto antes de publicar sus extremos;
una cola no soportada no se convierte en copia parcial aceptada. Los campos
sobrescritos no se ofrecen como procedencia del valor final mediante la expansión
de campos de la copia. La expansión continúa siendo deliberadamente acotada.

Los resultados /1–/9 siguen validándose con su versión original; sus mapas y
evidencias no se reinterpretan ni se ofrecen como actuales. Las nuevas extracciones
y mapas usan tareas `abl.data.v10` y `abl.data-map.v10`. No se modifica la biblioteca,
la autorización por fuente, la selección de revisión/perfil ni una captura nativa.

## Caso independiente OpenEdge 11.7

Adaptación propia sin GUI inspirada en estas referencias oficiales de 11.7:

- [Procedimiento que devuelve líneas de pedido](https://documentation.progress.com/output/ua/OpenEdge_latest/gsabl/defining-a-procedure-to-return-order-lines.html).
- [Invocación con OUTPUT TABLE e include compartido](https://documentation.progress.com/output/ua/OpenEdge_latest/gsabl/adding-an-order-line-browse-to-the-customer-wind.html).

El runner usa una copia física Sports2000 local, `-RO -1`, ejecutable fijado por
SHA-256, INI/PF/PROPATH aislados y plazos para hijos propios. OrderLine e Item se
consultan con NO-LOCK explícito. No copia las demos completas ni sus GUI.
La referencia AVM consulta directamente, antes del producto, sin llamar al
procedimiento ni compartir su include/temp-table. Compara todos los valores por
clave de pedido/línea y nombre de campo, incluidos nombre y peso calculado; no
usa ordinales como identidad de campos. Congela catálogo, selectores y huellas.
PREPROCESS, XREF y 4GLTrace se conservan localmente y se distinguen de la salida
de ejecución. Ninguno se publica como corpus en Git.

La ejecución nativa prueba el retorno OUTPUT TABLE del laboratorio; **este corte
no acredita aún un puente de tabla entre módulos en el RAG**. La firma formal
`DEFINE OUTPUT PARAMETER TABLE FOR ...` está fuera del modelo escalar actual y
produce `STRUCT_DECLARATION_TYPE`; la llamada conserva `Pending`, sin bridge
inventado. El include tiene origen segmentado en la capacidad existente de
includes; el mapa de datos conserva `INCLUDE_OR_PREPROCESSOR_SCOPE_UNEXPANDED`,
sin atribuir la declaración del include al procedimiento por conjetura.

Para cerrar ese tramo falta un contrato de parámetros de tabla (posición, modo,
shape/versionado y copiado/por referencia) y vincular declaraciones incluidas con
origen por ocurrencia y perfil. El contraste nativo queda disponible para ese
siguiente corte. LIKE sigue siendo dependencia de esquema, nunca lectura de filas.
No se declara PASOE/TAS, cobertura empresarial, valores deducidos por el grafo ni
aceptación F2 por este caso conocido.

## Reproducción

Desde el checkout, PowerShell 7 y una instalación autorizada ya presente:

```powershell
pwsh -NoProfile -File tests/Rag.Abl.TableReturn.Tests/Invoke-Native.ps1 -InstallationRoot <OpenEdge-local> -OutputDirectory <salida-local-nueva>
dotnet build tests/Rag.Abl.TableReturn.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.TableReturn.Tests/Release/net10.0/Rag.IntegrationTests.dll <salida-core-nueva> <native-root-del-recibo>
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-copy-assign <salida-core>/original
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge <salida-core>/original-browser
```

La última prueba usa Web real, Edge headless con perfil propio y puerto loopback
libre. Abre Código → Linaje, la dependencia del peso y citas originales, y niega
otra fuente/revocación. No usa el puerto de servicio ni modelos y cierra los hijos.
El control `inline` separa sintaxis local de la limitación de ámbito con includes;
no se presenta como la fuente original ni sustituye su cita.
