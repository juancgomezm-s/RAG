# F2: objeto de la pregunta y pendientes de los 19 ACE

## Defecto comprobado y frontera nueva

En `f77d025`, el CLI real devolvió Partial con la suma del total en las dos rutas:

- `How is tax calculated on the Order Total?` → cuatro citas de OrderTotal.
- `¿Cómo se calcula el impuesto sobre el importe de la compra?` → cinco citas
  de la relación etiquetada. El paquete estaba congelado antes de preguntar.

No es evidencia de una regla fiscal. Los selectores anteriores comprobaban
coaparición de un verbo de cálculo y palabras del concepto, sin fijar qué era el
objeto de la pregunta. La corrección compartida exige **el objeto completo**:
`How is [concepto] calculated?`, `What comprises [concepto]?`, `¿Cómo se calcula
[concepto]?`, `¿De dónde se obtiene [concepto]?`, `¿Qué se acumula en [concepto]?`
y las formas acotadas implementadas en `RelationQuestionIntent`.

Normaliza puntuación, acentos y artículos; conserva el orden. Sólo admite los
aclaradores de campo ya respaldados (`y qué campo se acumula` / `and which field
is accumulated`). Otras cláusulas no se borran para forzar una coincidencia.
Un total mencionado como base de impuesto, envío, descuento u otra operación no
se entrega como si respondiera esa otra regla. Formas no reconocidas se abstienen;
no es un parser lingüístico general.

No hay blacklist de impuesto/tax/envío. Si una etiqueta fuente verificada nombra
`importe del impuesto` o `Tax Total` y la pregunta pide su derivación, conserva la
relación propuesta con sus citas. Se mantienen Unknown/Conflict, revisión, alcance,
ACL y revocación. No cambia ingesta, candidatos congelados ni resultados históricos;
modifica la admisión de una pregunta nueva. No hay otro panel ni generación añadida.

El arnés `relation-intent NEW_OUTPUT MEANING_REPLAY OBSERVED_REPLAY PACKET`
consulta los métodos reales de Workspace con sus fuentes/capturas, sin espejo del
predicado. Los probes rojo/verde invocan el CLI real con iguales preguntas y
paquetes. Edge prueba pregunta secundaria → sin citas → recuperación del positivo
en ambos paneles existentes. Fixtures conocidos, no reserva ciega.

## Matriz compacta: construcción frente a validación

Fuente normativa: filas F2 de `requisitos_detallados/PRUEBAS_ACEPTACION.csv`, SHA-256
`3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44`;
cotejada con [la matriz y sus evidencias](F2_ESTADO_19_ACE.md). No se modificó el
CSV, su escenario exigido, umbrales ni el dictamen pendiente. **V** significa que
no hay una brecha nueva de código demostrada en el subalcance existente, no que
el ACE esté aprobado. Una validación puede descubrir otra brecha. **C+V** indica
construcción parcial conocida y aceptación pendiente.

