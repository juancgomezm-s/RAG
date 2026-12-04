# Wikipedia offline: secciones y citas nativas

Texto y figuras locales de artículos es-ES capturados con MediaWiki `action=parse`,
`formatversion=2`, `prop=text|sections|revid`, una sección por Markdown. No fabrica
un PDF. No descarga nada durante preparación, sellado, búsqueda o lectura de cita.
El operador debe conservar el recibo de captura, procedencia y licencia: un JSON
local y su hash prueban integridad desde la captura, no autenticidad del servidor.

## Capturar revisiones explícitas

```powershell
dotnet RUTA/Rag.Cli.dll documents wikipedia capture --spec examples/wikipedia-capture-request.json --output NUEVA_CARPETA > recibo-captura.json
```

El comando obtiene artículos públicos del espacio principal de Wikipedia en
español, por `oldId` y anclas DOM explícitas. Usa la [API parse por revisión](https://www.mediawiki.org/wiki/API:Parsing_wikitext)
y contrasta namespace, página y revisión con `query/revisions`; no elige la última
revisión ni recorre enlaces. El ejemplo contiene una revisión y dos secciones;
`""` significa introducción. Se conservan sin reescribir los bytes de las respuestas
de artículos/Commons y de la imagen, sus SHA-256, fecha, atribución y `linkAnchor`
de la captura. El recibo de stdout contiene las URLs/huellas/tamaños y el JSON
exacto de la comprobación auxiliar de revisión; guardarlo fuera del paquete.

Por defecto **no descarga multimedia**. Para una miniatura PNG libre explícita,
añadir al artículo una entrada como ésta (la variante debe existir en esa sección):

```json
"thumbnail": {
  "anchor": "",
  "commonsFile": "USGS WaterCycle Spanish ONLINE 20230302.png",
  "width": 960
}
```

Se admite una miniatura por artículo, ancho de 128 a 1200, ya presente en `src` o
`srcset` de la sección. Se cotejan archivo/variante/dimensiones con Commons y se
comprueba licencia admitida **antes** de descargar el PNG. Autor, licencia,
SHA-1/timestamp del original y hash de los bytes de la miniatura quedan separados.
No se descarga el original como alternativa ni se sustituye una variante ausente.

La lista se limita a ocho revisiones distintas y ocho secciones en total, 24 MiB
de paquete, 8 MiB por respuesta JSON de contenido y 32 KiB de comprobación de
revisión; el medio sigue limitado a 1 MiB/4 MP. Sólo se consulta HTTPS en los hosts
fijados `es.wikipedia.org`, `commons.wikimedia.org` y, con opción explícita,
`thumb.wikimedia.org`; sin cookies, login, credenciales ni redirecciones, con TLS
normal. Se usa un [User-Agent identificable](https://foundation.wikimedia.org/wiki/Policy:Wikimedia_Foundation_User-Agent_Policy),
peticiones seriales espaciadas, hasta tres intentos por recurso (429/5xx, maxlag o
fallo transitorio), espera Retry-After de hasta cinco segundos (si solicita más,
se aborta para reintentar más tarde, sin anticipar la petición), 20 segundos por intento y tres
minutos totales. No es un descargador masivo ni un conector que consulte al responder.

La carpeta de salida debe ser nueva y su contenedora debe existir. Una preparación
hermana privada se valida con el mismo contrato de Documentos antes de renombrarse
atómicamente al destino. Un fallo/cancelación no entrega `package.json` en un
destino parcial ni sustituye un destino existente. La carpeta final contiene
únicamente el paquete y sus referencias; puede seleccionarse directamente en
Documentos. No incluir dentro el spec, el recibo ni una carpeta `prepared`.

Las revisiones y anclas se seleccionan explícitamente; no se añade descubrimiento
automático de artículos o figuras. `oldid` no congela plantillas o medios: una
captura posterior puede diferir y queda identificada por sus nuevas huellas.

## Preparar, publicar y sellar

El paquete usa rutas relativas a su archivo. Ejemplo de estructura (sustituir la
huella por la SHA-256 real; este ejemplo no es un corpus distribuido):

```json
{
  "schema": "wikipedia-offline/1",
  "language": "es-ES",
  "articles": [{
    "file": "article.json",
    "sha256": "SHA256_DEL_ARCHIVO_CAPTURADO",
    "oldId": 176222138,
    "capturedUtc": "2026-12-04T13:12:20Z",
    "attribution": "Colaboradores de Wikipedia en español; historial de la revisión enlazada",
    "license": "CC-BY-SA-4.0",
    "anchors": ["Fases_del_ciclo_hidrológico"]
  }]
}
```

`anchors` debe coincidir tanto con `parse.sections[].anchor` como con el ID de un
encabezado real de `parse.text`. El ancla vacía selecciona la introducción. La sección
incluye sus subsecciones, hasta el siguiente encabezado del mismo nivel o superior.
Scripts, estilos y otros bloques descartados no crean anclas válidas. Se conservan
texto y enlaces como datos, sin ejecutar HTML.

Si la captura incluye `linkAnchor`, se conserva separado del ID `anchor`, se verifica
que al desescaparlo sea ese ID y se usa como fragmento sin volver a escaparlo. Si no
está, se escapa el ID una sola vez. No se reconstruye desde el título del encabezado:
dos encabezados iguales pueden tener IDs distintos. Control: `anchor=25%25`,
`linkAnchor=25%2525`. Véase [el contrato de MediaWiki](https://www.mediawiki.org/wiki/API:Parsing_wikitext/TOCData).

```powershell
dotnet build src/Rag.Cli -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
$cli = 'artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll'
dotnet $cli documents wikipedia prepare --package paquete.json --output captura-preparada
# Publicación normal con el proveedor autorizado del operador; nunca se selecciona uno externo automáticamente.
dotnet $cli documents library sync --state estado-ensayo --library wiki --root captura-preparada/documents --provider proveedor-local.json
dotnet $cli documents library seal-wikipedia --state estado-ensayo --library wiki --manifest captura-preparada/wikipedia.json
```

Preparar exige destino nuevo; admite 1–10 artículos, hasta 32 secciones, captura
máxima de 8 MiB, HTML de 4 Mi caracteres y Markdown de 1 MiB por sección. La biblioteca
mantiene su propio límite: registrar una biblioteca indexada si se supera su cupo
legado. `documents/` contiene sólo los Markdown indexables; `captures/` y
`wikipedia.json` quedan fuera del índice. No apuntar la biblioteca a la carpeta padre.
No se usa el ledger mutable de Conectores.

El sellado es una acción local del operador con acceso de escritura al estado;
no añade permisos ni ofrece una ruta Web de escritura. Vuelve a derivar texto y
secciones desde los bytes capturados, compara con los documentos publicados y fija
biblioteca/publicación/recurso/versión/huella de documento/pasaje/evidenceId. El estado
registra la SHA-256 de un manifiesto inmutable en
`document-library/wikipedia-evidence/`. Proteger ese estado con los permisos del
despliegue. Conservar respaldo antes de usar el contrato nuevo; para volver a un
binario anterior que no lo conozca se requiere también su estado compatible.

En **Preguntar → Ver el pasaje completo**, la respuesta de evidencia autorizada
añade título, revisión, enlace a `https://es.wikipedia.org/w/index.php?oldid=…#…`
y atribución/licencia. El enlace local al original permanece intacto. No se inventa
página PDF. La URL se construye en el servidor, nunca se toma de un origen libre.
El historial no guarda metadatos ni enlaces nativos: al abrir el pasaje se comprueban
de nuevo acceso, publicación, versión y sello. Retirar acceso impide obtener también
los metadatos. Esto no borra una respuesta que un cliente ya recibió anteriormente.

## Actualización y límites

Preparar cada nueva captura en otro destino, publicar sus Markdown por el flujo
normal y sellar esa publicación. En v1 las rutas son estables por título/ancla;
en v2 incluyen también la identidad de la captura y de la figura. Así, cambiar
sólo una ilustración crea una ocurrencia/publicación distinta aunque el texto sea
idéntico. Retirar los documentos anteriores por el flujo normal al reemplazar un
corte; no acumular ambas revisiones y tratarlas como una sola.
Si se copian a una raíz de biblioteca existente, conservar los nombres y usar el
manifiesto de la captura nueva. No sustituir el sello de una publicación existente:
un origen diferente requiere otra publicación o una decisión explícita del operador.
Una cita antigua conserva su vínculo cuando el contrato de acceso a la publicación
lo permite; si el original ya no es equivalente, falla claramente y no deriva a la
revisión nueva. No se habilita almacenamiento histórico de originales adicionales.

`oldid` identifica la revisión del artículo, pero no congela bytes de plantillas ni
medios. Por eso se conserva también la huella de la captura HTML/API y del texto.
No se importa SVG, no se hacen peticiones de medios al consultar y no se reutilizan
imágenes de otra publicación como sustituto. Los comandos anteriores siguen
disponibles; la admisión desde Documentos se describe a continuación.

## Admitir un paquete desde Documentos

Un administrador entra en **Documentos → Paquete offline de Wikipedia**, selecciona
una carpeta local con `package.json` y únicamente los archivos referenciados por
ese contrato, y pulsa **Revisar paquete**. Se muestran artículos, revisiones,
secciones, figuras (Original/Miniatura y licencia), avisos y bloqueos. La selección
envía bytes a una preparación privada; no admite rutas del servidor, URLs ni ZIP.
El comando de captura anterior genera esa carpeta sin preparar el paquete a mano;
el operador sigue eligiendo revisiones/secciones y revisando el plan y sus permisos.
La consulta no visita Wikipedia ni Commons.

Tras revisar la visibilidad de los documentos nuevos, **Confirmar y publicar
paquete** usa el trabajo durable de publicación existente. Sólo se permite en una
biblioteca SQLite administrada con perfil de embeddings configurado. En una
biblioteca heredada se puede revisar el paquete, pero se bloquea la confirmación
y se enlaza la migración opcional de Administración; nunca se migra al cargar.

Límites de este recorrido: 64 archivos, 24 MiB en total, 8 MiB por archivo, diez
artículos, ocho secciones publicables, profundidad de cuatro componentes de ruta
y JSON de hasta 16 niveles. El PNG conserva sus límites más estrictos del contrato
v2. Se rechazan archivos ajenos, rutas relativas ascendentes, nombres duplicados
y huellas incorrectas. Hasta 16 preparaciones privadas pueden quedar guardadas.

La publicación anterior sigue disponible mientras se construye la nueva. El
sello de procedencia, la identidad de publicación y su visibilidad se confirman
en el mismo reemplazo atómico del estado. Un fallo no hace visible un paquete
parcial. **Reanudar publicación** retoma el mismo trabajo y su opción original;
una revocación o cambio de corte invalida la operación, sin restaurar permisos
anteriores. Para abandonar un trabajo fallido, cancelarlo primero y elegir su
preparación guardada para **Retirar preparación**. Sólo se retira el lote propio
no publicado; retirar la preparación de uno ya publicado conserva sus datos.

La admisión es aditiva: una revisión nueva no retira automáticamente versiones
anteriores del artículo. El operador sigue administrando documentos y permisos
con los controles existentes. El lector no puede listar preparaciones ni usar
estas acciones; consulta las fuentes autorizadas desde **Preguntar**. Las
publicaciones documentales posteriores conservan la procedencia nativa sólo para
versiones y pasajes cuyo contenido siga coincidiendo exactamente.

## Figuras nativas: contrato v2

Para medios usar `schema: "wikipedia-offline/2"` y añadir `figures` al artículo.
La versión 1 sigue admitiendo texto sin figuras. Ejemplo de una entrada (las huellas
deben obtenerse de los archivos reales; no son valores utilizables de ejemplo):

```json
{
  "anchor": "",
  "file": "figura.png",
  "sha256": "SHA256_REAL_DEL_PNG_LOCAL",
  "commonsFile": "USGS WaterCycle Spanish ONLINE 20230302.png",
  "author": "TRANSCRIPCION_EXACTA_DEL_ARTIST_CAPTURADO",
  "license": "Public domain",
  "variant": "thumbnail",
  "commonsCaptureFile": "commons-imageinfo.json",
  "commonsCaptureSha256": "SHA256_REAL_DE_LA_RESPUESTA_IMAGEINFO",
  "commonsDescriptionOldId": 1172445871,
  "originalSha1": "SHA1_DEL_ORIGINAL_SI_EL_PROVEEDOR_LO_INFORMO",
  "originalTimestamp": "2023-07-11T21:08:16Z"
}
```

Una figura por sección seleccionada y hasta ocho por artículo. `anchor` es el ID
DOM; vacío significa introducción. Se exige una sola ocurrencia `<img>` en esa
sección, con `src` o `srcset` de la variante exacta de Wikimedia. No se busca por
parecido ni por título. Un encabezado posterior no hereda la imagen de la introducción.

`commonsCaptureFile` es una respuesta local MediaWiki `query.pages[]` (formatversion2)
con un único archivo e `imageinfo[]` con una entrada: URL/dimensiones de la variante,
`extmetadata.Artist.value` y `extmetadata.LicenseShortName.value`. Se comprueban
archivo, variante, dimensiones, autor y licencia contra ella. HTML en créditos se
convierte en texto; no se ejecuta. Si `sha1`/`timestamp` del original están presentes
se conservan por separado; un valor declarado distinto se rechaza. El SHA-1 del
original **no** se compara con el SHA-256 de una miniatura. El número de revisión de
la ficha Commons, si se proporciona, es un dato del recibo del operador; imageinfo
por sí solo no certifica esa revisión de la página de descripción.

Se aceptan `original` y `thumbnail`, y licencias Public domain, CC0-1.0, CC-BY-4.0 o
CC-BY-SA-4.0 con crédito capturado. El operador debe haber verificado su procedencia
y licencia antes de admitir el paquete: las capturas locales no son una firma remota.
Las URLs se derivan de los archivos/referencias comprobados, no de una URL libre.

PNG RGB/RGBA de 8 bits, sin entrelazado, máximo 1 MiB/4 millones de píxeles. Se
verifican firma, hash, dimensiones, chunks permitidos, CRC y longitud/filtros de las
filas descomprimidas. Se rechazan SVG, PNG truncado, animación, chunks no soportados
y bytes añadidos. No se convierte ni descarga un formato diferente automáticamente.

El sellado guarda el PNG en almacenamiento administrado por hash y fija en el
manifiesto su ocurrencia (sección, captura y revisión), crédito, licencia y variante.
Identidad de ocurrencia y hash de bytes son distintos. Al abrir el pasaje en
Preguntar, la figura se obtiene del mismo origen local con autorización vigente,
`image/png`, `no-store` y `nosniff`. La UI muestra Original/Miniatura y dimensiones,
crédito y procedencia, sin inventar una página PDF. Las coincidencias marcadas como
no confirmadas no cargan imágenes ni siquiera al abrir el pasaje. Esto conserva la
política actual de relevancia; una ilustración de una fuente no prueba una respuesta.
No se persiste el medio ni su metadata en el historial de conversación. Una nueva
solicitud tras revocar acceso rechaza imagen y metadata; no se promete borrar bytes
que un cliente autorizado ya haya recibido.
