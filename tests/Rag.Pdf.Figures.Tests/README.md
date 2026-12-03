# Figuras disponibles y cobertura parcial

Requiere el Python Docling fijado ya instalado, .NET 10, Node y Edge. No instala paquetes, descarga modelos ni usa inferencia. La fixture es propia: un bitmap rojo y una máscara PDF azul sin bitmap decodificado por el parser nativo. No se debe sustituir la máscara por un mock para acreditar la reproducción real.

```powershell
PYTHON -B tests/Rag.Pdf.Figures.Tests/test_worker.py artifacts/figuras-python-nuevo
dotnet build tests/Rag.Pdf.Figures.Tests/Rag.Pdf.Figures.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Pdf.Figures.Tests/Release/net10.0/Rag.Pdf.Figures.Tests.dll artifacts/figuras-python-nuevo/synthetic-report.json artifacts/figuras-core-nuevo.json
```

El control real del parser se complementa con negativos aislados de versión/dependencias, conversión, procedencia ambigua, referencia de imagen fallida, píxeles, PNG individual, bytes de imágenes agregados, cantidad de figuras y serialización. No se modifica el runtime. Las máscaras sin referencia de imagen se registran como omisiones; una referencia existente que no devuelve imagen sigue siendo error. No se convierten omisiones en imágenes.

La opción `--authorized-trial-copy RUTA` permite contrastar una copia local expresamente autorizada. Su informe derivado se guarda sólo en la salida local privada `trial-report.private.json`; nunca debe añadirse a Git, enviarse a un servicio externo ni usarse como fixture pública. El tercer argumento opcional del control C# valida ese informe local. Usar siempre salidas nuevas: no se eliminan directorios existentes.

## Entrada Web real

Compilar primero `src/Rag.Web` y `src/Rag.Cli` en Release, sin cambiar el runtime de Docling. Después:

```powershell
node tests/Rag.Pdf.Figures.Tests/run.cjs artifacts/figuras-web-nuevo PYTHON
```

El arnés crea un estado SQLite de ensayo vacío mediante la CLI existente y usa la pantalla Documentos para subir/publicar la fixture. Edge instalado, con perfil propio, consulta desde Preguntar, comprueba los píxeles del bitmap rojo, abre la cita y verifica página física 1, rechazo de la región omitida y revocación del enlace de imagen. Un segundo PDF propio conserva la figura y cita de página 2. Los embeddings usan hashing sintético local, sin inferencia. Sólo escucha en loopback y cierra sus procesos. Las capturas del recorrido sintético quedan en la salida y deben inspeccionarse además de las aserciones del navegador.

Los argumentos opcionales finales `PDF_AUTORIZADO INFORME_LOCAL_PRIVADO` permiten una comprobación local adicional del mismo archivo que produjo el informe. No sustituyen el original por un PDF parecido ni omiten su validación de huella. Ese modo no guarda capturas de pantalla. Si la copia autorizada dejó de estar disponible, registrar el recorrido como no ejecutado y conservar el resultado previo del worker por separado.

## Contrato compatible y límites

El informe `/1` admite opcionalmente `omissions`: identidad de ocurrencia, página, región y motivo cerrado `bitmap-unavailable`. Los informes existentes sin ese campo siguen siendo válidos. Los objetos sin bitmap no son figuras, no reciben URL PNG ni se convierten en un recorte supuesto. Una preparación con omisiones queda `Partial`, incluso si no produjo ninguna figura; `Empty` se reserva para ausencia de figuras sin omisiones conocidas. La lectura no regenera el informe.

Se conservan 1 MiB de entrada, 64 páginas, 32 bitmaps, 4 millones de píxeles por bitmap, 1 MiB por PNG, 8 MiB agregados y 16 MiB de serialización. El recorrido total añade una cota explícita de 128 objetos gráficos entre disponibles y omitidos. Conversión incompleta, procedencia ambigua, versiones de dependencias distintas y referencia de imagen existente que no se puede resolver siguen fallando. Esto no añade OCR, interpretación semántica ni decodificación de todas las máscaras o gráficos vectoriales.
