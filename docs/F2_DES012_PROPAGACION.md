# DES-012 técnico: contextos potenciales por cambios de hechos

`AblExploreWalker.Advance` conserva su contrato: visita de inventario, `AlreadyVisited` y frontera de grafo. Una frontera vacía **no** certifica convergencia semántica. Este corte añade un dominio separado y acotado al análisis explícito `Workspace.AnalyzeRuleIngestion`, antes de preguntar, sin cambiar Scan ni generar análisis al abrir la Web.

## Contrato soportado

`rule-candidate-ingestion/2` conserva el reporte de candidatos `/5` y añade `effectPropagation` (`rule-guarded-effects/1`) con snapshot, perfil, generación, recorrido, id del reporte, presupuestos, sello y comprobantes. La identidad del expediente incluye ambos presupuestos; una ejecución con otros límites no reutiliza el éxito anterior. Los expedientes `/1` siguen inmutables y legibles; no reciben hechos ni reinterpretaciones retrospectivas. Lectores antiguos que no admiten `/2` deben rechazarlo, no asumir compatibilidad hacia delante.

La clase soportada es **contexto potencial de una asignación nominal de campo con guarda textual**, no valores/reaching definitions ni reglas de negocio confirmadas:

- Semillas tomadas del extractor existente: `Assign`, `WriteField`, vínculo nominal inequívoco a un campo del catálogo, guarda y citas originales. No se recibe un nombre de regla ni un efecto propuesto por el usuario.
- Perfil con versión, codificación, PROPATH y defines declarados; este corte exige exactamente un catálogo cuya huella de fuente coincida con `SchemaVersion`. No resuelve catálogos múltiples, alias o equivalencias que ese catálogo no acredite.
- Transferencia sólo por aristas literales `CallCandidate` ya inventariadas y con origen citable. No fabrica destinos; includes, llamadas dinámicas o fronteras léxicas desconocidas no se propagan como llamadas confirmadas y dejan Partial.
- Un efecto local sólo puede entrar en una llamada textualmente posterior a su asignación. Un hecho ya recibido en la entrada de una unidad puede viajar por sus llamadas candidatas. Se conservan guarda, acción, catálogo y camino de llamadas como evidencia.
- Esa relación es una **posibilidad estructural**. No prueba que un procedimiento retorne, que C llegue a ejecutarse, que dos módulos compartan el mismo buffer, que la guarda sea verdadera ni que el valor escrito sobreviva. El candidato local de C conserva su estado; no se transforma el efecto de B en una escritura de C.

Las clases no cubiertas permanecen Unknown en los candidatos existentes. `ConvergedInScope` significa cierre únicamente de este dominio finito; no equivale a convergencia semántica general de ABL, ausencia global de reglas, cobertura empresarial ni aceptación de DES-012/los 19 ACE.

## Propagación y procedencia

Se procesa una cola de unidades del inventario alcanzado. Cada nueva pareja `(unidad, hecho)` admitida cambia su contexto de entrada y vuelve a encolar esa unidad, aunque el walker ya la haya visitado. Repetir una pareja no vuelve a programarla. El dominio crece monótonamente y es finito: como máximo unidades × semillas, además de los límites explícitos.

Cada llegada conserva su hecho de origen, arista y llegada anterior. Los padres se admiten antes que sus hijos, por lo que el comprobante es finito aunque el grafo tenga ciclos. No se deduce parentesco por el orden de un log. Un test con otro orden de trabajo compara el mismo conjunto abstracto, no pretende que todos los caminos posibles se hayan enumerado. Se conserva un comprobante por pareja, no todas sus rutas.

Las citas llevan archivo, huella de fuente, rango de bytes, hash de rango y texto verificado. Se releen originales acotados y se revalida la activación antes del sello. Al cargar el estado se vuelve a calcular el dominio y se comprueba sello, presupuestos y procedencia. Un perfil obsoleto no se consume como actual. No se invoca un modelo ni AVM en este análisis.

## Presupuestos y parada

| Límite | Predeterminado y máximo |
| --- | ---: |
| Pasos de cola | 10.000 |
| Transferencias examinadas | 50.000 |
| Hechos semilla | 1.000 |
| Parejas de llegada | 10.000 |
| Citas distintas | 10.000 |

Se mantienen las protecciones de lectura de originales: unidad hasta 4 MiB, total de unidades hasta 64 MiB y rangos admitidos por el extractor. Agotar un límite conserva Partial, motivos y resultados parciales; no convierte el inventario completo en éxito semántico ni un resultado vacío en ausencia global. Cancelar el productor conserva Cancelled. No se promete reanudar ese expediente como una variante nueva; el ganador sellado es inmutable.

## Recorrido de lectura

Código → revisión vigente → Esquemas → seleccionar mapa posterior → Explorar usos del mapa posterior → Expedientes de candidatos de ingesta → Abrir expediente. La Web continúa sólo lectura: muestra el expediente ya sellado, estado, pasos/reprocesamientos, contextos por unidad y citas originales. No genera al abrir ni habilita nueva escritura.

La presentación se limita a 50 unidades, 50 llegadas por unidad, 100 contextos y 200 citas en total; marca esos límites sin alterar el expediente. Un camino visual se limita a 64 saltos y señala truncamiento. La autorización actual de la fuente protege expediente y enlaces de citas; cambiar perfil/generación o retirar acceso no habilita evidencias históricas por otro enlace.

## Control reproducible y frontera

[Arnés propio](../tests/Rag.RulePropagation.Tests/README.md): A llama B y C; B contiene una asignación con guarda y llama A. El inventario puede terminar sin revisitar; el dominio nuevo necesita B → A → C para cambiar el contexto de C. El control de una sola visita falla. El negativo mantiene la misma topología normalizada de unidades, llamadas y usos de datos, pero mueve la asignación de B fuera de la guarda y después de la llamada: no existe ese hecho de asignación guardada antecedente y no aparece su contexto en C. Los IDs cambian legítimamente con el snapshot; no se falsifican para simular igualdad de revisión.

El oráculo es la fuente sintética propia y un control explícito de una visita. No se ejecutó ese ciclo ABL ni se afirma un valor observado, un comportamiento de Sports2000 o una referencia empresarial independiente. Permanecen pendientes corpus representativo, perfil efectivo y referencia/custodia/protocolo acordados. La matriz [F2/19 ACE](F2_ESTADO_19_ACE.md) conserva su dictamen de aceptación separado.

Resultado del corte: 24/24 controles Core propios, 13/13 desde Edge y 62/62 de regresión de ingesta/evaluación/admisión. El caso positivo termina en 6 pasos, 4 transferencias examinadas y 3 reprocesamientos; conserva dos semillas y tres llegadas, una de B en C. Son suites de ingeniería separadas, no reglas de negocio adjudicadas ni una medición empresarial de precisión/recuperación.
