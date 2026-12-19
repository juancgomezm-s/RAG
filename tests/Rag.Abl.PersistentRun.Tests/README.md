# Origen literal de RUN persistente, sin resolución de instancia

Primero se congela la referencia **propia**, independiente del parser:

```powershell
./tests/Rag.Abl.PersistentRun.Tests/Invoke-Native.ps1 -InstallationRoot $openEdgeLocal -OutputDirectory $freshNative
dotnet build tests/Rag.Abl.PersistentRun.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.PersistentRun.Tests/Release/net10.0/Rag.IntegrationTests.dll core $freshCore $freshNative
dotnet artifacts/bin/Rag.Abl.PersistentRun.Tests/Release/net10.0/Rag.IntegrationTests.dll edge $freshCore
```

El contraste AVM exige el ejecutable fijado de OpenEdge Windows 11.7.0.1388.
Cuatro procesos con plazo de 30 segundos, sin BD/red ni instalación: compara
handles **durante** la llamada, destino marcador tras reasignación/escape y
salida DATASET BY-VALUE (fila devuelta con identidad distinta). Incluye fuentes
propias, PREPROCESS/XREF/DEBUG-LIST, contexto y hashes; no infiere identidad de
igualdad de filas. Sus salidas son laboratorio sintáctico, no evidencia de un
sistema empresarial ni prueba de PASOE. No se ejecuta el ejemplo donante.

## Subconjunto construido

Código → Linaje → llamadas dinámicas → seleccionar mapa de includes →
**Ver origen persistente**. Reutiliza catálogo, revisión, ACL, evidencia y
visor de citas existentes; no añade menú ni ejecución ABL Web.

El reporte `abl-persistent-run-candidates/1` es una lectura sin persistencia:
declaración única `DEFINE VARIABLE ... AS HANDLE NO-UNDO`, creación literal
`RUN archivo.p PERSISTENT SET variable` y `RUN rutina IN variable` adyacentes,
ambos en el cuerpo principal. La proyección del perfil debe estar completa y
los rangos críticos tener origen físico, con archivo/hash/línea. Conserva orden
PROPATH y verifica por streaming los bytes del archivo candidato antes y al
terminar. No introduce caché o identidad por ruta/metadata.

El estado **siempre es Unknown** y `runtimeVerified=false`: el archivo mencionado
es un candidato de creación, nunca un destino ejecutado/instancia conocida.
`argumentsState=NotAnalyzed` conserva la frontera de firma/instancia DATASET.
No cambia el grafo dinámico, contratos o reportes históricos. No utiliza la
referencia nativa para convertir el estado estático en observado.

Sin candidato ante declaración compartida/duplicada, creación múltiple o con
opciones no admitidas, escritura/alias/uso anterior del handle, llamada intermedia,
condición o registro de evento anterior, fuente cambiada o destino fuera del
inventario. Los usos en otra rutina, otros modos y expresiones dinámicas siguen
desconocidos. No prueba ausencia de efectos ocultos, actividad AVM, código `.r`
seleccionado, alcance remoto ni reaching definitions generales.

Límites: raíz virtual 1 MiB/25k tokens, 64 llamadas, 2048 fragmentos de origen,
16 archivos candidatos y 8 MiB únicos de verificación (1 MiB cada uno).
Si un presupuesto se agota, se omiten los candidatos y no se anuncia cobertura.
Cancelación no devuelve resultado. La consulta revalida activación/perfil/bytes;
la Web vuelve a comprobar configuración y usa autorización por fuente existente.

## Barreras separadas

La prueba guarda el grafo dinámico anterior y comprueba que no cambia. Un caso
literal distinto, sin handle receptor, conserva contratos DATASET Pending aunque
el AVM propio entregue filas: coincidencia de nombres/estructura no prueba vínculo
de instancia. Esta entrega no implementa firmas DATASET, transferencia de
instancia, callback FILL ni acumuladores y no acepta F2.

`public <replay>` prepara explícitamente la proyección perfilada de includes que
requiere esta lectura (el recorrido de ingesta anterior usa otro mapa), comprueba
que no modifica el expediente ya sellado y luego lee el ProDataSet público:
espera origen candidato `OrderEntity.p`, mantiene Unknown y argumentos sin analizar,
y comprueba lectura sin mutación. Marca además en el launch QA el recorrido
Edge público de esta vista, sin pasar esperados a la ingesta. Requiere la captura local y referencia previas;
no se redistribuyen en Git. Un perfil de fixture sin BD sólo declara contexto
sintáctico, no un catálogo físico ni tipos empresariales.

Edge abre la Web completa en un puerto efímero loopback, perfil propio, lectura
autorizada y credenciales por stdin, revocadas al terminar. Prueba negativos y
abre la cita original. Conservar recibos/capturas; retirar sólo estados/perfiles
propios cerrados a Papelera. No tocar 5079, Ollama o la biblioteca real.
