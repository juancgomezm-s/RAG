# Portadores literales en páginas PDF

Este corte conserva el vínculo entre una afirmación generada, su sujeto y una cláusula literal de la página nativa. No cambia prompts, modelos, formatos persistidos ni permisos. No agrega búsquedas ni un revisor de identidad. La revisión semántica ordinaria sigue siendo obligatoria; el vínculo no revierte un rechazo previo ni autoriza datos nuevos.

## Alcance

Workspace incorpora internamente la estructura de la página del recurso ya admitido. El vínculo fija corpus/snapshot/perfil, evidencia, hash de fuente, página y rangos UTF-8 de cláusula, sujeto, predicado, valor y alias, cuando corresponde. No se acepta desde JSON del cliente. El original permanece intacto; sólo se ofrece al examen final una cláusula literal incluida en el pasaje que ya recibió el generador. La cita y página originales no se sustituyen. La tupla interna no se añade a historiales antiguos; éstos conservan sus citas y extractos, sin reinterpretación retrospectiva.

La proyección es un subconjunto de lenguaje controlado español, no un analizador general de identidad. Para un sujeto nominal único y un atributo literal `contiene`/`no contiene`, admite una cláusula con portador explícito; dos sujetos explícitos que `contienen` o `comparten el ingrediente`; y un alias explícito de un salto (`es el nombre abreviado de` o `también se comercializa con el nombre`). Distingue la propiedad de presentación de la de ingrediente. Los nombres se comparan completos, con normalización Unicode y espacios, nunca por prefijo. Un encabezado repetido no se convierte en alias ni transmite propiedades.

Se exige página completa con bloques nativos y rangos consistentes. Fragmentos parciales, cláusulas abiertas/condicionales, alias no acreditados, ambigüedad o conflictos quedan sin vínculo. Un atributo literal PDF sin esa prueba se omite y conserva estado parcial; no se inventa una negación. La ausencia de estructura en extracción histórica tampoco acredita el atributo. Las categorías y otros formatos siguen sus controles existentes. No se promete resolver pluralidad de sujetos en una afirmación compuesta, alias entre páginas, propiedades implícitas, variantes dinámicas ni otras lenguas. Que el vínculo exista no garantiza que el modelo proponga el dato o que el verificador lo considere relevante.

## Reproducción

Desde la raíz, con SDK .NET 10 y paquetes del proyecto:

```powershell
dotnet build tests/Rag.Ask.Relevance.Tests -c Release
$test = 'artifacts/bin/Rag.Ask.Relevance.Tests/Release/net10.0/Rag.IntegrationTests.dll'
dotnet $test pdf-binding artifacts/prueba-portadores
dotnet $test pdf-context artifacts/prueba-contexto
python tests/Rag.Ask.Relevance.Tests/pdf-carrier-fixture.py artifacts/fixture-portadores
```

Para la prueba opt-in en Edge propio con Docling y un perfil local Ollama ya autorizado, sin descarga ni modificación del proveedor:

```powershell
node tests/Rag.Ask.Relevance.Tests/native-pdf-edge.cjs artifacts/edge-alias $perfilLocal artifacts/fixture-portadores/alias/catalog.pdf $pythonLocal workers/docling_pdf/extract.py artifacts/fixture-portadores/alias/expectation.json
```

El arnés levanta sólo un host efímero loopback, usa PDF propio y vectores deterministas de prueba, registra intercambios localmente y cierra host/navegador. No mide calidad de embeddings ni aceptación empresarial F2. Las expectativas de texto son controles del fixture; la suite Core fuerza además borradores inseguros para comprobar que un proveedor permisivo no transfiera el ingrediente exclusivo, negado o ambiguo. Los negativos incluyen versión/perfil/hash alterados, ausencia de estructura, cita fuera del contexto y rechazo/cancelación de la revisión semántica.
