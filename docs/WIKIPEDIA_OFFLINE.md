# Wikipedia offline: secciones y citas nativas

Primer corte: texto de artículos es-ES capturados con MediaWiki `action=parse`,
`formatversion=2`, `prop=text|sections|revid`, una sección por Markdown. No fabrica
un PDF. No descarga nada durante preparación, sellado, búsqueda o lectura de cita.
El operador debe conservar el recibo de captura, procedencia y licencia: un JSON
local y su hash prueban integridad desde la captura, no autenticidad del servidor.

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
normal y sellar esa publicación. Las rutas generadas son estables por título/ancla.
Si se copian a una raíz de biblioteca existente, conservar los nombres y usar el
manifiesto de la captura nueva. No sustituir el sello de una publicación existente:
un origen diferente requiere otra publicación o una decisión explícita del operador.
Una cita antigua conserva su vínculo cuando el contrato de acceso a la publicación
lo permite; si el original ya no es equivalente, falla claramente y no deriva a la
revisión nueva. No se habilita almacenamiento histórico de originales adicionales.

`oldid` identifica la revisión del artículo, pero no congela bytes de plantillas ni
medios. Por eso se conserva también la huella de la captura HTML/API y del texto.
Este corte **no sirve figuras de Wikipedia** ni añade un asistente de ingesta Web.
El siguiente incremento debe unir PNG local, sección y versión, con hash real de
bytes, atribución/licencia y metadatos de Commons separados de la revisión del artículo.
No se importa SVG, no se hacen peticiones de medios al consultar y no se reutilizan
imágenes de otra publicación como sustituto.
