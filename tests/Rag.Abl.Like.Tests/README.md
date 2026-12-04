# LIKE: dependencia de esquema, no lectura de filas

`data-lineage/2` añade el nodo `TemporarySchemaDeclaration` y la relación
`SchemaShapeDependencyCandidate` para esta forma cerrada:

```abl
DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer.
```

La lógica de producto no depende de esos nombres. Exige un destino calificado
`base.tabla`, una única tabla del esquema seleccionado, perfil completo 11.7,
declaración global única sin clase/rutinas/includes pendientes y ninguna opción
adicional. No confirma la conexión efectiva, alias de base, esquema desplegado,
ejecución ni lectura física. No expande campos, índices, defaults o triggers.
Las citas del nodo y de su relación conservan declaración/referencia LIKE y
esquema seleccionado, con archivo, hash y línea original en el visor existente.

Cuando el subconjunto no acredita la relación, el nodo nominal queda
`UnresolvedSchemaDeclaration`, sin arista inventada. Una forma que el parser
estructural no admite conserva sus diagnósticos previos y no aporta una
dependencia. Nombres sin base, homónimos, perfiles incompletos, otra base,
declaraciones duplicadas, clases, includes y opciones fuera del subconjunto no
se resuelven por parecido. No se deduce PROPATH ni se expande un include aquí.

Los planes/resultados `data-lineage/1` siguen validándose y leyéndose con
`all: true`, sin reinterpretar su grafo. La preparación explícita crea `/2`;
un plan `/1` no se consume como resultado actual de `/2`. No se migra biblioteca,
revisión ni perfil, y abrir Código no genera análisis.

## Pruebas locales

```powershell
dotnet build tests/Rag.Abl.Like.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.Like.Tests/Release/net10.0/Rag.IntegrationTests.dll '<salida Core nueva>'
```

Usa fuentes y esquema propios. El segundo argumento opcional es la raíz emitida
por el arnés nativo siguiente. El tercero puede ser `positive` del rojo previo
con `report.json` y `state` de linaje `/1`: se comprueba conservación exacta y se
añade `/2` a ese estado **sintético**. No apuntarlo a estado real.

```powershell
./tests/Rag.Abl.Like.Tests/Invoke-Native.ps1 -InstallationRoot '<OpenEdge 11.7 local autorizado>' -OutputDirectory '<salida nueva absoluta>'
```

Requiere PowerShell 7 y la instalación previamente autorizada y fijada por hash.
Reutiliza el lanzador de `Rag.Sports2000.ReadOnly.Pilot`: copia propia en Temp,
`-b -RO -1`, procesos de hasta 30 segundos, sin servidor ni credenciales. El
diccionario y consulta directa de referencia se congelan antes del RAG. Se
comparan conjuntos nombre/tipo/extent por nombre, no por ordinal; se guardan
XREF/PREPROCESS/DEBUG-LIST, marcadores, parámetros efectivos y hashes.

El programa `probe.p` sólo declara LIKE: XREF registra referencia de esquema,
sin SEARCH/ACCESS/UPDATE de filas. A añade buffer y asignación temporal -99; B
añade FIND físico y BUFFER-COPY USING CustNum hacia el mismo alias temporal.
La referencia directa y B devuelven clave 1 en el laboratorio. La fuente de A
no se convierte en lectura física del Customer; B cita FIND/copia en líneas
6/7. Los valores observados se contrastan aparte, no se importan como aristas
Observed ni como reglas de negocio. Sin esquema seleccionado no se verifica
el origen heredado de A/B.

El soporte acotado de `FIELD Number LIKE sports2000.Customer.CustNum` se documenta
en [su prueba](../Rag.Abl.FieldLike.Tests/README.md); no equivale a expandir todos
los campos de TEMP-TABLE LIKE. La forma ensayada `LIKE
sports2000.Customer EXCEPT Name` falla con diagnósticos 247/2589/198: no se
anuncia soporte. Esto no modifica `BUFFER-COPY EXCEPT/USING`, cuya regresión
permanece separada. [Referencia oficial](https://docs.progress.com/bundle/abl-reference/page/DEFINE-TEMP-TABLE-statement.html)
actual de DEFINE TEMP-TABLE (13.0); el contraste específico de este corte es
con el compilador 11.7 instalado, no una extrapolación de esa documentación.

## Código -> Linaje en Edge

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-like '<salida Core>/mixed'
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge '<salida Core>/mixed-browser'
```

Reutiliza la Web completa y su autorización por fuente, con credenciales lectoras
efímeras por stdin, perfil de Edge propio y puerto loopback libre. La fixture
mixed contiene la misma cláusula positiva corroborada y una declaración sintética
adicional hacia otra base no seleccionada. Comprueba vista/ruta/citas, negativo,
generación, permiso lector de otra fuente y retiro de fuente/enlaces guardados.
Retira su fuente y cierra los procesos al terminar: repetir requiere otro estado
vigente preparado. No es un despliegue, no usa modelos ni toca 5079 u Ollama.

El conjunto nativo es laboratorio Sports2000, no un corpus empresarial ni TAS.
F2 sigue abierta; quedan expansión heredada y otros tipos/ámbitos/opciones,
además de la validación representativa y entornos acordados.


Actualización: la [expansión de campos del catálogo seleccionado](../Rag.Abl.LikeFields.Tests/README.md)
se entrega por separado en estructura /10 y linaje /3. Este documento conserva
el contrato y los límites históricos de su corte; no implica expansión de
formatos, valores iniciales, índices ni opciones generales.
