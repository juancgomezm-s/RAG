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

## Ventana completa previa a embeddings

El modo original anterior sigue disponible. El modo explícito `--full-window`
admite 32–512 documentos iniciales, con **las mismas guardas de RAM/tiempo**.
No aumenta la capacidad acreditada de la biblioteca ni invita a repetir 20k/50k.
Ejecutar primero la muestra pequeña y sólo la de 512 si queda margen:

```powershell
dotnet artifacts/bin/Rag.Manifest.Phases.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/fases-completas-128 128 --full-window
node tests/Rag.Manifest.Phases.Tests/analyze.mjs artifacts/fases-completas-128

dotnet artifacts/bin/Rag.Manifest.Phases.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/fases-completas-512 512 --full-window
node tests/Rag.Manifest.Phases.Tests/analyze.mjs artifacts/fases-completas-512
node tests/Rag.Manifest.Phases.Tests/analyze.test.mjs artifacts/analizador-control-nuevo
```

La ventana empieza **antes de ProductPlanView**, observa por separado el
WorkspaceStore de LocalWorkbench y el de su Workspace, y anota los checkpoints
de registro/sincronización. La primera termina al cancelar antes de reemplazar;
la segunda llega hasta la entrada del primer lote nuevo de embeddings, antes de
contabilizarlo. Después se completa la publicación para comprobar integridad,
reutilización y ACL. Los stores scratch de extracción y otros trabajos no tienen
eventos individuales; su coste concurrente sí puede aparecer en los totales.

Un AsyncLocal etiqueta solicitud, trabajador y `harness.poll`: el sondeo del
arnés cada 20 ms puede provocar lecturas repetidas y **no representa la frecuencia
del cliente Web**. No atribuir sus asignaciones al publicador ni cambiar el producto
para optimizar ese sondeo. El resumen agrupa cada almacén/lane/fase, cuenta llamadas
y separa ventanas completas de fases anidadas. Las asignaciones de hilo dentro
de una fase síncrona y las acumuladas de proceso en una ventana son métricas distintas.
No sumar agregados con subfases o ventanas; tampoco sus picos.

Los eventos se escriben como JSONL con buffer de 64 KiB, sin mantener una lista
de objetos/strings por evento en el heap medido. Hay además una cota de 50.000
eventos: alcanzarla detiene la corrida con resultado incompleto, nunca Passed.
El coste de serializar/observar sigue incluido y se informa por separado. El
analizador carga eventos **después** de terminar el proceso medido; no es parte
de ese consumo. Acepta también el formato samples.json de la sonda anterior.

En BeforeSync un hijo independiente abre la cita de la publicación previa y
comprueba que otro productor es rechazado; no modifica los bytes del estado.
Otros dos hijos verifican cancelación persistida y revocación posterior. Se
registran PIDs y memoria puntual de cada hijo, que no se suman al pico del padre.
No hay Edge, HTTP ni reinicio de host Web en esta sonda. El analizador rechaza
resultados incompletos; sus fixtures de contrato prueban picos intermedios,
etiquetas superpuestas, ventana entre lanes y compatibilidad del formato anterior.
