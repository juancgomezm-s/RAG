# F2: relaciones propuestas en Preguntar

El [adaptador runtime opt-in posterior](F2_RUNTIME_EN_PREGUNTAR.md) añade el
ProDataSet `/3` ya admitido, con captura unívoca o frontera explícita. El alcance
LABEL descrito aquí permanece; no se generaliza ni se reinterpreta su historial.

## Recorrido soportado

En la Web normal, abrir **Preguntar** y escribir una pregunta de derivación con
la etiqueta auténtica del código, por ejemplo la etiqueta propia del fixture
`importe de la compra`. No se necesitan identificadores de expediente, rutas,
selección técnica ni otra pantalla. Se descubren únicamente fuentes administradas
activas que la identidad de la petición puede leer (`code:ID`); el permiso sobre
la biblioteca de documentos no concede ese acceso.

El servidor consulta los expedientes y paquetes de hipótesis **ya congelados**
que el contrato `source-label-relation/1` admite. No crea candidatos al preguntar,
no ejecuta ABL ni consulta filas. Sólo el subconjunto estático con LABEL literal,
selección y acumulación acreditadas tiene este adaptador. Los contratos runtime
sin esa etiqueta y el significado no declarado no se traducen automáticamente.

La respuesta es un párrafo en español que identifica la propuesta y su selección,
acompañado de citas originales. El encabezado dice **Explicación determinista de
código; sin generación del modelo**, incluso si existe un generador configurado.
No es una regla aprobada, un resultado operacional ni una respuesta generativa.
Los identificadores de campos se conservan como procedencia; no se inventan
nombres de negocio, valores, conversiones ni una ejecución por describir código.

## Selección y abstención

Se reutiliza la frontera de objeto de `RelationQuestionIntent`. Una mención de
la etiqueta no demuestra que se pida esa regla. Por ejemplo, preguntar por el
impuesto **sobre** el importe de la compra no recibe la suma del importe. La
mención sólo decide el ámbito de una pregunta de derivación; no es autoridad
para contestarla. Una pregunta documental sobre el manual que menciona la misma
etiqueta conserva el recorrido documental.

Dos propuestas incompatibles o varias relaciones posibles exigen revisión;
Unknown, evidencia obsoleta y ausencia no se convierten en cero. Una derivación
admitida pero no respaldada no cae a un modelo, documentos o web para aparentar
una respuesta. Sin concepto relacionado, continúa la búsqueda documental actual.
Las consultas existentes de Puntos se mantienen separadas.

El recorrido está acotado a ocho fuentes autorizadas, dieciséis expedientes por
fuente, ocho paquetes por expediente, doce citas por respuesta y preguntas de
hasta 240 caracteres para el contrato de relaciones. Los límites y las fuentes
no clasificables no autorizan ampliar acceso ni afirmar cobertura completa.

## Evidencia tipada e historial

Cada cita de código lleva una referencia del servidor a fuente/configuración,
snapshot, generación, perfil, expediente, paquete, pregunta y huella de la
respuesta estructurada. La sesión conserva ese tipo junto con la cita; no usa
un permiso documental o una coincidencia de ruta para resolverla. Las sesiones
anteriores sin este tipo mantienen el contrato documental previo.

Se revalida al seleccionar, antes de entregar, al guardar/leer un turno y al
abrir su cita. La ruta de lectura de la cita está ligada al propietario de la
sesión y al turno guardado; no acepta una referencia a un archivo o un pin
aportado por el cliente. Se vuelve a leer el pasaje completo autorizado, sin
descargas de originales ni llamadas al modelo. La UI no solicita figuras PDF
para una cita de código. Ante retiro de fuente, revocación, cambio de perfil,
snapshot, generación o respaldo, el historial oculta respuesta, texto y metadata
de las citas, en lugar de reinterpretar la respuesta contra otra revisión.

La selección automática de este corte cubre fuentes administradas locales;
catálogos Git, cargas y observaciones runtime mantienen sus entradas existentes,
sin prometer aquí adaptación a Consulta. La pantalla Preguntar conserva sus
precondiciones actuales de biblioteca configurada/publicada. No se cambia 5079.

## Prueba y frontera de aceptación

El arnés `Rag.Abl.ReceiverScopes.Tests` prepara código, esquema y LABEL propios,
ejecuta el flujo de ingesta/hipótesis para sellar candidatos **antes** de escribir
el protocolo de preguntas, y llama al `ProductSearchAsync` real. Edge usa
`ask.html` y `/api/sessions/.../ask`, incluyendo positivo español, impuesto
secundario, contradicción, ausencia, mención documental, citas, permisos y retiro
de fuente. Las guardas adicionales cubren reinicio del almacén de sesiones,
revocación entre selección y entrega, cancelación y perfil efectivo cambiado.
No hay oráculo ni explicación de proveedor indexada, inferencia ni AVM nuevo.

Los fixtures son desarrollo conocido, **no reserva EVA-019**. Este corte aporta
el adaptador de lectura pendiente en la [matriz de los 19 ACE](F2_FRONTERA_INTENCION_Y_PENDIENTES.md).
DES-014 sigue parcial: no demuestra descubrimiento de significado no declarado,
aprobación comercial ni precisión sobre una muestra independiente. La reserva,
matching, adjudicación, denominadores y protocolo aceptado siguen abiertos en
EVA-013/014/015/016/018/019; no se modifican criterios ni umbrales.
