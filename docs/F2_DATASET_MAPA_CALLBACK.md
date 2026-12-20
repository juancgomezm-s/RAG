# DATASET: firma compilada, mapa efectivo y acumulación observada

Extensión opt-in del expediente runtime, sin reinterpretar /1 ni promover los
cuatro contratos estáticos Pending. `/2` admite esquema/mapa; `/3` agrega el
subconjunto de rutina acumuladora observada. El host configura el paquete y
Código → Linaje usa el panel de ejecuciones existente. No hay ejecución ABL
desde la Web ni nuevas herramientas para el modelo.

## Comprobaciones separadas

1. **Firma/esquema.** Esquema de la definición del callee capturado al crear la
   instancia, antes de recibir un DATASET por referencia. Se compara con el
   argumento y con el DATASET efectivo del callee, no sólo consigo mismo después
   de aliasarse. XMLSchema nativo completo (también relaciones e índices),
   metadatos nombre/tipo/EXTENT y declaraciones físicas vía proyección de include
   vigente. Este subconjunto exige las mismas declaraciones físicas y campos
   escalares. Dos esquemas con nombres iguales pero tipo o EXTENT diferente se
   contrastan con exportaciones AVM propias y resultan incompatibles. No es un
   verificador general de equivalencia XSD o firmas DATASET.
2. **Identidad.** Se conserva la observación de handle durante la invocación.
   Compatibilidad de esquema no significa compartir instancia. Las identidades
   continúan limitadas a ejecución/perfil/fuentes fijados.
3. **Mapa.** `DATA-SOURCE-COMPLETE-MAP` se captura después de attach y antes del
   cuerpo de fetch/detach, desde el buffer del DATASET admitido. Se contrastan
   caller/callee, buffer/instancia, campos/tipos/extents y catálogo `.df` fijado.
   OrderLine.ExtendedPrice usa default; Customer.Name → CustName es explícito.
   ATTACHED-PAIRLIST `?` no invalida el mapa completo por defecto. Un campo común
   como Price conserva el buffer correspondiente; un mapa de ttItem no puede
   acreditarse para ttOline. Se conservan todos los pares, incluso varios orígenes
   para un destino; no se elige un ganador ni se deduce una lectura física.

La sonda propia exporta sólo esquema/metadatos, con hash de worker fijado. Archivos
y encabezados llevan sesión; antes existía una colisión experimental cuando se
reiniciaban handles entre procesos y se rechazó la captura. Las exportaciones se
unen a creación, puntos de llamada DEBUG-LIST, entrada/dispatch y retorno de esa
ejecución. Se rechazan mezcla de sesión, buffer distractor, evidencia ausente,
worker cambiado, esquema ajeno o perfil/sello obsoletos. No se sustituyen las
guardas /1 por este protocolo. No es una firma del custodio del archivo.

