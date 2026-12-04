# Sonda acotada de retención del manifiesto

Diagnóstico Windows, .NET 10, Node y `dotnet-dump` **ya instalado** en
`$env:USERPROFILE\.dotnet\tools`. No instala herramientas ni descarga modelos.
Solo acepta una salida nueva dentro de `artifacts` del checkout. Genera sus
propios 128 TXT, publica por el Core SQLite y añade otros 32, con vectores
deterministas de 1.024 dimensiones. No recibe bibliotecas, documentos o perfiles
existentes; no inicia HTTP ni llama a inferencia/GPU.

```powershell
dotnet build tests/Rag.Manifest.Retention.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
node tests/Rag.Manifest.Retention.Tests/profile.cjs artifacts/manifest-retention-nuevo
```

La sonda usa el `BeforeStateReplace` existente de su propia instancia de
`WorkspaceStore`. Detiene la primera escritura del preflight de
`SyncDocumentLibraryCoreAsync`, después de preparar/serializar el estado y
antes del reemplazo atómico. Comprueba que no se hayan generado embeddings
adicionales. El controlador captura solo ese PID antes y después de un GC
forzado **diagnóstico**, cancela el productor, comprueba la publicación anterior
en lector fresco y reintenta explícitamente. Verifica 160 documentos, ausencia
de reembeddings de los 128 anteriores y denegación por revocación de búsqueda y
cita guardada. No mide rendimiento, calidad semántica ni capacidad de 20k/50k.
La barrera retiene el bloqueo de su estado para capturarlo: la lectura fresca
se prueba después de cancelar, no es un ensayo Web de lectura simultánea.

Guardas de esta sonda pequeña:

- Inicio: al menos 2.816 MiB físicos libres.
- Antes de cada captura: al menos 2.560 MiB libres y proceso menor de 256 MiB
  privados. Si no hay margen, se informa `SkippedInsufficientMemory`.
- Watchdog: 2.304 MiB libres, 384 MiB privados y cinco minutos; son guardas
  blandas, no una cota dura de asignación del SO. Parada: `StoppedByResourceGuard`.
- Colector: treinta segundos. El controlador termina exclusivamente sus hijos
  propios en `finally`; conserva `closed.json`, métricas y diagnóstico.

Un fallo o parada no autoriza editar el diario, promover estado ni aumentar la
guarda. Una terminación abrupta puede dejar un temporal de este ensayo; su
publicación anterior se debe comprobar antes de cualquier reintento.

Los volcados `Full` permanecen locales y pueden contener rutas del equipo. No
se publican ni se adjuntan a Git. Su captura toca páginas de memoria y el GC
forzado altera el estado del proceso: no comparar esos tiempos/working set con
un benchmark normal de publicación. Se registran por separado privado,
residente, asignaciones acumuladas y la información del último GC.

## Analizar cuando la sonda ya cerró

No adjuntar el analizador a servicios activos. Abrir un solo volcado cada vez
y comprobar antes el margen de RAM del equipo:

```powershell
& "$env:USERPROFILE\.dotnet\tools\dotnet-dump.exe" analyze artifacts/manifest-retention-nuevo/after-gc.dmp -c 'dumpheap -stat' -c 'dumpheap -type Rag.Core.DocumentLibraryState -short' -c 'dumpheap -type Rag.Core.WorkspaceStore+StatePayload -short' -c 'exit'
```

Las direcciones cambian en cada ejecución. Con el método table de la clase
exacta, `dumpheap -mt METODO_TABLE -short` evita confundir registros con tipos
genéricos de metadatos que contienen el mismo nombre. En la versión instalada
de SOS se usa `gcroot DIRECCION` y `objsize DIRECCION`; `gcroot -all` no es una
opción admitida. Consultar `help gcroot` si cambia la versión.

Seguir raíces, no solo tamaños agregados: `dumpheap -stat` incluye objetos sin
raíz y espacio libre. `objsize` recorre lo alcanzable desde una raíz y puede
contar objetos compartidos con otra; no sumar gráficas como si fueran disjuntas.
Las raíces de pila pueden incluir referencias conservadoras; contrastarlas con
la pila y con el uso posterior de la variable en el código. Un total de SOS
`-live`, el heap informado por el último GC y los bytes privados no son la misma
medida ni necesariamente la misma instantánea.

## Resultado medido el 4 de diciembre

Sobre Main `780b10c`, el cuerpo de la sonda pasó 8/8 controles. A la barrera,
unos 112 MiB privados y 17 MiB de heap informado, frente a unos 86 MiB
comprometidos en la información del último GC. SOS encontró dos
`DocumentLibraryState`: la referencia `registered` del preflight y el estado de
la transacción de `WorkspaceStore.Access/Save`; cada gráfica alcanzable midió
185.028 bytes. El `StatePayload` activo, con 129.176 bytes de contenido UTF-8,
alcanzó 131.640 bytes. Sus dos bloques de 64 KiB tienen raíces desde `Save`.

Eso identifica retención en una ruta concreta del Core, **no el dominador del
pico de 2,74 GiB en 20k**. La muestra no tiene la densidad de mantenimiento,
historial y diario de publicación de aquella corrida. Además, la barrera ocurre
después de la comparación y validación: puede omitir sus picos transitorios.
La evidencia local está en `artifacts/manifest-retention-20261204/RECIBO.md`.
No se cambió producto, ni se repitió 20k/50k ni se modificaron 5079/Ollama.
