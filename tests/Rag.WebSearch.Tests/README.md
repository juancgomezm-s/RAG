# Búsqueda web de respaldo (F8-W)

Un servidor loopback de la prueba hace de SearXNG, Brave, Google y del servicio de embeddings. No se descargan modelos ni se sale a Internet. La aplicación se aloja dentro del proceso, con `ProductEndpoints`, el MCP HTTP y las conversaciones reales.

Desde la raíz del repositorio:

```powershell
dotnet build tests/Rag.WebSearch.Tests/Rag.WebSearch.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
node --test tests/Rag.WebSearch.Tests/web-search-ui.test.cjs
dotnet artifacts/bin/Rag.WebSearch.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/websearch-qa
```

El control C# hace 51 comprobaciones:

- **Validación de la configuración**, la misma en el arranque y en la pantalla.
- **Política de dominios y saneado** de los resultados.
- **SearXNG**:
  - consulta de respaldo y a petición;
  - fallos 500, 401, redirección no seguida, respuesta no JSON y respuesta vacía;
  - el resultado web persiste en la conversación y aparece en el MCP.
- **Mantenimiento «Búsqueda web»**:
  - estado y comprobación de variables por nombre, sin revelar valores;
  - la búsqueda de prueba.
- **Configuración guardada con Brave** y aplicada al reiniciar:
  - la clave va en la cabecera y nunca aparece en respuestas ni en el archivo;
  - `freshness`, `count` y `site:`;
  - un 401 se informa sin filtrar la clave.
- **Google**: `key`, `cx`, `dateRestrict`, `num` y `safe`.

La prueba Node cubre la vista de resultados web en Preguntar, la miniguía de Brave y la presentación de la búsqueda de prueba.

**Prueba real opcional.** Hace falta un SearXNG propio con JSON habilitado:

```powershell
$env:RAG_TEST_WEB_REAL_SEARXNG = 'http://127.0.0.1:8888/'
dotnet artifacts/bin/Rag.WebSearch.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/websearch-real
```

La prueba real añade dos comprobaciones: que hay resultados reales, y que todos son http(s) y excluyen el dominio indicado. Esa prueba sí sale a Internet a través del SearXNG. Brave y Google no se prueban contra el servicio real porque requieren claves.
