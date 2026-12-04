# RUN observado con Sports2000: contrato de laboratorio

`--code-runtime-observations` acepta explícitamente `abl-laboratory-runs/1`.
Es una lectura de un expediente local configurado por el operador. No importa
desde una URL, no ejecuta ABL y no registra una fuente empresarial. Los contratos
anteriores `abl-runtime-observations/1`, `/2` y `abl-captured-evidence/1` conservan
su requisito de sesiones sin BD. El manifiesto nativo de laboratorio no se
admite por sí solo.

## Expediente

La carpeta contiene un paquete con `version`, `nativeManifest`, `receipt`,
`hashes` y `sessions`. Los tres localizadores son pares `file`/`sha256`.
El manifiesto nativo debe estar en esa misma carpeta y usar
`abl-runtime-laboratory/1`; conserva revisión, generación, perfil, fuentes,
PROPATH nativo y sesiones del modelo existente. `synthetic=true` identifica los
programas construidos, no una base simulada.

Se valida el recibo `sports-examples-lab/1` del generador público, build AVM
11.7.0.1388 fijado por SHA-256, procesos cerrados con salida cero y argumentos
exactos de `lines`/`empty` en `-RO -1`. La raíz declarada sólo comprueba el
contexto: **no se abre la base ni se atribuye su identidad por el nombre de un
log**. El recibo registra el PROPATH configurado; los marcadores fijan el efectivo
(OpenEdge puede añadir bibliotecas de su instalación). El efectivo debe conservar
las entradas configuradas en orden, sus tres primeras entradas exactas y las
adicionales dentro de la instalación declarada; su prefijo debe coincidir con el
perfil del inventario. Ambas sesiones deben declarar el mismo efectivo. El
inventario de huellas original fija todas las fuentes, trazas,
marcadores y anclas consumidos; la revisión exige además las mismas fuentes y
bytes actuales. El paquete fija también las huellas del recibo e inventario.

Cada sesión fija `id`, `threadId`, `executionId` (SHA-256 de la primera línea de
traza) y `anchors`. PID procede del manifiesto y debe corresponder al proceso
del recibo. Toda línea de traza debe conservar PID/hilo y un inicio reconocible;
los marcadores deben conservar versión, PROPATH, una BD al inicio/final y
finalización. Se rechazan capturas cruzadas, huellas modificadas, recibos de otra
ejecución, claves JSON duplicadas, rutas externas/enlaces y selección de otra
generación/perfil. No se cambia un marcador para hacer pasar el contrato sin BD.

Las anclas llevan `caller`, `nativeLine`, `originalLine`, `debugListing` y
`preprocess` (estos últimos `file`/`sha256`). Este primer corte acredita RUN
externo del bloque principal de la entrada: exige texto literal único del RUN
en fuente y PREPROCESS y coincidencia exacta con la línea numerada del
DEBUG-LIST. No resuelve correspondencias generales de macros, homónimos o
líneas repetidas. Si faltan anclas, se admiten los destinos/retornos observados
con estado parcial, sin botón de cita original. Un ancla contradictoria rechaza
el expediente. Nunca se usa la línea expandida como si fuera original.

## Presentación y permisos

En **Código → revisión → Linaje → Ver ejecuciones observadas**, el lector
selecciona una sesión y pulsa **Mostrar sesión**. Se muestran llamador, destino,
retorno corroborado, líneas expandidas/originales diferenciadas y huellas/rangos
de prueba. La cita original usa el visor existente y la misma revisión/perfil.
El catálogo no fusiona llamadas de varias sesiones. El árbol sólo anida cuando
el contexto nativo lo acredita; no deduce parentesco por orden de líneas.

El acceso pasa por los permisos de la fuente y su estado vigente, también al
abrir la cita directa. Retirar una fuente o revocar acceso impide nuevas lecturas.
La API no publica logs crudos, parámetros, filas ni rutas físicas del laboratorio;
el recibo aparece sólo por huella. Proteja paquete, recibos y fuentes frente a
escritura ajena mediante los controles del despliegue. Las huellas verifican
integridad respecto de lo fijado por el operador: **no son una firma del
custodio ni prueba de que una declaración falsa sea auténtica**.

Límites: generador y build concretos, dos selectores, programas construidos,
un hilo por captura y presupuestos acotados (8 sesiones, 64 fuentes, 128 KiB por
traza, 64 KiB por fuente/JSON, 1.000 líneas de traza, 64 anclas por sesión).
La posibilidad estática permanece separada, incluso si sigue `Unknown`.
No se infieren escritura, lecturas físicas, ausencia global, negocio real,
TAS/PASOE ni aceptación F2. QryInfo conserva su contrato y contadores separados.

La [prueba reproducible](../tests/Rag.Laboratory.Run.Tests/README.md) prepara el
paquete desde los originales sin nuevas ejecuciones AVM. Las capturas nativas y
recibos con rutas locales permanecen fuera del repositorio público.
