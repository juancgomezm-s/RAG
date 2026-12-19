# Delimitación conservadora de CLOSE — estructura /11

Sólo `ON CLOSE OF THIS-PROCEDURE DO:` y cierre `END.`. La sintaxis delimitada
puede quedar completa; activación, orden, ámbito efectivo y efectos siguen
desconocidos. El cuerpo conserva referencias/llamadas y una cita de rango
original, sin atribuirse al flujo normal de main o de la rutina envolvente.
Otros eventos/receptores, cierres incorrectos o incompletos siguen parciales.
No implementa callbacks ProDataSet, despacho por handle ni reglas de negocio.

```powershell
dotnet build tests/Rag.Abl.CloseScope.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.CloseScope.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/close-own
```

Directorio nuevo; fixtures propias de análisis, no ejecución ABL. Casos simples,
anidamiento en rutina/IF, dos eventos, minúsculas, reapertura del ámbito exterior,
cierre incompleto/equivocado y receptor/evento no soportados. La cita del cuerpo
se persiste y se lee por la ruta de evidencia original. No hay modelo ni BD.

Para cotejar el contrato anterior, antes del cambio se capturó con
`... <salida-roja> baseline` la salida /10, cuyo primer control falla en la base.
Luego `... <salida-verde> <salida-roja>` compara byte a byte esa salida histórica
con `Analyze(adapterVersion: LikeFieldsVersion)`. Un tercer argumento opcional
acepta un sobre de estado /10 de prueba autorizado: comprueba su hash/validación,
no mutación y que sus extracciones sólo se ofrecen como históricas, nunca /11.
Su pequeña copia de lectura se retira con el resto de estados QA al terminar.
No usar una biblioteca real como argumento.

Las tareas nuevas son `abl.structure.v11` y `abl.structure-map.v11`. Los
productores y formatos /10 siguen reconocidos; no se reinterpretan ni migran
resultados existentes. Las puertas de versiones de tipos/linaje conservan el
soporte anterior /10 además del nuevo /11. La proyección virtual existente no
activa este cambio sin su propio contrato.

Resultado del corte: 36 controles dirigidos con histórico, 9 de ámbito ELSE FOR,
28 de herencia de campos y 51 de FIELD LIKE; suites separadas. El reanálisis
del caso público pasó de 4/5 a 5/5 estructuras completas y de 0 a 1 etapas. Sigue
Partial por include opaco: `.I` aparece Missing frente al archivo `.i` de la
captura; no se cambió esa captura para pasar. [Detalle](../../docs/F2_PRODATASET_PUBLICO.md).
