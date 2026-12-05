# Resultado del pase acotado de recuperación D4

5 de diciembre de 2026; base `f8b733c2a4fdb9f92274c43618303dd11ab11725`.
**No se recuperó la tabla numérica original ni una aprobación.** No demuestra
que nunca existiera: describe únicamente las fuentes accesibles de este pase.
Sin mediciones, reserva, código nuevo ni cambios de criterios, H6 o servicios.

## Documentos identificados, consultados en lectura

Ubicación local del expediente RAG; contenido sensible y rutas personales no
se trasladan al repositorio. Búsqueda literal de `propuesta D4`, `D4`,
`MinimumAdjudicated` y nombres de las actas de admisión/referencia:

| Documento | Resultado |
| --- | --- |
| `F2_CIERRE_19_CRITERIOS_20261115.md` | No recupera la propuesta numérica |
| `F2_PLAN_EJECUCION_ACEPTACION_20261118.md` | No recupera la propuesta numérica |
| `F2_PREPARACION_CORPUS_TAS_20261118.md` | Remite al plan de aceptación, sin recuperar la tabla |
| `F2_EVIDENCIA_PERFIL_Y_REFERENCIA_20261118.md:33` | Declara vacía la plantilla y pendientes custodia/protocolo |
| `F2_PLANTILLA_REFERENCIA_INDEPENDIENTE.md` | No recupera la propuesta numérica; campos pendientes |
| `F2_PREPARACION_ADMISION_SIN_RESERVA_20261120.md:12` | Única remisión explícita a «propuesta D4 ya presentada», marcada «no aprobada»; sin tabla |
| `F2_ADMISION_ARCHIVOS_20261119.md` | No recupera la propuesta numérica |
| `artifacts/f2-business-vertical-20261121/README.md:84` | Mantiene matching, denominadores, mínimos/umbrales y presupuesto/paradas pendientes |

## Sesiones nativas de RAG

- El índice local `session_index.jsonl` identifica cuatro sesiones distintas por
  títulos RAG, incluido `Proyecto RAG 2`. No se encontraron archivos de conversación
  `.jsonl` correspondientes a esos identificadores en `sessions`/`archived_sessions`.
- En los directorios del 15 al 21 de noviembre sólo había un rollout, del día18:
  se descartó por metadatos de cabecera al pertenecer a otro proyecto; no se leyó
  su conversación ni se buscaron términos dentro de ella.
- La consulta de metadatos `state_5.sqlite` con `mode=ro` no pudo abrirse:
  `sqlite3.OperationalError: unable to open database file`. No se cambiaron permisos,
  no se copió la base ni se reintentó por otra vía.

El pase termina aquí, sin búsqueda masiva ni nuevos intentos en otras conversaciones.
Las huellas de los ocho documentos y el detalle técnico quedan en el recibo local
ignorado `artifacts/f2-d4-search-20261205/receipt.json`.

## Salida útil

La [ficha y plantillas](README.md) siguen sin valores inventados. El revisor puede
proponer un **nuevo D4** con versión/fecha y procedencia explícitas: matching,
denominadores, mínimos, umbrales por dimensión, volumen revisable, presupuesto,
continuar/corregir/detener, repetición y variante congelada. Juan y custodio/revisor
deben acordarlo antes de medir; conservar el acta local y su huella. No reutilizar
la salida del RAG para fabricar la referencia ni ajustar valores tras ver HeldOut.
