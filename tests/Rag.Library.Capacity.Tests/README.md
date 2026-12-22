# Biblioteca de mayor capacidad, primer corte F7-H6

Desde la raíz de Main, con .NET 10 y Node/Edge instalados. No instala modelos, drivers ni paquetes Python. Los directorios de salida deben ser nuevos. No usar estado ni fuente de trabajo.

```powershell
dotnet build tests/Rag.Library.Capacity.Tests/Rag.Library.Capacity.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Capacity.Tests/Release/net10.0/Rag.Library.Capacity.Tests.dll artifacts/capacity-core-nuevo
```

Publicar el ejecutable de prueba separado, sin generar instalador ni ZIP:

```powershell
dotnet publish src/Rag.Web/Rag.Web.csproj -c Release -r win-x64 --self-contained true -o artifacts/capacity-app-nueva -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
node tests/Rag.Library.Capacity.Tests/run.cjs artifacts/capacity-instalacion-nueva artifacts/capacity-app-nueva RUTA-ABSOLUTA-PYTHON-CON-DOCLING
```

El controlador acepta una app publicada solo bajo `artifacts` de este checkout, nunca la instalación del usuario. Ejecuta ese EXE, copia los workers propios a esa app y crea perfiles/estado/fuentes de ensayo independientes. Genera un PDF propio y 31 textos, declara 32 documentos totales y ocho por carga, publica 12, abre cita/figura correcta, reinicia sin override de almacenamiento, llega a 32 y rechaza el 33 desde UI y HTTP. No presenta HTTP como prueba visual: Edge instalado comprueba imagen decodificada y píxeles rojos. Todos los listeners usan loopback/puertos libres, nunca 5078/5079/5197. Los procesos se cierran en `finally` y se registran en `closed.json`.

`checks.json`, `result.json`, `edge-*/checks.json`, capturas y el rechazo HTTP son la evidencia. Los embeddings son sintéticos y locales; Docling es real pero ya estaba instalado. No es una instalación en otro equipo limpio ni una validación con biblioteca real. El control Core conserva el primer fallo si se detiene; usar salida nueva tras corregir una aserción. El arnés lee/verifica el sobre `formatVersion/sha256/payload` del estado, no edita el manifiesto.

El modo nuevo exige estado vacío y tiene un formato que necesita esta versión del lector. No hay una migración de datos existentes ni reversión automática. Ver [alcance y límites](../../docs/F7_H6_CAPACIDAD_BIBLIOTECA.md).

El argumento final `--mass-upload` del mismo ejecutor activa un recorrido focalizado sobre una biblioteca nueva con el almacenamiento SQLite por defecto. Selecciona 13 archivos TXT a la vez, simula la pérdida de respuesta después de guardar el segundo lote, reintenta con el mismo ID y verifica ausencia de duplicados, publicación y consulta del último documento. Los procesos propios se cierran igual que en el recorrido anterior.