| ACE | Tipo | Construcción abierta / estado del código | Validación que sigue faltando |
| --- | --- | --- | --- |
| DES-003 | V | Entradas y componentes desconectados ya inventariados; sin bloqueo nuevo reproducido. | Caso independiente sin llamadores, decisión de analizar/pendiente/excluir con evidencia. |
| DES-005 | C+V | Extractores deterministas con subconjuntos explícitos; ampliar sólo las formas/perfiles que un caso independiente requiera. | Muestra anotada de aciertos/omisiones y errores por unidad/perfil. |
| DES-006 | C+V | Flujo de valores/configuración distribuido no generalizado; retornos nominales y observaciones acotadas existen. | Cadena llamador/callado/configuración contrastada, con eslabones no resueltos visibles. |
| DES-007 | C+V | Guardas/eventos parciales no prueban efectos generales de error, retry, transacción o rollback. | Referencia oculta con ramas/errores y efecto confirmado frente a rollback/pendiente. |
| DES-008 | C+V | Mapeo de includes/defines contrastado en perfiles acotados; macros/expansiones generales siguen limitadas. | Regla desde include con original/expansión correctos y negativo de otro perfil. |
| DES-009 | V | Persistencia, intentos, presupuestos, reinicio/cancelación y productor obsoleto tienen controles. | Ensayo independiente de tareas/huecos y vigencia al reiniciar/cancelar en el alcance aceptado. |
| DES-010 | C+V | Dependencias de código/datos existentes; investigación de configuración/consumidores externos no es general. | Condicionante fuera del módulo: seguirlo o dejar frontera documentada, sin omitirlo. |
| DES-011 | V | Límites y pendientes existen; no hay fallo nuevo de profundidad/prioridad reproducido aquí. | Excepción multinivel independiente para comprobar seguimiento/prioridad o pendiente con causa. |
| DES-012 | C+V | Punto fijo de contextos de asignación con guarda, no propagación semántica general de ABL. | Ciclo con hecho nuevo y límite explícito contra referencia distinta del fixture usado para ajustar. |
| DES-013 | V | Se registran RUN VALUE, handles y DYNAMIC-FUNCTION; destinos desconocidos no se convierten en archivos. | Caso resoluble y no resoluble, con expresión/origen/candidatos y evidencia siguiente. No exigir resolver todo como sustituto del criterio. |
| DES-014 | C+V | Alias literal/LABEL y relación propuestos; frontera de objeto corregida. Falta significado no declarado y desambiguación general. | Concepto nuevo no dado al prompt en reserva, con evidencia, conflictos y revisión. |
| DES-017 | V | Partial/Blocked/Cancelled y resto conocido se conservan; sin porcentaje global con denominador desconocido. | Detención independiente por recursos/dependencia con huecos, motivo y trabajo restante. |
| SEG-027 | V | Exploración como texto, observación sólo por launcher/entorno autorizado; sin ejecución automática nueva. | Contrastar necesidad de observación → tarea bloqueada con entorno/autorización, además de ausencia de ejecución. |
| EVA-013 | V | Sellado/manifest y segregación de referencias existen; desarrollo conocido no es PoC reservado. | Ejecutar módulo público representativo con versiones fijadas, sin lista esperada en prompt/corpus. |
| EVA-014 | V | Referencias/adjudicaciones versionadas tienen contrato; no se inventa custodia independiente. | Referencia independiente y desacuerdos antes/después de adjudicar, sin reescribir salida congelada. |
| EVA-015 | V | Motor de métricas por dimensión con Unknown/null y denominadores separados. | Matching y adjudicación sobre muestra verificada, conteos brutos y omisiones; no porcentajes de todas las reglas. |
| EVA-016 | V | Inventario/detección/resolución/flujo disponen de evidencias y conteos separados. | Omisiones anotadas y unidades fallidas por perfil, sin mezclar denominadores. |
| EVA-018 | V | Contrato/preflight deja pendientes criterios no configurados; no se cambian valores retrospectivos. | Registro previo aceptado de matching, mínimos, umbrales, presupuesto y continuar/corregir/detener. |
| EVA-019 | V | Variantes/intentonas conservadas; no hay reserva admitida por este corte. | Otro corpus público ajeno al ajuste, revisión objetivo y fuente+resultado independiente verificado en ejecución, sellados antes del RAG; registrar variación/todos los intentos. |

No se adjudica completo ninguno de los 19 ACE con los fixtures de este parche.
La decisión previa de Juan permite benchmark público; no se vuelve a pedir un
módulo o revisor corporativo. `_convert.p` inspeccionado no es ciego, y un SHA de
`_export.p` sin perfil/resultado ejecutado no constituye referencia de aceptación.

## Próximo corte de mayor impacto para Consulta

Actualización posterior: el [primer adaptador de relaciones en Consulta](F2_RELACIONES_EN_CONSULTA.md)
ya cubre el subconjunto LABEL congelado con evidencia tipada e historial
revalidado. Las observaciones siguientes describen la frontera anterior de
`f55ca20`; no constituyen un pendiente íntegro tras ese adaptador. Los contratos
runtime sin etiqueta, significado no declarado y reserva permanecen separados.

La entrada estándar sigue `QuerySessionEndpoints` → `LocalWorkbench.ProductSearchAsync`
→ documentos/recorridos (y flujos de negocio específicos separados). No invoca
`SourceMeaning` ni `RetrieveObservedHypothesis`. Encontrar una relación en Código
no demuestra que Consulta ya responda una pregunta de negocio con ella.

El siguiente corte útil es un **adaptador de lectura de expedientes congelados en
el turno de Consulta existente**, sin nueva pantalla: contexto de fuente/corte
autorizado, selección de objeto conservadora, explicación breve de la relación
con citas de código y estado propuesto/observado claramente separado de una regla
aprobada o saldo real. Requiere evidencia tipada de código en el turno e historial,
con permiso `code:fuente`, perfil/snapshot/generación y revocación al reabrir; un
permiso documental no debe conceder acceso al código. No convertir preguntas
documentales en transaccionales ni enviar nombres/datos a un proveedor arbitrario.

Se puede adelantar con los LABEL propios y el expediente público ya admitido:
positivo, regla secundaria no respaldada, ambigüedad, ausencia, cambio de versión,
revocación del turno guardado y regresión PDF/Puntos. No necesita muestra
corporativa ni generador para la primera proyección fiel. Significado comercial
no declarado, ejecución operacional y aceptación de descubrimiento/reserva se
mantienen como problemas separados; no se solventan pegando una explicación del
proveedor u oráculo al índice.
