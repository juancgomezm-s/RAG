# D4-PUNTOS-20261219-v0.1 — propuesta nueva, no aprobada

**Alcance sustituido para el hito inmediato:** Juan pidió después un
[benchmark público determinista](../../../tests/Rag.PublicPoints.Benchmark/README.md),
sin módulo ni revisor de su empresa. Esta propuesta se conserva como antecedente
del alcance empresarial; sus números y aprobaciones no se aplican al benchmark
ni impiden ejecutarlo. La aprobación exacta de ese ensayo se congela por
separado antes del RAG, sin declarar aceptados los 19 ACE.

Preparada por el equipo de ingeniería el 19-dic-2026 para el módulo elegido
«puntos y último pedido». No procede del D4 histórico, no representa acuerdo
del experto/Juan y **no se aplica al ensayo sintético**. No autoriza ejecución,
datos reales, promoción o aceptación F2. Si el alcance no se admite, no se mide.

| Elemento | Propuesta revisable antes de medir |
| --- | --- |
| Alcance | Un trámite de puntos con saldo/origen/último pedido y sus límites. Anotar versión, fuentes, entradas, perfil efectivo, correcciones y exclusiones. No exigir ampliar ABL por conjetura. |
| Matching | Reutilizar `hypothesis-evaluation/1`. La referencia y el experto fijan unidad de regla, condiciones/excepciones equivalentes y variantes. Para valores de respuesta: identidad/corte/período exactos, enteros exactos y fecha UTC acordada; dato desconocido no equivale a cero. Soporte de cita se revisa separado de corrección semántica. |
| Desarrollo y confirmación | Proponer 20 casos anotados: 10 para desarrollo y 10 distintos para confirmación, con independencia revisada por el custodio. Si no representan el módulo o no cubren las dimensiones, corregir el diseño antes de ver resultados; no retirar casos después de un fallo. |
| Siete dimensiones | Rule, Condition, Effect, Exception, Scope, Validity, Evidence. Propuesta inicial para revisar: precisión ≥0,95, recall ≥0,90 y mínimo 10 adjudicables por dimensión. Evidence conserva su medida de sustento por afirmación, sin inventar recall de reglas. Si una dimensión no alcanza denominador, queda insuficiente; el experto debe resolverlo antes del ensayo, no rebajar el mínimo retrospectivamente. |
| Presupuesto humano | Proponer hasta 8 horas de preparación/adjudicación para este primer corte; revisar con el experto tras inventario y antes de ejecutar. No convertir ese tiempo en volumen prometido. |
| Ejecución | Fijar variante, intentos, tiempo/recursos y, sólo si se usa generación, modelo/huella/tokens antes del ensayo. Estos valores siguen pendientes porque aún no hay perfil/corpus admitidos; no se usan límites del demo HTTP como presupuesto F2. |
| Continuar | Sólo con D1–D4 acordados y preflight revisado. Resultado técnico verde no adjudica automáticamente los 19 ACE. |
| Corregir | Registrar discrepancia/regla/cita y nueva revisión del producto; conservar todos los resultados. Una variante ajustada requiere confirmación distinta y congelada. |
| Detener | Fuga de identidad/ACL/corte, referencia contaminada, entrada no autorizada o presupuesto agotado. Conservar fallo/Partial y dictamen; no repetir para conseguir aprobación. |

Los números son **una propuesta nueva explícita**, no métricas obtenidas,
umbrales existentes ni mínimos ya aprobados. Los valores definitivos se trasladan
por el equipo al [protocolo existente](../protocolo.template.json) únicamente tras
acuerdo. Sin referencia por dimensión no se calcula precisión/recall ni se elige
una reserva. Se conservan los denominadores de Failed/Cancelled/NoOutput y null
cuando el denominador es desconocido.

Pendientes de decisión: alcance/versionado representativo; experto, custodio y
revisor; independencia de confirmación; matching por dimensión; números/presupuesto
propuestos; perfil final de ejecución. Aprobación de Juan: **pendiente**.
Aprobación del custodio/revisor: **pendiente**. Fecha de aprobación: **sin fijar**.
