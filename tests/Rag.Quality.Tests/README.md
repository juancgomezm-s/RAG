# Calidad

Banco de preguntas y revisión de documentos, con textos ficticios, un modelo de prueba en este equipo y sin salir a la red. Cada ejecución exige una salida nueva.

```powershell
dotnet build tests/Rag.Quality.Tests -c Release -p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Quality.Tests/Release/net10.0/Rag.IntegrationTests.dll <modo> <salida>
node --test tests/Rag.Quality.Tests/quality.test.cjs
```

| Modo | Qué comprueba |
| --- | --- |
| `reglas` | Fechas de vigencia, documentos parecidos, qué cuenta como acierto, almacén, avisos aceptados y hora semanal con cambio de horario |
| `panel` | Permisos, mediciones con mejora y empeora, prioridad de las personas, cancelación, modelo caído, cada aviso, publicación durante la revisión y revisión semanal recuperada al abrir |

El recorrido en Edge necesita la aplicación publicada dentro de `artifacts`:

```powershell
dotnet publish src/Rag.Web -c Release -p:IncludeBundledOmniIkRuntime=false -o artifacts/calidad-app
node tests/Rag.Quality.Tests/edge.cjs <salida> artifacts/calidad-app
```

Publicar deja `release-info.json` en `artifacts/bin/Rag.Web/Release/net10.0/wwwroot`. Bórralo antes de ejecutar las pruebas de conectores: cambia la página de inicio.
