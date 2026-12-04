# Alias de buffer con homónimo temporal

`abl-data-access/8` corrige un caso medido en 11.7: `DEFINE BUFFER physical FOR
Customer` conserva candidatos físicos del esquema seleccionado aunque exista una
temp-table Customer. La declaración del alias se incluye en las citas del acceso.
No convierte el candidato nominal en base efectiva o ejecución observada. No
escoge entre dos esquemas, ni inventa destino de declaración incompleta, posterior,
duplicada o dinámica. Sin esquema físico seleccionado, un alias que coincide con
una temp-table queda sin confirmar. La sintaxis explícita `FOR TEMP-TABLE` sigue
fuera de la gramática estructural actual: queda desconocida, nunca física por
homonimia. Los accesos directos a una temp-table conservan su clasificación.

El visor existente añade líneas del archivo original verificadas junto a los
offsets. Se calculan de los mismos bytes completos ya comprobados, sin releer una
ruta ni adivinar posiciones de PREPROCESS. UTF-8 y codificaciones simples admitidas
usan LF/CRLF/CR; para UTF-16 o más de 200000 líneas se conserva el offset sin
inventar línea. Esta metadata de lectura no cambia la serialización histórica de
los extractos. La prueba cruza líneas originales con XREF nativo y UTF-8 con
caracteres multibyte y CR.

El contrato `/8` crea tareas y mapas nuevos; `/1`–`/7` siguen validándose según su
versión original. No se corrigen retrospectivamente ni se migran bibliotecas.
Los campos EXCEPT/USING de `/7` permanecen con el mismo alcance; alias e herencia
LIKE no habilitan expansión de campos. LIKE queda como siguiente hueco, porque
el soporte de alias no estaba cerrado y se priorizó este defecto reproducido.

```powershell
dotnet build tests/Rag.Abl.BufferAlias.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferAlias.Tests/Release/net10.0/Rag.IntegrationTests.dll NUEVA_SALIDA
```

Fuentes y esquema propios sintéticos, sin motor ni BD. Opcionalmente añadir una
raíz de laboratorio generada por el comando siguiente como segundo argumento.
El tercero puede ser un estado sintético del arnés rojo original (con baseline.json
y state) para comprobar conservación de `/7` y coexistencia explícita de `/8`.
Esa comprobación añade el análisis nuevo al estado de ensayo, conserva el mapa
original y no se debe apuntar a un estado de uso real.

```powershell
./tests/Rag.Abl.BufferAlias.Tests/Invoke-Native.ps1 -InstallationRoot '<instalación local autorizada 11.7>' -OutputDirectory '<salida local absoluta nueva>'
```

Reutiliza el lanzador revisado de `Rag.Sports2000.ReadOnly.Pilot`: huella fijada del
AVM, copia Sports2000 en Temp, procesos propios de hasta 30 s, `-RO -1`, sin red ni
servidor. Consulta de referencia y diccionario congelados antes del análisis del
RAG; XREF/PREPROCESS/DEBUG-LIST, marcadores de buffer físico y temporal, hashes y
recibo con PID/cierre. Sólo se modifica una temp-table de la sesión. El estado del
RAG no importa esa ejecución como prueba de sus propios accesos: es un contraste
independiente de la interpretación estática de los mismos bytes de fuente.

La documentación [DEFINE BUFFER](https://docs.progress.com/bundle/abl-reference/page/DEFINE-BUFFER-statement.html)
describe la opción TEMP-TABLE; la referencia nativa 11.7 es la comprobación de
este corte. No se generaliza la documentación de una versión posterior a 11.7,
PASOE/TAS o un corpus empresarial.

## Código → Linaje en la Web completa

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-alias '<salida Core>/native'
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge '<salida Core>/native-browser'
```

Reutiliza el arnés existente, con catálogo sintético, permisos reales de fuente,
credenciales lectoras efímeras por stdin, perfil propio de Edge y loopback libre.
Comprueba candidatos, declaración/acceso/esquema por citas originales, recorrido
estático y ausencia de ruta al alias no resuelto, generación equivocada, lector
sin permiso y revocación. Al concluir retira su fuente, revoca credenciales y
cierra sus procesos; repetir requiere otro estado preparado. No toca 5079,
Ollama, fuentes empresariales o biblioteca real. Capturas nativas y DB no se
redistribuyen en Git. No acredita F2 completa.
