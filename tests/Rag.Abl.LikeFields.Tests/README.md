# Campos de TEMP-TABLE LIKE, catálogo seleccionado

`abl-local-structure/10` acepta `LIKE base.tabla` seguido de campos locales
`FIELD nombre AS tipo`, sin opciones adicionales. `data-lineage/3` expande los
campos del catálogo seleccionado, conservando nombre ABL, tipo y EXTENT explícito.
Cada campo heredado cita su definición .df y la declaración original. Los campos
locales tienen procedencia propia. No se expanden índices, formatos, valores
iniciales ni restricciones; no se crea una lectura de filas ni escritura física.

Subconjunto: declaración global única, base/tabla calificadas, perfil completo
11.7, un único candidato de esquema completo y versionado. El conjunto elegido
se expande entero o no se expande: catálogo vacío, EXTENT desconocido, campos
duplicados, colisión local, perfil incompleto, includes no resueltos, ámbito o
cláusula no soportados dejan incertidumbre explícita. Un catálogo fijado no prueba
por sí solo que sea el esquema desplegado o que no omita campos de esa base.
La comparación nativa de este corte certifica solamente el catálogo del ensayo.

Los informes /1 y /2 se validan con su semántica original y quedan históricos;
no se recalculan al abrir la pantalla. La nueva versión se solicita por la ruta
normal de análisis. El parser /9 sigue disponible y se compara contra su informe
guardado. Las ACL, revisión/perfil y comprobación de bytes de las citas existentes
siguen vigentes.

## Reproducir

PowerShell 7, desde la raíz del repositorio; directorios de salida nuevos:

```powershell
dotnet build tests/Rag.Abl.LikeFields.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
./tests/Rag.Abl.LikeFields.Tests/Invoke-Native.ps1 -InstallationRoot '<OpenEdge11.7 autorizado>' -OutputDirectory '<salida absoluta nueva>'
dotnet artifacts/bin/Rag.Abl.LikeFields.Tests/Release/net10.0/Rag.IntegrationTests.dll '<Core nuevo>' '<raíz nativa del recibo>' '<fixture histórico /9 con report.json>'
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-like-fields '<Core nuevo>/mixed'
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge '<Core nuevo>/mixed-browser'
```

El tercer argumento Core es opcional; si se utiliza, el segundo debe apuntar al
ensayo nativo. El launcher reutiliza el ejecutor revisado del laboratorio, valida
el binario instalado11.7.0.1388 por SHA-256 y crea copia Sports2000 en Temp con
`-RO -1`, INI/PROPATH propios y tiempos acotados. Sólo consulta metadatos y buffer
temporal; no consulta filas Customer. Fija el diccionario antes del RAG y lo
compara con metadata del buffer por nombre/tipo/EXTENT, no identidad por ordinal.
XREF/PREPROCESS/DEBUG-LIST son contraste de compilación separado de ejecución.
No se usa WRITE-XMLSCHEMA para deducir tipos o lecturas.

Core incluye array sintético, campo local, catálogo ausente/ambiguo, perfil
incompleto, colisión, presupuesto agotado sin grafo parcial y reinicio. Edge usa
la Web completa en loopback/puerto libre y perfil temporal: Código → Linaje,
tipos/EXTENT y citas originales, campo local, no atribución de lectura, generación
incorrecta, permisos y revocación por enlace directo. El array es un control
sintético separado; Customer del laboratorio contiene EXTENT0. No se presenta
ese control como metadata nativa de Sports2000.

Sin corpus de usuario, secretos, datos/DB/trazas nativas en Git, despliegue,
Ollama ni migración de bibliotecas. No prueba PASOE/TAS ni acepta F2.
