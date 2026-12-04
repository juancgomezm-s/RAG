# Recuperación portable de bibliotecas y análisis ABL

El formato explícito `rag-portable-library/1` permite restaurar en una raíz nueva
mediante la CLI de mantenimiento. La huella del binario Core exige la misma compilación en el destino; no se trasladan binarios. El servidor no se reinicia ni se publica desde
este flujo. El comando anterior `backup restore` conserva su exigencia de ruta
original ausente; no se cambia su contrato.

Este primer corte admite bibliotecas publicadas legacy, SQLite y el formato externo
existente, sus documentos/versiones, índices, citas, figuras y permisos de aplicación.
La prueba automatizada cubre legacy y SQLite. Las instantáneas conservan sus IDs y
rutas históricas: esas rutas participan en la identidad. Sólo se cambia `Root` del
catálogo mutable y las referencias tipadas de configuración admitidas. No se hace
una sustitución de cadenas ni una reindexación.

## Operación local

Detener primero los escritores del estado y de sus fuentes. Los comandos no detienen
servicios. Usar carpetas locales separadas y no existentes para paquete y recuperación.
La carpeta padre debe existir; su acceso heredable no puede ampliar el conjunto de
identidades/derechos de los archivos exportados. Se contrastan las ACL de archivos
Windows, sin modificarlas. Denegaciones explícitas o ACL no soportadas requieren
revisión local. No se traducen SIDs ni se concede acceso a usuarios del equipo nuevo.

```powershell
$cli = 'artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll' # desde Main compilado
$config = 'politica-acceso=C:\RAG\policy.json;perfil-embeddings=C:\RAG\embeddings.json;perfil-generacion=C:\RAG\generation.json'
dotnet $cli pilot portable-preview --state C:\RAG\state --config $config
# Conservar revision del preflight; Ready debe ser true.
dotnet $cli pilot portable-create --state C:\RAG\state --config $config --preview REVISION --output C:\Resguardos\portable.zip --offline-confirmed true
# Comprobar PackageSha256 por un canal local confiable; la integridad no autentica al emisor.
dotnet $cli pilot portable-check --package C:\Resguardos\portable.zip --destination D:\RAG-recuperado --sha256 SHA256
dotnet $cli pilot portable-restore --package C:\Resguardos\portable.zip --destination D:\RAG-recuperado --sha256 SHA256 --offline-confirmed true
```

La raíz recuperada contiene `state/`, `sources/<biblioteca>/`, `configuration/` y
un recibo con las huellas. La salida indica las rutas reales de los perfiles copiados.
Para un arranque de ensayo, usar esa misma aplicación y su configuración soportada:

```powershell
# Ejemplo: ajustar rutas, identidad y puerto de ensayo tras el preflight local.
& 'C:\Apps\RAG\app\Rag.Web.exe' --state D:\RAG-recuperado\state --library biblioteca --provider D:\RAG-recuperado\configuration\perfil-embeddings.json --ui product --port 5186
```

No sustituir una identidad Windows por modo local para sortear un error. Reponer y
verificar política, cuenta de servicio, runtime y referencias de credenciales antes
de arrancar. La política conserva sus permisos/SIDs; sus rutas declaradas se vinculan
a la copia verificada. El puerto de ejemplo no representa publicación operativa y
debe estar libre. Validar desde **Preguntar** una consulta, figura y cita, y una
denegación, después de detener y volver a iniciar el proceso recuperado.

Los roles declarables son `configuracion`, `politica-acceso`, `perfil-embeddings`,
`perfil-generacion` y `conectores`. Se aceptan archivos JSON con referencias a secretos,
no valores. Sólo `identity.accessPolicy` y `business.scopePolicy` se reubican cuando
referencian otra configuración declarada. Cualquier otra ruta absoluta de un perfil
es una dependencia que bloquea la exportación, sin abrirla ni reescribirla.

## Integridad y reversión

