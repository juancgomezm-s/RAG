# XLSX local: subconjunto literal y citas

El flujo estándar es **Documentos → Añadir documentos → Subir archivos → Publicar → Preguntar**.
La fuente es el libro .xlsx original: no se transforma en CSV, PDF ni captura de pantalla.
No requiere Excel, Python ni una biblioteca comercial para interpretar el libro; usa ZIP/XML de .NET.

Cada fragmento es una fila de una hoja, con cabeceras de la fila 1, nombres de celda, tipos
y formato numérico guardado. La cita incluye hoja, parte OOXML, fila y rango; al abrirla se
verifica el hash del libro original y se reextrae la misma fila. Texto y metadatos usan los
permisos vigentes. No hay acceso nuevo, cálculos financieros, suma entre filas ni conversión
entre monedas o periodos. La moneda sólo se conoce si está explícita en la fuente.

## Contrato deliberadamente limitado

- .xlsx OOXML transicional sin cifrado: texto inline/compartido, número decimal almacenado y
  fecha ISO de día o número de fecha con formato admitido (calendarios Excel 1900/1904).
  Se conserva el número literal y el formato guardado; no se ejecuta ni reproduce todo
  el formato visual de Excel. El día inexistente 1900-02-29 se rechaza.
- Cabeceras textuales únicas en fila 1, desde A sin huecos. Las hojas deben ser visibles.
- Hasta 8 hojas, 64 columnas, 5.000 filas de datos en total; 1 MiB comprimido,
  128 partes, 2 MiB por parte, 8 MiB expandido. Se aplican también el presupuesto de
  fragmentos de la biblioteca (32 por documento en el perfil inicial), 8 KiB máximos
  por fila y el presupuesto de contexto. Excederlos rechaza el libro completo; no trunca.
- Una celda ausente se rotula «sin valor guardado». El cero numérico explícito permanece 0.
  Un mes sin fila no es un saldo cero.
- Fórmulas, incluso con resultado guardado, **no admitidas**: no se evalúan ni se confía
  en una caché potencialmente obsoleta. Tampoco .xls/.xlsm, macros, DTD/entidades XML,
  enlaces externos, hojas/filas ocultas, celdas combinadas, protección de hoja, imágenes,
  tablas/pivotes, formatos o estructuras no admitidos. Error explícito antes de publicar.
- Relaciones locales se resuelven sólo contra partes del ZIP admitidas, incluso las
  relativas a su raíz lógica: nunca contra rutas del equipo, URLs, red o procesos.
- Rechazar un archivo de un lote impide guardar todo ese lote. Una publicación fallida
  conserva la publicación previa; no se borra ni reindexa la biblioteca existente.
- Los formatos y hashes históricos CSV/DOCX/PDF se conservan. SQLite mantiene las citas
  históricas verificadas por publicación con ACL actual; legado conserva su rechazo
  explícito de una revisión no equivalente, sin sustituirla por la nueva.

Una biblioteca que ya contiene la nueva versión de extracción XLSX requiere una aplicación
que la entienda: un binario anterior falla cerrado. Para revertir ese uso, conservar y
restaurar el estado compatible verificado, atendiendo revocaciones posteriores; no basta
cambiar sólo el ejecutable.

## Regresión reproducible

Desde un checkout limpio con .NET 10; siempre salidas nuevas y datos sintéticos:

~~~powershell
dotnet run --project tests/Rag.Xlsx.Tests/Rag.Xlsx.Tests.csproj -c Release /p:IncludeBundledOmniIkRuntime=false -- artifacts/xlsx-core
~~~

El ensayo escribe finance.xlsx y formula.xlsx propios, compara tipos/celdas/fechas/monedas,
rechazos, publicación legacy/SQLite, reinicio, cita, versión y revocación. El proveedor es
determinista de prueba, sin red ni inferencia generativa. No acredita un motor contable.

Para probar el instalador extraído con Edge real y Node, sin .NET/Python del PATH:

~~~powershell
node tests/Rag.Xlsx.Tests/installer-ui.cjs '<carpeta extraída>' '<salida nueva>' '<SHA de producto de 40 caracteres>' artifacts/xlsx-core
~~~

No usa 5079 ni modifica modelos o datos reales. El instalador mantiene fuente, licencia e
inventario íntegros. Este soporte XLSX no explica ni evita la desaparición de RAG-source.zip
observada en la ThinkPad. Esa incidencia de destino debe diagnosticarse por separado sin
desactivar protecciones ni alterar el paquete para forzar su instalación.