En AVM 11.7.0.1388 consultar el mapa sin DATA-SOURCE adjunto produjo 12781; la
sonda comprueba VALID-HANDLE antes de leer esos atributos y deja ese estado
desconocido. La [referencia del atributo](https://documentation.progress.com/output/ua/OpenEdge_latest/pdsoe/PLUGINS_ROOT/com.openedge.pdt.langref.help/rfi1424920100076.html)
describe el mapa completo y lo distingue de los pares explícitos. La ejecución
local, no el título de la documentación, acredita la compatibilidad 11.7 probada.

## Callback y acumulación: subconjunto de /3

El lexer compartido reconoce una forma cerrada: procedimiento con INPUT DATASET,
variable DECIMAL local, FOR EACH temporal con igualdad de clave al padre,
acumulación de un campo temporal y asignación al campo temporal del padre.
Nombres y operandos salen de la fuente; no hay reglas por nombre de producto ni
oráculo como entrada. Otra forma, directivas o un cuerpo ambiguo no se aprueban.

Se exige entrada/retorno nativos de la rutina dentro del padre, instancia y
DATASET, y eventos instrumentados de entrada, términos y efecto. Se comprueban
claves de padre, tokens de fila sin repetición y cada suma decimal registrada.
La respuesta conserva compromisos de valores y citas del cuerpo, no filas crudas.
La línea nativa del llamador es -1 y la original de invocación permanece null;
la cita del cuerpo es otra evidencia y no se disfraza de punto de dispatch.

Registrar AFTER-FILL no prueba activación. La etiqueta de invocación observada no
certifica el mecanismo interno del evento ni todos los caminos. En el laboratorio
hay seis acumulaciones observadas, no una por cada padre: la tercera llamada de
A no invoca esa rutina. No se atribuye un motivo no capturado. El caso ausente
también carece de invocación; eso no acredita suma cero ni ausencia global.

El contraste independiente ya sellado permanece fuera del índice: 6 líneas y
4402.02, 5 líneas y 2812.98, pedido ausente. La fuente usa ExtendedPrice almacenado,
no Qty × Price. Comparar los compromisos después del RAG no alimenta esos importes
al importador. Son datos de laboratorio, no reglas empresariales aceptadas.

## Reproducir y límites

```powershell
dotnet build tests/Rag.Abl.ReceiverScopes.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
# Misma instalación/record autorizado; salida nueva. No descargan componentes.
./tests/Rag.Abl.ReceiverScopes.Tests/Invoke-ProDataSet.ps1 -InstallationRoot $oe -RecordRoot $record -OutputDirectory $native -SchemaMap -Callbacks
# Repetir analyze de Rag.ProDataSet.Discovery.Tests para un replay nuevo.
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll instances-callback $output $native $replay
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge $replay
```

Para esquema/mapa solamente: `-SchemaMap` y modo `instances-schema`. El modo
original `instances` sigue verificando /1. Las salidas adversarias son sintéticas,
separadas de las capturas nativas. El oráculo no se indexa, cambia ni convierte
en explicación del corpus. No se distribuyen fuentes/bases/binarios ajenos.

Antes/después: 4 etapas estáticas/Partial y 4 contratos Pending se mantienen;
runtime conserva 8 llamadas/8 identidades DATASET y añade 8 esquemas compatibles,
24 mapas de buffer y 6 acumulaciones observadas. No se agregan ocho etapas
semánticas ni se declara convergencia general. Fuera del corte: firmas de
declaraciones distintas, arrays positivos, BIND/DATASET-HANDLE, remoto/PASOE,
atribución física de lecturas, otros callbacks/operadores y aceptación F2/19 ACE.
5079, Ollama, red y bibliotecas de trabajo permanecen fuera del ensayo.

## Explicación determinista en Código → Linaje

El panel de ejecuciones ahora resume la selección por padre, el campo sumado,
el efecto temporal y el mapa efectivo de esa instancia. No es una respuesta
generada en Consulta. Las afirmaciones se construyen únicamente después de
admitir el callback; sus operandos salen de la forma cerrada ya comprobada.
Cada cláusula conserva su rango original y SHA256, más las etapas runtime o de
mapa que la respaldan. No se usan el total esperado, el nombre de una regla ni
salidas del oráculo para producir la explicación. Los totales/filas no se exponen.

En el caso público fijado, las citas originales son OrderSource.p:37 (igualdad
de padre), :38 (sumar directamente ttOline.ExtendedPrice) y :40 (asignación a
ttOrder.OrderTotal). El mapa enlaza el operando con OrderLine.ExtendedPrice;
no certifica por sí solo una lectura física ni un valor persistente no alterado.
No se interpreta como Qty × Price. Ante varios pares no se elige un origen.

Si no hay callback observado en el padre admitido, se informa que no puede
afirmarse un total, ni siquiera cero. No se heredan explicación/citas de otra
sesión. Los formatos sin admisión de callback no se convierten en ese negativo.
Revocación, perfil/captura obsoletos o evidencia faltante conservan el rechazo.
No se reescriben los informes guardados ni se añade pantalla, menú o proveedor.

Siguiente criterio general: **DES-014**, candidato de concepto/regla extraído
antes de preguntar y sin sugerir su nombre, con Condition/Effect/Scope/Evidence
y contraste independiente. Este resumen de una ejecución conocida no lo cumple:
el descubrimiento sigue en cuatro etapas/Partial, dos candidatos desconocidos
y cuatro contratos DATASET Pending. Tampoco sustituye el contraste reservado
de EVA-019 ni acredita los 19 ACE.
