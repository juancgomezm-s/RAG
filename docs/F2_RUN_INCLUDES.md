# Nombres de RUN VALUE definidos en includes

Código → revisión → Linaje → Llamadas dinámicas mantiene el mapa histórico y
añade **Ver orígenes en includes**. Seleccione el mapa de includes del perfil y
una raíz; consulte las llamadas y abra sus orígenes. La construcción de includes
sigue siendo una acción explícita del flujo existente. Abrir esta vista no crea
tareas, evidencia ni mapas persistidos.

El contrato de lectura `abl-include-run-candidates/1` reutiliza la reconstrucción
verificada de `AnalyzeProfileIncludeControl`, su léxico/control y la resolución
de rutas del inventario. No ejecuta otro preprocesador ni construye otro grafo.
La API es GET
`/api/managed-code/{source}/revisions/{id}/dynamic-calls/include-origins`, con
`generation`, `includeMapId` y `rootPath`; hereda autorización y visor de citas.

## Qué acredita

- Nombres literales en asignaciones simples anteriores de la misma variable
  CHARACTER declarada en el bloque principal de una raíz proyectada. Admite
  `variable = "nombre.p".` y `ASSIGN variable = "nombre.p".`; no evalúa el valor.
- Includes y homónimos según el orden PROPATH declarado; una entrada anterior
  inaccesible/excluida no se salta. No se inspeccionan rutas fuera del inventario.
- Sustituciones que ya admite el proyector: defines seguros del perfil,
  argumentos nombrados entrecomillados/posicionales y rutas de include literales.
  Las formas no admitidas conservan su estado opaco.
- Procedencia de literal, llamada y condiciones IF por archivo, SHA-256, rango
  físico y línea original. Un origen generado desde un define se identifica por
  el perfil y el marcador; no recibe una línea original ficticia.

El resultado de selección **siempre es `Unknown`**, también si sólo aparece un
nombre. Los nombres son candidatos textuales condicionados, no valores efectivos
ni destinos alcanzables demostrados. Se muestran Then/Else y el predicado sin
evaluarlo. `SESSION:PARAMETER`, otras escrituras, llamadas y orden de ejecución
no eligen un destino. Las asignaciones de otro procedimiento no se unen por el
nombre de variable. No se calculan reaching definitions.

Una proyección, control o perfil incompleto no produce candidatos. Las políticas
o metadatos opacos y los contextos de excepción fuera del subconjunto también
bloquean la lectura. Un mapa obsoleto/de otra generación o fuentes cambiadas no
se consumen. Se verifican de nuevo activación y bytes antes de devolver citas.
`ScanComplete` describe este recorrido acotado, nunca completitud de ABL ni del
conjunto de valores posibles. Las exclusiones siguen siendo desconocidas.

## Separación de lo observado

La vista **Ver ejecuciones observadas** y los contratos de trazas existentes se
conservan. Este informe no recibe sesión, selector, recibo ni traza, no utiliza
una ejecución para resolver otra y devuelve `RuntimeVerified=false`. El grafo
histórico puede seguir indicando `Unknown` con cero candidatos: el nuevo informe
explica los nombres del include sin alterar resultados históricos.

La referencia PREPROCESS/DEBUG-LIST y las dos capturas Sports2000 guardadas se
usan sólo como contraste independiente de ingeniería. El perfil del contraste
estático queda declarado por separado; no se cambia el perfil ni se vuelve a
adjudicar el manifiesto observado anterior. No se ejecuta AVM para esta prueba.

## Límites y validación

Por raíz: 1 MiB virtual, 25.000 tokens, 5.000 nodos de control, 64 llamadas,
256 candidatos y 2.048 fragmentos de procedencia. Un presupuesto agotado bloquea
la salida de candidatos. En la Web se muestran como máximo 20 mapas de includes
y 32 raíces por mapa, con sus contadores. No hay nuevos permisos por defecto.

[Prueba reproducible](../tests/Rag.Include.Run.Tests/README.md): includes
homónimos con PROPATH invertido, defines, argumentos, rutas, codificación
Windows-1252, activaciones/versiones, fuentes cambiadas, ACL y revocación; además
regresión de RUN observado/QryInfo. Sólo fixtures o capturas ya autorizadas.

Quedan fuera: control de macros locales `&IF`, expresiones o alias de variables
generales, paso de valores entre procedimientos, handles, evaluación de
condiciones/concatenaciones y selección runtime. Su cobertura necesita nuevos
incrementos explícitos y contraste. La validación de aceptación F2 aún requiere
corpus representativo autorizado, perfil/PROPATH efectivo y referencia
independiente; este corte no acepta F2 ni acredita PASOE/TAS o negocio real.
