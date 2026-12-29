# Carga de documentos por HTTP y en Edge

- **HTTP**: `dotnet artifacts/bin/Rag.Library.Upload.Tests/Release/net10.0/Rag.IntegrationTests.dll <salida nueva>`. Usa las rutas reales de `Rag.Web`: permisos, límites, reanudación, conflictos y descarte.
- **Edge**: publica `Rag.Web` en una carpeta bajo `artifacts` y ejecuta `node tests/Rag.Library.Upload.Tests/edge.cjs <salida nueva> <app publicada>`. Detiene el servidor a mitad de una carga, recarga la página y continúa; también prueba carpeta arrastrada, pausa, conflictos y ancho de teléfono.
- **Lógica de la pantalla**: `node --test tests/Rag.F7.Product.Tests/document-upload.test.cjs`.

Todo es sintético, en loopback y con puertos libres. El recorrido de Edge cierra solo los procesos que abre.
