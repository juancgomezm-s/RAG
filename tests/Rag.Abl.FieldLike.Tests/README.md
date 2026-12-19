# FIELD LIKE estático con catálogo

Estructura `abl-local-structure/9` admite referencias nominales FIELD LIKE y
linaje `/2` muestra la dependencia hacia el campo del esquema seleccionado.

```abl
DEFINE TEMP-TABLE ttField NO-UNDO
 FIELD Number LIKE sports2000.Customer.CustNum
 FIELD Caption LIKE sports2000.Customer.Name.
```

El producto no depende de esos nombres. El subconjunto certificado exige
`base.tabla.campo`, catálogo único, perfil completo 11.7, tabla temporal global
única, sin rutinas/clases/includes pendientes ni overrides. Se limita a INTEGER
y CHARACTER escalares con EXTENT 0 explícito en catálogo en /2–/5. La proyección
`data-lineage/6` añade DECIMAL y DATE escalares, contrastados con AVM 11.7 mediante
`Invoke-Native.ps1 -ScalarTypes`; [alcance y diagnóstico F2](../../docs/F2_LIKE_ESCALARES.md).
El nodo
`TemporaryFieldSchemaDeclaration` expone el tipo **del catálogo candidato** y
`FieldSchemaDependencyCandidate`; no confirma tipo efectivo de una conexión,
lectura de filas ni valor ejecutado. Conserva citas de campo, tabla temporal y
campo del catálogo, con archivo/hash/línea original.

Sin catálogo, con ambigüedad, otra base, perfil incompleto, overrides, arrays o
tipos fuera del subconjunto, `UnresolvedFieldSchemaDeclaration` conserva tipo
nulo. Las formas rechazadas por la gramática conservan el diagnóstico, sin
aceptar un prefijo válido como declaración completa. No se resuelve el nombre
corto usando la única tabla seleccionada ni se deduce PROPATH o alias efectivos.

En la declaración tipada, `TypeName="LIKE"` es un marcador de **sintaxis** con
TargetNames/Options y rango original; no es un tipo efectivo ni un INTEGER por
defecto. Sólo estructura /9 puede emitirlo. Las versiones anteriores conservan
su parser y metadata exactos. Los grafos /2 antiguos sobre estructura /8 no
cambian: este complemento se habilita por la versión estructural fijada en sus
dependencias. Preparar de nuevo es explícito; abrir Código no regenera nada.

No expande los campos completos de TEMP-TABLE LIKE ni habilita copia campo a
campo de un alias/herencia. BUFFER-COPY mantiene su contrato y sus incertidumbres.

## Core y contraste nativo

```powershell
dotnet build tests/Rag.Abl.FieldLike.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.FieldLike.Tests/Release/net10.0/Rag.IntegrationTests.dll '<salida Core nueva>'
./tests/Rag.Abl.FieldLike.Tests/Invoke-Native.ps1 -InstallationRoot '<OE11.7 autorizado>' -OutputDirectory '<salida nueva absoluta>'
dotnet artifacts/bin/Rag.Abl.FieldLike.Tests/Release/net10.0/Rag.IntegrationTests.dll '<otra salida Core nueva>' '<raíz nativa>'
```

PowerShell 7; instalación existente y fijada por hash. El arnés reutiliza el
lanzador de Sports2000 con copia propia en Temp, -RO -1, procesos acotados a
30 segundos, sin servidor ni datos corporativos. Captura diccionario de CustNum
y Name como referencia independiente antes del RAG y consulta el buffer temporal
por los nombres Number/Caption, nunca por ordinal. Guarda hashes, parámetros,
PROPATH, XREF/PREPROCESS/DEBUG-LIST y cierre de procesos.

En 11.7.0.1388: Number hereda INTEGER/0, Caption CHARACTER/0. La forma corta
Customer.CustNum también compila; el RAG la conserva sin resolver en este corte.
RagMissingField falla en compilación con 201/196 y no se ejecuta. La unidad de
declaración registra REFERENCE en XREF, no SEARCH/ACCESS/UPDATE de filas. El XREF
agrupa ambas referencias en línea 1 (inicio de declaración); las citas de campo
del RAG son líneas 2/3 verificadas directamente en los bytes originales, no una
reconstrucción inventada del XREF. No se importa ejecución como arista observada.

El tercer argumento Core opcional puede apuntar a `positive` del rojo previo
(report.json/state, estructura /8): comprueba conservación de parser y reporte.
Use únicamente el estado sintético del arnés.

## Código -> Linaje en Edge

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-field-like '<salida Core>/mixed'
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge '<salida Core>/mixed-browser'
```

Web completa, autorización existente, grants lectores efímeros por stdin,
Edge con perfil propio y puerto loopback libre. Verifica tipos/citas, dependencia
sin lectura física, campo ausente sin tipo/ruta inventada, generación incorrecta,
permiso negativo, enlace directo y retiro de fuente sin restos. Mixed añade un
negativo sintético al caso corroborado, no se presenta todo el archivo como una
ejecución AVM. El arnés retira su fuente, revoca credenciales y cierra procesos:
repetir requiere otra preparación vigente. No modifica 5079, Ollama ni biblioteca.

F2 sigue abierta: el laboratorio no representa corpus/negocio empresarial ni
TAS/PASOE. Quedan expansión completa heredada, otros tipos/overrides/ámbitos y
la validación representativa con perfil efectivo y referencia independiente.


Actualización: la [expansión de campos del catálogo seleccionado](../Rag.Abl.LikeFields.Tests/README.md)
se entrega por separado en estructura /10 y linaje /3. Este documento conserva
el contrato y los límites históricos de su corte; no implica expansión de
formatos, valores iniciales, índices ni opciones generales.
