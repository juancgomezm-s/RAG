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

El control de bibliotecas utiliza dos bibliotecas sintéticas reales de Core con un mismo proveedor local. Comprueba denegación antes de enviar la pregunta (automática, explícita, conversación y mantenimiento), conservación de las citas documentales, IDs exactos, lista vacía, persistencia/reinicio y permiso de administración. No consulta personas ni servicios externos.

Para verificar además el recorrido real en Edge instalado, con perfil temporal propio y capturas locales:

```powershell
dotnet artifacts/bin/Rag.WebSearch.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/websearch-library-edge --edge
```

Abre Preguntar y Configuración por sus rutas reales. Excluye la biblioteca, conserva sus citas locales, revisa y guarda su autorización; un host nuevo aplica ese mismo archivo y muestra resultados web separados. Cierra sus procesos. Esta prueba no activa MCP, LAN ni el servidor habitual, ni acredita un buscador real. El control histórico de 51 comprobaciones se amplía: la cifra efectiva queda en `result.json` y las verificaciones visuales en `edge-*/result.json`.

**Prueba real opcional.** Hace falta un SearXNG propio con JSON habilitado:

```powershell
$env:RAG_TEST_WEB_REAL_SEARXNG = 'http://127.0.0.1:8888/'
dotnet artifacts/bin/Rag.WebSearch.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/websearch-real
```

La prueba real añade dos comprobaciones: que hay resultados reales, y que todos son http(s) y excluyen el dominio indicado. Esa prueba sí sale a Internet a través del SearXNG. Brave y Google no se prueban contra el servicio real porque requieren claves.
