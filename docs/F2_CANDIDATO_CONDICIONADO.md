# Registro previo de candidato condicionado — DES-014 parcial

El criterio oficial DES-014 pide proponer conceptos nuevos, alias y relaciones
fuera de la taxonomía inicial a partir de evidencia, manteniendo revisión y
conflictos. ACE-DES-014 exige una muestra reservada con un concepto no dado al
prompt, descubierto y conservado como candidato. Se cotejaron el plan original,
la ficha DES-014 y PRUEBAS_ACEPTACION.csv, SHA256
`3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44`.
No se modifican criterio, umbral ni estado de aceptación.

Este corte implementa **extracción/conservación previa de una forma técnica
condicionada**, no el concepto de negocio nuevo ni aceptación DES-014 general.
El ProDataSet público sigue siendo desarrollo conocido, nunca EVA-019 reservado.

## Qué se conserva

La forma cerrada ya comprobada por el importador se extrae mediante un único
componente compartido: INPUT DATASET, acumulador DECIMAL, FOR EACH temporal,
igualdad de clave de padre, suma de un campo y asignación temporal. Operandos,
nombres y rangos proceden de tokens fuente; no de preguntas, nombres de reglas,
totales esperados o un oráculo. Otra expresión, cuerpo incompleto, buffer ajeno
o varios cuerpos compatibles conserva desconocido y no fuerza una selección.

`rules observed-import` revalida el paquete runtime /3 y registra un complemento
inmutable `conditioned-rule-admission/1` del expediente de ingesta existente:

- **Condition / Effect / Scope**: cláusulas extraídas, citas físicas y perfil.
- **Concept / Validity**: desconocidos; no se inventan alias, excepciones o reglas
  empresariales a partir de nombres de variables.
- **Activations**: eventos observados separados, por sesión, instancia y padre;
  no se convierten en garantía de activación general, lectura o escritura física.
- **State**: Partial; los candidatos son CandidatoCondicionado. Un paquete válido
  sin activación admitida produce un registro parcial vacío, no ausencia global.

El expediente estático original y su sello permanecen intactos: cuatro etapas,
Partial y cuatro contratos DATASET Pending en el caso público. El complemento
no reetiqueta ese informe, ni introduce una etapa semántica ficticia.

Antes de guardar se comprueban otra vez fuentes/artefactos, sello, perfil y
generación, bajo la exclusión del estado. Límite: 32 candidatos, 64 activaciones
por candidato, hasta 512 artefactos y 8 MiB en la comprobación final. Fuentes de
64 KiB y los límites previos del importador siguen vigentes. stderr vacío fijado
por hash es admisible; no sustituye traza, esquema o cláusulas obligatorias.
Publicación atómica, repetición idempotente y cancelación sin registro parcial.
El sello comprueba integridad/procedencia registrada, no autentica un custodio externo.

## Entrada reproducible

Después de AnalyzeRuleIngestion y antes de cualquier pregunta:

```powershell
dotnet artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll rules observed-import --state $analysis --snapshot $snapshot --generation $generation --packet $packet
dotnet artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll rules observed-show --state $analysis --admission $id --packet $packet
```

No admite argumentos de pregunta, regla o esperado. Requiere el paquete local
ya admitido y ligado al expediente; no ejecuta ABL, modelos o conectores.

En la Web: **Código → Expedientes de candidatos de ingesta → Abrir expediente
→ Abrir candidatos condicionados**. Es el panel existente, de sólo lectura;
abrirlo no importa ni analiza. Su endpoint añade lectura al recurso del expediente,
con las mismas guardas por fuente/perfil/generación. La ruta de captura la fija
el host, nunca el lector. Antes de devolver el candidato se revalidan captura,
fuentes, contenido y activaciones. Evidencia ausente/corrupta no habilita un
fallback al registro guardado. Una revocación impide candidatos y citas.

Las citas usan la ruta común de evidencia: sólo se admite una cláusula cuyo ID,
rango, soporte y origen coincidan con un registro sellado. Un origen etiquetado
sin pertenencia exacta no basta. Después se verifica físicamente la fuente como
en las citas anteriores. Eso acredita texto extraído, no activación runtime.

Usar CLI/Web/Core de la misma revisión para este catálogo nuevo. No se afirma
que un escritor anterior conserve metadatos que desconoce. No hay migración de
biblioteca, lectura de datos corporativos ni despliegue automático.

## Prueba y frontera

El harness `Rag.Abl.ReceiverScopes.Tests` añade modo
`observed-rules NEW_OUTPUT NATIVE_CAPTURE FRESH_REPLAY`: usa la CLI real, verifica
existencia antes de preguntas, reinicio, repetición, cancelación, obsolescencia,
captura corrupta/incompleta y variaciones estáticas de nombres/operandos. Las
variaciones propias no acreditan nueva ejecución AVM ni una muestra reservada.
`edge FRESH_REPLAY` abre candidato y cita original, busca después el operando
por la ruta literal existente y comprueba permisos/revocación. No es recuperación
semántica del candidato ni una respuesta generada en Consulta.

Quedan abiertos el concepto/alias/relaciones fuera de la clase reconocida,
revisión/conflictos semánticos y su integración con hipótesis generales sin
promover la observación a regla. Para ACE-DES-014/EVA-019 falta contrastar una
muestra distinta reservada antes de ajustes, con referencia independiente y
protocolo fijado. El benchmark puede seguir siendo público; no se exige aquí
un módulo corporativo. F2 y los 19 ACE no se declaran aceptados.