El preflight se vincula a inventario, huellas, configuración y permisos. La copia
fija ese inventario dentro de los bloqueos existentes y vuelve a comprobar el origen.
Se copian exclusivamente originales publicados con su hash; archivos documentales
nuevos sin publicar bloquean la operación. Se usan los límites existentes: 4.096
archivos por contenedor, 128 MiB por archivo, 512 MiB de contenido y manifiesto
portable de 1 MiB. No es un exportador de las 50.000 fichas anunciadas por el índice.

La restauración verifica contenedor, estado interno y originales, comprueba expedientes
legacy/SQLite, reubica campos admitidos en staging y publica con un movimiento local
al destino todavía ausente. Un fallo/cancelación elimina sólo su staging. No instala
sobre un destino existente ni toca el origen. La recuperación no ejecuta consultas
de red, modelos, conectores ni inferencia.

Antes de usar el destino puede retirarse a otra carpeta ausente, sin borrarlo:

```powershell
dotnet $cli pilot portable-rollback --destination D:\RAG-recuperado --quarantine D:\RAG-recuperado-retirado --receipt-sha256 HUELLA_DEL_RECIBO --offline-confirmed true
```

Si ya cambió un archivo, por ejemplo conversaciones, preferencias, acceso o contenido,
se rechaza la reversión automática y se conserva el trabajo. No se reaplica acceso
del respaldo sobre una instancia existente. La consistencia exige confirmación offline;
los bloqueos/huellas no sustituyen un snapshot del sistema ni descartan ABA.

## Exclusiones y pendientes

- Se excluyen almacenes de credenciales identificados por nombre, tokens y archivos de
  claves/certificados privados; se informa su ruta relativa, sin leer valores al chat.
  Las credenciales MCP deberán emitirse de nuevo por su flujo autorizado. Las referencias
  opacas `secret-ref:` se conservan; no se expanden variables de entorno.
- Se rechazan valores de secreto en JSON/configuración y material privado reconocido.
  El paquete contiene documentos y citas, por lo que es privado; esta revisión no es
  un detector universal de secretos en el contenido de un documento. No subirlo a Git,
  Biblioteca o un servicio externo.
- Se conservan borradores de conectores y perfiles sin rutas no soportadas. No se activan
  proveedores ni se acredita una conexión real al restaurar sus preferencias.
- Se bloquean publicaciones pendientes/activas, catálogos de repositorios materializados y comprobantes
  de migración que ligan su reversión a la raíz anterior. No se transforma un rollback
  histórico ni se simula una recuperación integral de esas áreas.
- Red habilitada en preferencias requiere reautorización local; no se migra ni activa
  automáticamente. No se copian pesos, runtimes o dependencias externas, ni se instala
  confianza TLS o permisos en el otro equipo. Una comprobación de paquete/destino lista
  no implica que esas dependencias estén disponibles o que el servicio haya arrancado.
- Falta validación física en otro equipo y de sus identidades/runtimes. No se acredita
  Server 2016, RPO/RTO empresarial ni aceptación F2 por esta prueba.

Prueba reproducible: [arnés portable](../tests/Rag.Portable.Recovery.Tests/README.md).


## Raíces ABL y copias Git existentes (contrato v2)

Con análisis de código, la exportación usa explícitamente `rag-portable-library/2`.
Sin código sigue usando v1; el respaldo legacy no cambia. Se conservan los espacios
`code-analysis`, sus perfiles, resultados, citas y catálogos `managed-code` compatibles.
También se admite un workspace de análisis independiente sin bibliotecas en su propio
estado. No se copian ni clonan los árboles de código, `.git`, remotos, credenciales o
dependencias: se registran las huellas de las raíces y el operador debe disponer de
copias autorizadas. El estado sí conserva su análisis y citas existentes.

`portable-preview` incluye `code.roots` (id, raíz original, commit si corresponde,
archivos/bytes/SHA-256 y ACL Windows) y los perfiles de `code.spaces`. Una copia Git
se identifica por el objeto commit y por todos los bytes locales fuera de `.git`,
incluidos archivos modificados o no versionados; no por la ruta ni por una URL remota.
No se solicitan ni registran URLs de remotos. Se exige coincidencia exacta de las ACL; no se traducen
SIDs ni se cambian permisos. Un clon con el mismo commit y bytes es la misma copia
según este contrato, sin afirmar identidad de un servidor Git.

