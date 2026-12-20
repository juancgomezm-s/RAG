# Admisión F2: ficha para revisar antes de medir

Para el alcance público que sustituyó al módulo corporativo, usar la
[minuta de preflight público](MINUTA_PREFLIGHT_PUBLICO.md) y el borrador separado.
Las propuestas y plantillas históricas siguientes no se convierten en acuerdos.

Módulo elegido por Juan: [expediente de puntos y último pedido](puntos/README.md),
con ensayo sintético reproducible y propuesta D4 nueva no aprobada. No cambia el estado de estas plantillas.

**Borrador sin aprobar; plantillas vacías.** El equipo prepara el expediente;
Juan confirma el módulo y la persona que conoce sus reglas. Esa persona y el
custodio/revisor acuerdan representatividad, independencia y D4. No se necesita
que Juan escriba JSON ni que proporcione credenciales. H6 sigue suspendido.

## D4: qué existe y qué falta

Esta ficha resume literalmente el estado de los documentos locales originales:
`F2_PREPARACION_ADMISION_SIN_RESERVA_20261120.md:12` remite a «la propuesta D4 ya
presentada», marcada «no aprobada»; **no contiene su tabla numérica**.
`F2_PLANTILLA_REFERENCIA_INDEPENDIENTE.md:19-25` deja matching, métricas, umbrales,
presupuesto y paradas pendientes. `F2_PREPARACION_CORPUS_TAS_20261118.md:59`
prohíbe inventar un umbral para completar el expediente. No se recuperó en esos
documentos la ficha numérica anterior: transcribirla queda pendiente de localizar
su acta/mensaje exacto. **Vacío aquí no significa que nunca se propusiera un valor.**
El [único pase acotado de recuperación](BUSQUEDA_D4.md) no recuperó esa tabla.
No se exige seguir buscándola: el revisor puede proponer explícitamente un **nuevo
D4**, identificado como nuevo, completar esta ficha y obtener acuerdo de Juan y
custodio/revisor **antes** del ensayo. No es reconstrucción ni aprobación del anterior.
No se reemplazan propuestas previas ni se convierten límites del software en D4.
El antecedente de coordinación sí identifica **2.000 como techo técnico, no
volumen prometido**: 24 h / 2.000 serían unos 43 s por caso. Es un cálculo
ilustrativo, no un presupuesto aprobado ni un volumen operativo; ese volumen
y la ficha numérica previa siguen sin acreditar en las fuentes recuperadas.

| Elemento revisable | Ya establecido / propuesto | Decisión o valor todavía sin acreditar |
| --- | --- | --- |
| Correspondencia | Contrato `hypothesis-evaluation/1`; una referencia por coincidencia y dimensión, duplicados separados, cita de soporte obligatoria | Matching semántico: granularidad, equivalencia de condiciones/excepciones, variantes válidas y exclusiones, acordados antes del ensayo |
| Dimensiones | Rule, Condition, Effect, Exception, Scope, Validity, Evidence | Denominador de referencia por dimensión; Evidence mide sustento por afirmación, sin recall de reglas |
| Precisión / recuperación | Fórmulas existentes, sin modificarlas | MinimumPrecision / MinimumRecall por dimensión; original verificable o nueva propuesta D4 explícita |
| Mínimo adjudicable | Campo MinimumAdjudicated existente | Valor por dimensión; no reducirlo después por pocos casos o fallos |
| Volumen / presupuesto | Se fija antes; no promete procesar un techo técnico | Corte representativo revisable, estimación de revisión, tiempo/recursos, intentos, paradas y responsables; sin cifra nueva |
| Continuar / corregir / detener | Decisión de Juan basada en evidencia y revisión | Regla previa y autoridad para cada salida; sin convertir TargetsMet en aceptación F2 |
| Variante generativa | Debe quedar identificada si se usa | Modelo/huella, instrucciones, tokens y recursos; pendiente, no activar ni deducir del laboratorio |

El contrato calcula precisión como `CorrectSupported / (CorrectSupported + Incorrect + InsufficientEvidence)`;
recall como `coincidencias únicas / positivos de referencia`.
Abstained, NotAdjudicable, Pending y duplicados se informan por separado; no quitan
positivos del recall. Failed/Cancelled/NoOutput se conservan como resultados de
variante, nunca como una muestra menor. Denominador desconocido → null, no cero.
Sustento de cita no equivale a fidelidad semántica ni a cobertura.

Dictamen por ACE: **cumple / no cumple / insuficiente**, con fundamento y evidencia.
Sin D4 aprobado no se mide reserva ni se decide promoción. Una fuga, cruce de
sesiones o cambio no autorizado exige pausar y registrar incidencia; su tratamiento
y la repetición deben estar en el protocolo acordado, sin reescribir resultados.

## Preparación local que hace el equipo

