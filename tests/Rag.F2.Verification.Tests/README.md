# Verificación reproducible de F2

Controles propios de desarrollo sobre las API reales de Core. No son corpus
reservado, referencia empresarial independiente ni aceptación de los 19 ACE.
No ejecutan ABL, inferencia, red ni una base de datos.

Para el [ensayo seco de admisión pública](../../docs/f2-admision/MINUTA_PREFLIGHT_PUBLICO.md),
añadir `--admission-only` tras la salida nueva. Ejercita el mismo comando CLI, sin
medir candidatos ni registrar runs: actas/umbrales vacíos, exposición conocida,
SHA sin referencia nativa declarada y cruces de corpus/perfil/versión. Todas las
declaraciones positivas de ese control son ficticias; no son aprobaciones o AVM.

```powershell
dotnet build tests/Rag.F2.Verification.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.F2.Verification.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/f2-verification-new
```

La salida debe ser nueva. `checks.json` conserva cada comprobación y su resultado;
`scope.json` identifica el alcance. Cada variante guarda el expediente **antes
de cualquier consulta funcional**. A/B cambia sólo el nombre del helper; B/C
cambia sólo el predicado. El escritor sin camino desde la entrada permanece
inventariado, pero no se atribuye a ella. Se comprueban guarda/cita original,
repetición, reinicio, perfil obsoleto, productor de revisión anterior, cancelación,
presupuesto y vacío local. `RETURN` es una acción candidata válida: una entrada
vacía usa sólo un comentario.

Los controles de evaluación usan las siete dimensiones y los cálculos del
producto. Los cinco positivos son **sólo un denominador sintético de prueba**;
no establecen mínimos o umbrales para F2. Failed/Cancelled/NoOutput conservan el
protocolo y sus denominadores. Sustento insuficiente, abstención, adjudicación
pendiente y cobertura no son intercambiables; sin denominador la fracción queda
null, y sin criterios el estado no pasa a TargetsMet. No se autentica al revisor.

También reutiliza la CLI real `evaluation f2 preflight` sobre una campaña
**completamente sintética**. La plantilla vacía no declara perfil, custodio o
aprobación; el comando devuelve PrerequisitesIncomplete ante umbrales sin fijar,
visibilidad conocida, solapamiento y declaraciones ausentes. Verifica hash del
estado antes/después y que no lee referencia, ejecuta ABL ni acepta F2. No es
otro preflight: ejercita el existente. Ejecutar desde la raíz del repositorio
para localizar las plantillas de [admisión](../../docs/f2-admision/README.md).

## Contraste nativo separado

Sólo en un laboratorio Windows autorizado con OpenEdge 11.7.0.1388 y Sports2000
instalados, después de revisar los launchers y fijar el alcance:

```powershell
./tests/Rag.Abl.TableReturn.Tests/Invoke-Native.ps1 -InstallationRoot '<instalación autorizada>' -OutputDirectory '<salida absoluta nueva>'
dotnet build tests/Rag.Abl.TableReturn.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.TableReturn.Tests/Release/net10.0/Rag.IntegrationTests.dll '<Core nuevo>' '<raíz de native-root.txt>' --bridge
```

El launcher verifica el SHA del AVM, copia la base a Temp y usa `-RO -1`, fuente
ASCII, cpinternal/cpstream ISO8859-1, collation/case Basic, sin defines y PROPATH
propio registrado. Captura esquema, PREPROCESS, XREF y DEBUG-LIST. La consulta
AVM de referencia no llama al procedimiento ni comparte su include; se congela
antes del caller y del RAG. Compara campos por nombre y peso calculado, con
pedido presente y ausente. No confundir compilación, ejecución y candidatos.

Para las dos ramas RUN y QryInfo, usar el launcher de
[Sports2000](../Rag.Sports2000.ReadOnly.Pilot/README.md) y las regresiones
[RUN observado](../Rag.Laboratory.Run.Tests/README.md) e
[includes](../Rag.Include.Run.Tests/README.md). Su referencia también es
independiente del parser; se fija antes de consultar el RAG. Son muestras conocidas.

El recorrido Edge del retorno se reproduce con:

```powershell
dotnet build tests/Rag.Abl.BufferCopy.Fields.WebTests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll prepare-table-bridge '<Core nuevo>/original'
dotnet artifacts/bin/Rag.Abl.BufferCopy.Fields.WebTests/Release/net10.0/Rag.IntegrationTests.dll edge '<Core nuevo>/original-browser'
```

Edge instalado, perfil propio, Web real en puerto loopback libre, credenciales
de prueba revocadas al terminar y comprobante de cierre. No usa el perfil personal
ni 5079. Las salidas nativas, estados, capturas y corpus permanecen fuera de Git.
Ver [matriz de aceptación y límites](../../docs/F2_ESTADO_19_ACE.md).
