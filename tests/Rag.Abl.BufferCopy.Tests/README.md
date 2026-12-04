# Linaje nominal de BUFFER-COPY

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Tests/Release/net10.0/Rag.Abl.BufferCopy.Tests.dll artifacts/buffer-copy-check
```

Requiere una salida nueva. Crea exclusivamente fuentes y estados sintéticos;
no ejecuta ABL, no abre bases ni usa el puerto de la aplicación instalada.
Guarda `checks.json`, los mapas por caso y `result.json`.

El contrato de datos `/6` conserva la forma nominal
`BUFFER-COPY origen TO destino [NO-ERROR]` como lectura/copia potencial de
registros. No expande campos, evalúa conversiones ni demuestra ejecución,
creación implícita, triggers o persistencia. `EXCEPT`, `USING`, `ASSIGN`,
`NO-LOBS` y expresiones dinámicas quedan explícitamente sin soporte.
Los resultados `/1` a `/6` conservan su interpretación al abrirse. El corte
posterior [`/7`](../Rag.Abl.BufferCopy.Fields.Tests/README.md) admite selectores
literales EXCEPT/USING y una proyección de campos explícitos acotada; no
reinterpreta ni expande automáticamente los resultados `/6` guardados.

La declaración temporal admite `NO-UNDO`, `SERIALIZE-NAME` literal y `LIKE`
nominal en ese orden, o la gramática de campos explícitos ya existente.
`LIKE` no importa automáticamente los campos del esquema y
`SERIALIZE-NAME` no convierte una temp-table en tabla física. Otras cláusulas
no se aceptan como un prefijo válido. Alias y homónimos conservan sus
incertidumbres y nunca convierten una declaración temporal en escritura
persistente confirmada.

En Código → Linaje, el resultado nuevo muestra el acceso temporal, su cita
de declaración y la arista `BufferCopyPotential`. Los enlaces con el esquema
seleccionado son candidatos; no prueban la base efectiva de la aplicación.
El acceso a resultados y citas sigue sujeto a revisión, perfil y permiso de
la fuente.

La [referencia oficial de BUFFER-COPY](https://docs.progress.com/bundle/abl-reference/page/BUFFER-COPY-statement.html)
describe una gramática mayor que este subconjunto. La regresión no afirma
compatibilidad completa con esa gramática ni sustituye una referencia
independiente del corpus autorizado.
