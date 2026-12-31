# Calidad de las consultas

Una pregunta sobre un producto no debe traer otro. Catálogo ficticio, vectores constantes, modelo simulado; sin Internet.

```powershell
dotnet build tests/Rag.Query.Quality.Tests -c Release -p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Query.Quality.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/calidad-nueva
```

| Parte | Qué comprueba |
| --- | --- |
| `Program.cs` | Peso de cada palabra, nombres de producto, acentos, enfoque y permisos. Cada pregunta se hace en los dos almacenes, que deben dar lo mismo |
| `SectionCases.cs` | Corte de Markdown por página y sección: tamaños, bloques de código, bytes exactos, codificaciones |
| `RereadCases.cs` | Una biblioteca ya publicada se vuelve a leer con el corte nuevo, se anuncia y no se repite |
| `WritingCases.cs` | Lo que lee el modelo que redacta y cómo se revisan sus afirmaciones |
| `AnswerCases.cs` | Fallos vistos con un modelo real, repetidos con uno simulado: «no se menciona», extractos mal copiados, citas dobles, respuestas cortadas, nombres inventados y temas que no están en los documentos |
| `SubjectCases.cs` | La palabra de la calle y la del documento («huesos» y «óseo») en los dos almacenes, y si un producto hace algo que su ficha no dice |
| `PriceCases.cs` | El precio de la respuesta es el del documento: sin una unidad que no le pone, con punto antes de los centavos, con aviso si se pidió por unidad y citado en la página que lo trae |

No mide si un modelo real redacta bien: eso depende del modelo y de los documentos de cada instalación.
