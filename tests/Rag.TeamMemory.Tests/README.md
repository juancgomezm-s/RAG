# Memoria del equipo

Datos sintéticos y servidores locales de la propia prueba. Cada ejecución exige una salida nueva.

```powershell
dotnet build tests/Rag.TeamMemory.Tests -c Release -p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.TeamMemory.Tests/Release/net10.0/Rag.IntegrationTests.dll <salida>
node --test tests/Rag.TeamMemory.Tests/memory.test.cjs
```

El recorrido en Edge necesita la aplicación publicada dentro de `artifacts`:

```powershell
dotnet publish src/Rag.Web -c Release -p:IncludeBundledOmniIkRuntime=false -o artifacts/memoria-app
node tests/Rag.TeamMemory.Tests/edge.cjs <salida> artifacts/memoria-app
```

Publicar deja `release-info.json` en `artifacts/bin/Rag.Web/Release/net10.0/wwwroot`. Bórralo antes de ejecutar las pruebas de conectores: cambia la página de inicio.
