# Antes de medir F2 público: minuta de decisiones

2026-12-20. **Ensayo seco sintético, no aprobación, reserva admitida ni medición.**
Continúa el [borrador del corpus distinto](PUBLICO_DISTINTO_BORRADOR.md). No se
leyó `_export.p`, ni se descargó el donante, abrió una referencia o ejecutó AVM.
No se necesita un módulo ni un revisor de una empresa.

## Lo que ya se puede fijar sin inventar criterios

| Fijado por contrato/plan existente | Decisión explícita aún pendiente |
| --- | --- |
| CSV original de 19 ACE, SHA-256 `3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44`; no se modificó. | Admisibilidad y cobertura del recorte público, con exclusiones por criterio, no aprobación global por un caso. |
| `hypothesis-evaluation/1` y sus siete dimensiones; fórmulas, nulos, duplicados y resultados fallidos existentes. | Granularidad/equivalencia del matching, denominadores, mínimos y umbrales por dimensión. Se conservan **null** hasta acordarlos. |
| Separación de ajuste y confirmación, versiones fijadas y todos los intentos; referencia fuera del índice/prompt. | Custodio, operador y revisor, exposición previa y acta de separación para esa campaña. Sports2000 ya ajustado queda desarrollo conocido. |
| Perfil/PROPATH/defines/encoding/esquema y citas se vinculan al snapshot efectivo; PREPROCESS/XREF no son ejecución. | Referencia AVM independiente del corpus admitido, entradas/caminos y recibo verificables por el custodio antes del resultado RAG. |
| EVA-018 exige registro previo firmado/aceptado; sin criterio queda pendiente la decisión de promoción. | Acta de matching, umbrales, presupuesto/intentos y continuar/corregir/detener; quién decide y cómo resuelve discrepancias. |

La D4 de puntos sigue siendo propuesta **no aprobada**, no se transfirieron sus
números a este ensayo. No hay que buscar otra tabla histórica ni rellenar valores
con límites técnicos. Una firma/aceptación del acta se revisa externamente; el
preflight no autentica identidades ni acredita su fecha.

## Camino local existente, con complemento explícito

Usar `evaluation f2 preflight`, no otro arnés. `/1` y `/2` conservan su contrato
histórico. El complemento **`f2-admission/3`** para este corte público ABL agrega
[esta plantilla](admision-publica.template.json), sin modificar almacenamiento,
reglas de métricas ni la plantilla general anterior. Si una plantilla sigue sin
IDs de campaña/protocolo registrados, falla sin fabricar un expediente.

```powershell
dotnet '<Rag.Cli.dll compilado>' evaluation f2 preflight --state '<estado sintético existente>' --spec '<ficha pública local.json>'
```

Los compromisos `campaignInputSha256` y `protocolInputSha256` se toman de los
registros existentes, no de rutas o IDs sustituidos. Las actas se conservan fuera
del checkout/índice y aquí sólo se declara su digest. `SourceExposure` sólo supera
su comprobación con `HeldOutSeparationDeclared` y acta: `Unknown`,
`CandidateUnreviewed` y `KnownDevelopment` no son reserva. Cambiar la etiqueta no
demuestra independencia; el operador debe declarar honestamente la exposición y
el custodio contrastarla. El software no puede detectar toda exposición externa.

Para `nativeReference`, después de una ejecución independiente realmente
acreditada por el custodio, declarar:

```json
{
  "kind": "IndependentAvmExecutionDeclared",
  "referenceSha256": "<compromiso de la referencia del protocolo>",
  "corpusSha256": "<CorpusSha256 del manifiesto de esa muestra>",
  "profileId": "<ProfileId de esa muestra>",
  "openEdgeVersion": "<versión literal del perfil>",
  "receiptSha256": "<digest del recibo nativo independiente>"
}
```

Un SHA solo, un XREF, un recibo ausente o de otro corpus/perfil/versión quedan
pendientes. **Un digest válido tampoco demuestra que existan esos bytes o que se
haya ejecutado AVM:** el preflight no abre la referencia ni el recibo. Comprueba
coherencia de compromisos/declaraciones para la revisión externa. No incluir
rutas, filas, respuestas esperadas ni secretos en esta ficha.

Revisar los bloqueos nominados: `public-review-commitment`,
`original-criteria-source`, `source-exposure-and-separation`, `custody-record`,
`matching-agreement`, `thresholds-agreement`, `budget-and-stop-agreement`,
`criteria-match-campaign` y `native-reference-provenance`, además de los controles
previos de vigencia, perfil, visibilidad, incidentes y solapamiento. Un umbral
de otra métrica no completa los requisitos numéricos de la campaña.

`PrerequisitesIncomplete` identifica pendientes; `PrerequisitesDeclaredForHumanReview`
sigue siendo **sólo declaraciones listas para revisar**. En ambos casos:
`ReadOnly=true`, `ReservedReferenceRead=false`, `AuthorizesExecution=false`,
`AcceptsF2=false`. No es una barrera que autorice o bloquee otros comandos de
evaluación: antes de medir, el operador debe comprobar el acta y detenerse ante
un pendiente. La salida no contiene métricas, esperados ni adjudicaciones.

## Custodia separada sin corpus corporativo

1. Opción recomendada: custodio/revisor independiente trabaja con el repositorio
   público fijado y la referencia de ejecución en una carpeta que el implementador
   no usa. Entrega al operador fuente admisible y compromisos; conserva esperados.
   Preguntas y salidas RAG se abren sólo después de congelar referencia/protocolo.
2. Dos personas pueden separar preparación de referencia y ejecución técnica,
   con revisión posterior de desacuerdos y registro de exposiciones. No necesitan
   acceso corporativo, servicios externos ni datos privados.
3. Si sólo hay una persona o contextos compartidos, se puede continuar regresión
   no ciega; no llamar reserva independiente a esa muestra. Posponer EVA-019
   hasta disponer de separación real y declararla como límite, sin ajustar umbrales.

No se designó ni contactó a nadie, ni se midió la muestra pública. El siguiente
paso es elegir una de esas formas de custodia y acordar el acta que falta; después
el custodio puede admitir el recorte y congelar su referencia compatible.

## Regresión reproducible

Desde la raíz del checkout, sobre salida nueva:

```powershell
dotnet build tests/Rag.F2.Verification.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.F2.Verification.Tests/Release/net10.0/Rag.IntegrationTests.dll '<salida nueva>' --admission-only
```

Usa sólo dos archivos propios con comentarios, sin BD. Deja todos los números
de criterio en null. Ejercita la CLI real con roles y recibos **ficticios**,
incluidos mezcla de referencia/corpus/perfil/versión, actas ausentes, revisión
obsoleta y KnownDevelopment (control rotulado Sports2000, sin cargar sus datos).
Verifica estado sin cambios y cero runs, mediciones y adjudicaciones; ninguna
llamada a modelo o referencia. No sustituye el contraste AVM ni los 19 ACE.
