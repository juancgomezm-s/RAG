# Documentos grandes y cargas reanudables

Datos sintéticos, embeddings de prueba y sin Internet. Cada modo exige una salida nueva.

```powershell
dotnet build tests/Rag.Library.Large.Tests -c Release -p:IncludeBundledOmniIkRuntime=false
```

| Modo | Argumentos | Qué comprueba |
| --- | --- | --- |
| `documents` | `<salida>` | Publicación por partes, búsqueda, citas, interrupción del proceso, archivos ilegibles y vistas previas |
| `uploads` | `<salida>` | Sesiones de carga: cortes en cada punto, repetidos, conflictos, disco lleno, permisos y 2.000 archivos |
| `memory` | `<salida> [MiB]` | Memoria asignada y máxima al leer un archivo de cada formato |
| `pdf` | `<salida> <python-con-docling> <extract.py>` | PDF reales de hasta 300 páginas, por ventanas |
| `golden` | `<archivo> <carpeta>` | Huella de miles de extracciones pequeñas; el archivo debe ser igual con la versión anterior de `Rag.Core.dll` |

El ejecutable es `artifacts/bin/Rag.Library.Large.Tests/Release/net10.0/Rag.IntegrationTests.dll`.