Crear un JSON UTF-8 local con **exactamente** un destino existente por id del preview:

```json
[
  { "id": "ID_DE_LA_RAIZ_DEL_PREVIEW", "destination": "D:\\FuentesAutorizadas\\source" },
  { "id": "ID_DE_LA_OTRA_RAIZ_DEL_PREVIEW", "destination": "D:\\IncludesAutorizados" }
]
```

Son marcadores para sustituir por los IDs reales; no se generan IDs nuevos. El destino
de recuperación debe estar ausente y separado tanto de los orígenes como de las copias
externas. El mapa se comprueba de nuevo al restaurar y antes de publicar el destino:

```powershell
dotnet $cli pilot portable-check --package C:\Resguardos\portable.zip --destination D:\RAG-recuperado --sha256 SHA256 --root-map C:\Resguardos\roots.json
dotnet $cli pilot portable-restore --package C:\Resguardos\portable.zip --destination D:\RAG-recuperado --sha256 SHA256 --root-map C:\Resguardos\roots.json --offline-confirmed true
```

Raíz omitida, desconocida o inexistente; alias duplicado, raíces solapadas, escape,
enlace, commit/huellas/ACL distintos o perfil incompatible bloquean la operación.
No se escribe ni siquiera staging bajo una raíz original. Para fuentes administradas,
conservar los nombres de carpeta de primer nivel y un único ámbito destino por catálogo.
En el arranque usar `--managed-code-root` con ese ámbito físico autorizado y el `state`
recuperado. Las rutas anteriores no tienen que existir. No activar red ni cambiar la
identidad para arrancar. Si faltan dependencias locales, reponerlas por el flujo normal.

La ubicación de lectura es un enlace explícito **interno**, no un symlink: las
instantáneas y huellas de perfil conservan su identidad y PROPATH original, en el mismo
orden, junto con defines/codificación/versión. Se verifican también las raíces externas
del PROPATH absoluto. No se sustituye texto dentro del estado, ni se ejecuta AVM para
crear un perfil nuevo. La traza histórica sigue siendo de su sesión original; reubicar
sus fuentes no prueba una ejecución en destino.

Los análisis recuperados quedan en **solo lectura**, también desde Core/CLI; abrir
Código → Linaje y sus citas usa los bytes verificados de las raíces destino. Los
controles de acceso vigentes y la retirada de una fuente siguen aplicándose. Para
analizar una versión nueva hace falta capturar explícitamente un espacio nuevo: no se
reanuda un productor con las rutas antiguas ni se modifica la identidad histórica.
Las bibliotecas documentales separadas conservan sus funciones de escritura y permisos.

Límites: Windows/ACL verificadas; hasta 32 raíces, 128 espacios y 4.096 archivos/512 MiB
agregados de código para verificación, además del límite de manifiesto de 1 MiB.
Se verifica el conjunto completo en las lecturas recuperadas: no es un montaje para
corpus grandes o archivos mutables. Mantener las raíces sin escritores durante el
respaldo/restauración; un cambio posterior se rechaza al leer, no se oculta con caché.
No se admiten gitfiles/worktrees, catálogos remotos materializados, revisiones históricas
con bytes ya ausentes, uploads de código fuera del ámbito soportado, ni mezclar análisis
y catálogo documental en el mismo workspace. El preflight explica el bloqueo, en vez
de trasladar parcialmente esas áreas. Reexportar un análisis ya montado requiere un
corte nuevo explícito; este incremento no rebasa ese límite.

La reversión por recibo retira sólo el destino restaurado: no mueve ni borra las raíces
externas. Las credenciales se excluyen y deben aprovisionarse separadamente. El paquete
y su mapa deben quedar en almacenamiento local restringido al operador. Las huellas
comprueban integridad, no autentican al emisor. La prueba es de dos rutas del mismo
equipo: otro equipo físico, otros SIDs y runtimes siguen pendientes.

Prueba de código: [arnés de raíces ABL](../tests/Rag.Portable.Code.Tests/README.md).
