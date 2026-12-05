# Fases de memoria del preflight de publicación

Desde la raíz del repositorio, con .NET 10, Windows y una salida nueva:

```powershell
dotnet build tests/Rag.Manifest.Phases.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Manifest.Phases.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/manifest-phases-nuevo 128
node tests/Rag.Manifest.Phases.Tests/analyze.mjs artifacts/manifest-phases-nuevo
```

Node solo resume JSON local; no es una dependencia del producto. El arnés admite
32–256 documentos iniciales, divisibles entre ocho, exclusivamente en una carpeta
nueva bajo `artifacts`. No acepta una biblioteca existente. No abre HTTP, utiliza
modelos, instala herramientas ni cambia servicios. Los vectores de 1.024
dimensiones son un proveedor determinista inyectado en memoria.

Construye tres publicaciones SQLite mediante el plan y trabajo reales de
`LocalWorkbench.ProductPublishAsync`, con mantenimiento por documento, cambios
de contenido, diario durable y dos pruebas históricas de publicación. Después
añade un cuarto de documentos y modifica un octavo. Guarda las densidades antes
del intento y en `BeforeSync`, incluido tamaño de estado y estado del diario.
Es una muestra de esas estructuras; no reproduce todos los datos de una corrida
grande ni demuestra una extrapolación lineal.

La observación interna es por instancia y está desactivada por defecto. No recibe
contenido, rutas o estado. Separa:

- lectura de envoltura, conversión/checksum, deserialización y validación;
- las dos serializaciones completas utilizadas por la comparación de preflight;
- validación de la transacción, snapshot UTF-8, envoltura/flush y reemplazo.

La primera ventana cancela **al productor** antes de reemplazar el estado, usando
su token real; no simula cancelar una espera HTTP. La segunda mide el preflight
del reintento explícito y un reemplazo exitoso. Ambas terminan antes de embeddings
nuevos. No son una comparación de rendimiento antes/después de una optimización.
El reintento se hace desde un `LocalWorkbench` nuevo; dos procesos lectores
independientes comprueban persistencia tras cancelación y revocación, registran
sus PIDs, terminan y no cambian los bytes del estado. Esto no equivale a reiniciar
una Web ni a una prueba visual de Edge.

`samples.json` registra límites de fase y muestras de diez milisegundos, privados,
working set, asignaciones acumuladas de proceso y de hilo, heap estimado sin GC,
información del **último** GC y contadores de colecciones. No se fuerza GC ni se
generan volcados. El total asignado no es memoria retenida; heap estimado, heap
del último GC, compromiso GC, privados y working set no son intercambiables.

Las llamadas de observación asignan y tardan: se contabilizan sus asignaciones
por separado. Los intervalos y picos incluyen ese coste y actividad concurrente;
sus tiempos no miden latencia del producto sin instrumentar. Las fases agregadas
contienen subfases: **no sumar filas solapadas** de `phases.json`. Un pico
muestreado tampoco demuestra la máxima memoria alcanzada entre muestras.

Guardas blandas: inicio con al menos 2.816 MiB físicos libres, interrupción si
baja de 2.304 MiB, privados propios superiores a 384 MiB o cinco minutos. La
guarda se revisa cada 500 ms; no es un límite duro del sistema. El arnés no libera
RAM de otros procesos ni solicita aumentar estas cotas para terminar.

Comprueba integridad de la publicación previa y cita intacta, rechazo de una
cita cuyo archivo cambió, consulta durante el vectorizado, reintento sin duplicar
documentos, reutilización de los no modificados y ACL también en un proceso
nuevo. `checks.json`/`result.json` separan controles de las mediciones. Una corrida
pequeña que pase no acredita 20k/50k ni identifica por sí sola el objeto dominante
de una corrida distinta.
