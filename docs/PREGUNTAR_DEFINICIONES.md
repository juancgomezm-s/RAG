# Definiciones breves en Preguntar

La síntesis valida por separado cada afirmación y su cita literal. Después, sólo para una pregunta simple en español «¿Qué es X?» sobre una entidad de un término, la presentación puede reunir dos a cuatro afirmaciones de una misma evidencia en un párrafo. No cambia las afirmaciones, citas, originales, permisos ni el revisor de soporte; tampoco hace otra llamada al modelo.

El realizador conserva la definición copulativa y los predicados afirmativos `contiene`, `incluye`, `tiene`, `presenta` o `está formulada/formulado con` con sujeto nominal exactamente coincidente. Puede omitir ese sujeto repetido y coordinar los predicados; mantiene explícito el sujeto «Su presentación» cuando corresponde. Si una segunda afirmación repite literalmente la categoría y añade «en forma de», presenta esa frase más específica sin borrar ninguna afirmación ni su soporte. No sustituye prefijos en texto libre. Mantiene las palabras del predicado, la evidencia atómica y el orden. La puntuación de presentación no modifica el texto fuente.

Las negaciones, condiciones, atribuciones, citas textuales, otras entidades, formas no reconocidas y las preguntas que piden listas, procedimientos o comparaciones conservan su estructura. El modo multi-evidencia también la conserva. No se reescriben respuestas históricas. Esta cobertura limitada evita presentar una inferencia lingüística como un hecho nuevo.

## Comprobación reproducible

Con el SDK ya instalado:

```powershell
dotnet build tests/Rag.Ask.Relevance.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll NUEVA_CARPETA
dotnet artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll entity OTRA_CARPETA
```

La suite incluye casos de sujeto, negación, atribución, condición, lista, comparación, producto vecino y conservación de afirmaciones/citas. `native-definitions NUEVA_CARPETA PERFIL_GENERACION_LOCAL` es un control optativo con el proveedor local previamente configurado y fuente propia ficticia; no inicia ni descarga modelos. Sus vectores deterministas no prueban calidad semántica ni datos empresariales.
