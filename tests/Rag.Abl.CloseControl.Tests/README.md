# Región CLOSE en el control ABL

```powershell
dotnet build tests/Rag.Abl.CloseControl.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.CloseControl.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/close-control-own
```

Usa sólo fuentes y estados propios. No requiere AVM, base, modelo o red.
Prueba delimitación, cuerpo conservado, flujo normal anterior/posterior,
ausencia de caída/dispatch al evento, transferencia que no captura el bucle
exterior, cierres incompletos, otros eventos/receptores, presupuesto y cancelación.
Pasa también por `RunControl`, mapa persistido, contexto y cita original exacta.
El cierre en este corte se limita a `ON CLOSE OF THIS-PROCEDURE DO: ... END.`;
registros anidados y otras formas siguen parciales, no se descarta su cuerpo
como si no tuviese efectos.

`abl-control/3` conserva la región como declaración con alcance propio,
activación/contexto/efectos desconocidos. No tiene aristas ejecutables desde el
flujo normal, ni una entrada deducida al cuerpo. Los enlaces internos son
candidatos textuales, nunca prueba de registro o ejecución. El cuerpo y sus
rangos siguen disponibles; no se trata de borrar el handler para completar el
análisis.

Un segundo argumento opcional con la carpeta del rojo previo verifica identidad
exacta del parser `/2`, lectura/validación del estado anterior incluidos mapas de
datos, y que sus controles no se ofrecen como vigentes ni se reescriben. Para
capturar ese rojo, ejecutar esta fixture en la base `814d0b9` con segundo argumento
`baseline`: guarda los borradores y el estado propio y falla en el control de la
región ausente. Ese modo sólo documenta la base; no es un criterio verde sobre
una versión que ya soporte eventos.

Los formatos históricos `/1` y `/2` permanecen legibles por su contrato; los
resultados nuevos llevan productor `/3`. La clave del replay ProDataSet incluye
la versión de control además de la estructural, para conservar el expediente
anterior y crear uno nuevo explícitamente, sin reinterpretarlo.

El contraste público reutiliza fuentes/referencia AVM congeladas fuera de Git.
No incorpora fuentes oficiales completas, base, logs ni respuesta esperada como
entrada. Edge usa el harness ProDataSet existente en loopback y muestra los
candidatos desconocidos si hay reporte; no exige artificialmente que sea nulo.
No prueba F2 general ni todos los caminos de OpenEdge. Conservar recibos y retirar
a Papelera sólo los estados/perfiles propios ya cerrados; nunca 5079.