1. Copiar estas plantillas a una carpeta protegida **fuera de Git y del índice**.
   Separar entradas visibles del RAG y referencia custodiada; no publicar la carpeta
   completada. Los campos vacíos/null son desconocidos, no declaraciones positivas.
2. Completar [hoja de perfil](perfil-hoja.template.json): versión/build/hash del
   ejecutable, encoding interno/stream, case/collation, PROPATH **ordenado**, defines,
   catálogo estructural y sus hashes; bases/alias lógicos sólo si están acreditados.
   Relacionar cada valor con evidencia y fecha del entorno de ese corpus. No copiar
   `.pf`/`.ini`, variables de entorno completas, cadenas de conexión o rutas sensibles
   al informe. No ejecutar accesos/scripts de negocio para obtenerlos.
3. Usar el inventario de Snapshot ya producido por `scan` en estado de ensayo:
   sourceId, SnapshotId, Profile.Fingerprint, generación y Entries con path relativo,
   bytes, SHA-256, estado y motivo. Conservar includes/exclusiones y exposiciones
   previas. Revisar la correspondencia física local sin renombrar raíces a ciegas.
   No crear otro inventariador ni analizar la reserva para preparar esta ficha.
4. El custodio completa la [hoja de referencia](referencia-custodio.template.csv)
   **antes de ver resultados del RAG**: regla esperada, condición, efecto, excepción,
   ámbito/vigencia, cita original por versión/perfil, variantes válidas, omisiones,
   ambigüedad y abstención. DES-014: concepto no dado en el prompt y por qué es nuevo.
   Referencia por caso mediante lectura experta o control independiente autorizado;
   XREF de compilación y valores AVM observados son evidencias distintas. Congelar
   archivo/fecha/hash real; discrepancias después se versionan, no sobrescriben.
5. Fijar D4 y [protocolo existente](protocolo.template.json), variante/producto y
   corpus antes de generar. Separar ajuste y confirmación: muestra distinta y
   variante final congelada, sin reutilizar la variante de referencia ajustada.
   Si cambia la variante del producto, preparar una nueva campaña: el contrato
   exige variantes iguales entre las muestras de cada campaña. No cambiarlas tras
   ver HeldOut. El custodio comprueba contaminación, includes compartidos y exposición.

## Checklist seco y preflight existente

- [ ] Autorización y módulo representativo; límites/exclusiones y todos los 19 ACE
  cotejados con la [matriz](../F2_ESTADO_19_ACE.md), no sólo casos favorables.
- [ ] Perfil efectivo vinculado, inventario estable/completo y hashes verificables;
  faltantes/conflictos explícitos. Archivo `.df` no equivale por sí solo a BD efectiva.
- [ ] Custodia/referencia independiente separada y congelada; desarrollo y confirmación
  distintos. Ausencia de bytes compartidos no prueba independencia.
- [ ] D4 original verificado o nuevo D4 explícito, aprobado antes de salidas; mínimos,
  matching, presupuesto, paradas, versiones y repetición completos.
- [ ] Estado de ensayo existente y campaña/protocolos vigentes; ninguna plantilla
  vacía se presenta como expediente admitido. Sin medición ni ejecución ABL en seco.

Reutilizar **`evaluation f2 preflight` / `f2-admission/2`**, sin nuevo arnés:

```powershell
# Rutas locales del expediente, nunca estado vivo; completar antes de ejecutar.
dotnet '<Rag.Cli.dll compilado>' snapshot --state '<estado de ensayo existente>' --id '<snapshot real>'
dotnet '<Rag.Cli.dll compilado>' evaluation f2 preflight --state '<estado de ensayo existente>' --spec '<admision completada.json>'
```

El equipo completa [admision.template.json](admision.template.json) con IDs/hashes
reales ya registrados. `OpenEdgeVersion` debe coincidir literalmente con el perfil;
build completo se conserva además en la hoja. El comando no abre la referencia,
no ejecuta ABL y no mide: revisa vigencia, perfil, compromiso previo, coincidencias
de bytes, incidencias y declaraciones. Usar una ruta de estado que ya exista para
no inicializar accidentalmente otra. Guardar salida y hash del estado antes/después.
`MissingOrUnverified` → resolver o dejar pendiente; `PrerequisitesDeclaredForHumanReview`
→ revisión humana, **no autorización ni aceptación**. Siempre comprobar ReadOnly=true,
ReservedReferenceRead=false, AuthorizesExecution=false y AcceptsF2=false.

Faltan sólo decisiones de alcance/representatividad, responsables de custodia/revisión
y D4; el equipo prepara la captura, manifiestos, JSON y ejecución. No se exige TAS
ni se usa Sports2000 conocido como confirmación empresarial. No hay aprobaciones
implícitas ni respuestas reservadas en estas plantillas.

Los JSON usan **camelCase** como exige Wire; la plantilla histórica local de
admisión usaba PascalCase y fue rechazada en la prueba real de deserialización.
Se corrigieron estas copias reutilizables, sin alterar el parser ni datos históricos.
