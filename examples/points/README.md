# Candidato de Puntos con fuentes

Corte del RAG propio sobre SQLite ficticio en memoria. Saldo, movimientos y último pedido con citas por fila/columna y huella de consulta. Fuente y datos etiquetados como ficticios. No se atribuye causalidad al último pedido.

Requiere .NET 10 y la dependencia Microsoft.Data.Sqlite ya declarada por el proyecto (10.0.12). Desde esta carpeta:

```powershell
dotnet build tests/PointsWebCheck/PointsWebCheck.csproj -c Release -m:1
dotnet artifacts/bin/PointsWebCheck/Release/net10.0/PointsWebCheck.dll ./test-results-new ./src/Rag.Web/wwwroot
dotnet artifacts/bin/Rag.Web/Release/net10.0/Rag.Web.dll --fixture points --port 5192
```

La carpeta de resultados debe ser nueva. Abrir http://127.0.0.1:5192/ → Puntos (ejemplo ficticio). Sin `--fixture points`, las rutas de negocio no se habilitan. El host mínimo escucha solo loopback y no admite configuración de fuentes externas. Ctrl+C cierra únicamente este proceso.

## Flujo

- Consultar un identificador: E001 tiene 1300 puntos y pedido P102; E003 tiene cero documentado; E004 existe sin saldo conocido; E999 no existe en esta fuente (404).
- Filtrar el texto de origen: `canje` muestra el movimiento -200 con sus citas. Saldo y último pedido no cambian con el filtro.
- Desglose: 1500 sumados − 200 descontados = 1300 netos, con citas. Falta de movimientos no se convierte en cero.
- Preguntar por saldo, origen, último pedido o los tres: el formulario muestra las cuatro preguntas reconocidas. Tolera tildes, espacios, mayúsculas y puntuación. Las preguntas fuera de ese alcance abstienen con 422; no es interpretación general de lenguaje natural.
- Fuente caída: estado 503, sin hechos previos. Solo se provoca en el ensayo cerrando su propia fixture; no existe un endpoint público de fallo.

## Pruebas y límites

La suite de handlers ASP.NET en proceso cubre cifras, citas, cero/ausencia/fallo, autorización, cancelación, selección, filtro, desglose y respuesta de negocio. Incluye barreras deterministas de entrega tardía E001 después de E004. Ese caso demuestra aislamiento de documentos en servidor, no descarte del navegador.

Este host mínimo conserva las páginas, handlers, lector y contratos evaluados del candidato; no incluye el resto de la plataforma, motores nativos, modelos, datos corporativos ni binarios. El ensayo de publicación recompila este corte y ejecuta su suite antes del commit. La validación real de navegador sigue pendiente de un entorno con conectividad loopback permitida.

F2 permanece abierto; corpus ABL autorizado, PROPATH efectivo y referencia independiente son requisitos separados. No se modificó ni desplegó la instancia activa 5079.

Validación de este corte autónomo: build Release limpio en 48,71 s (cero errores/advertencias), suite 45/45. El primer restore no pudo consultar NuGet por conectividad (NU1900); se restauraron los paquetes existentes desde caché con la configuración local sin fuentes. No se realizó auditoría online de dependencias. El host mínimo fue compilado; el ensayo ejecutó sus handlers en proceso, sin servidor HTTP ni navegador. Resultados en validation/.
