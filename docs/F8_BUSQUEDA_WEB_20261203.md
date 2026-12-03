# F8-W · Búsqueda web de respaldo

Cuando una pregunta no tiene respuesta en los documentos, el RAG puede consultar un buscador. Los resultados se muestran **aparte** de las fuentes documentales, numerados W1, W2…, con el aviso de que no proceden de los documentos ni tienen autoridad. No se sintetizan: el modelo no redacta con ellos.

## Cuándo se consulta la web

- **De respaldo.** Se consulta cuando no hubo respuesta y además se cumple una de estas condiciones:
  - no hubo citas;
  - el estado es «sin respuesta»;
  - la búsqueda léxica no encontró ninguna coincidencia. Esta condición hace falta porque la búsqueda híbrida siempre devuelve los pasajes más cercanos.
- **A petición.** El botón «Buscar también en la web» en Preguntar, o `"web": true` en `/api/ask` y en `/api/sessions/{id}/ask`.

Los resultados web llegan a la pantalla Preguntar, a `/api/ask`, a las conversaciones (guardados en el turno) y al MCP (`[W1] título — url`).

## Proveedores

| Proveedor | Tipo | Requisitos |
|---|---|---|
| `searxng` | Interno, en tu red | `--web-search-endpoint http://servidor:puerto/`. SearXNG debe tener habilitado el formato JSON (`search.formats: [html, json]`). No usa clave. |
| `brave` | Externo | Clave de la API de Brave Search en una variable de entorno: `--web-search-key-env BRAVE_SEARCH_API_KEY`. |
| `google` | Externo | Clave (`--web-search-key-env`) e identificador `cx` (`--web-search-engine-env`) en variables de entorno. |

**Aviso sobre Google.** Google anunció que la Custom Search JSON API está cerrada a clientes nuevos y que deja de funcionar el **1 de enero de 2027**. El adaptador sirve para proyectos existentes hasta esa fecha. Para uso continuado conviene SearXNG o Brave.

**Aviso sobre SearXNG.** SearXNG es interno porque la pregunta llega primero a tu servidor. Después la reenvía a los motores públicos que tenga activos, sin cookies ni identificación del usuario. Para que ninguna pregunta salga de la red, hay que dejar en `settings.yml` solo motores internos.

## Opciones de arranque

Las mismas opciones se pueden fijar en Configuración › Búsqueda web. Se guardan en `rag-settings.json` y se aplican al reiniciar.

```
--web-search searxng|brave|google
--web-search-endpoint URL                # opcional en brave/google
--web-search-key-env NOMBRE_VARIABLE     # brave y google
--web-search-engine-env NOMBRE_VARIABLE  # solo google (cx)
--web-search-allowed-domains a.com,b.org
--web-search-excluded-domains c.com
--web-search-freshness day|week|month|year
--web-search-max-results 1..10           # por defecto 5
```

El servidor **no arranca** si la configuración es inválida, y explica el motivo. Son inválidas, por ejemplo:

- una variable de clave no definida;
- `http` hacia un proveedor externo;
- un endpoint con credenciales;
- dominios a la vez permitidos y excluidos.

## Mantenimiento «Búsqueda web»

*Herramientas avanzadas › Mantenimientos › Búsqueda web* (`index.html#mantenimientos?tipo=busqueda-web`) es solo para administradores. Tiene tres partes:

- **Estado.** Indica si la búsqueda web está desactivada, activa o activa sin clave. Con un proveedor externo, también indica a qué host sale la pregunta.
- **Probar búsqueda.** `POST /api/web-search/test` hace una consulta real al proveedor configurado. No toca los documentos ni las conversaciones. Un 401 o 403 indica que la clave es incorrecta; un 429 indica que se alcanzó el límite o se agotó el crédito.
- **Miniguía de Brave.** Cada paso se marca cuando el servidor puede comprobarlo:
  1. Crear la cuenta y la clave en el [panel de Brave Search API](https://api-dashboard.search.brave.com/): plan «Search», sección «API Keys». Brave pide una tarjeta e incluye un crédito gratuito mensual. Comprueba los precios vigentes en el panel.
  2. Guardar la clave en una variable de entorno, nunca en la pantalla. Con la cuenta que ejecuta el RAG:
     `[Environment]::SetEnvironmentVariable('BRAVE_SEARCH_API_KEY', '<clave>', 'User')`
     Después hay que reiniciar el RAG. «Comprobar variable» (`GET /api/web-search?variable=NOMBRE`) dice si el servidor la ve, sin mostrar su valor. Rechaza lo que no parece un nombre de variable.
  3. Activar Brave en Configuración › Búsqueda web: vista previa, aplicar y reiniciar.
  4. Volver al mantenimiento y pulsar «Probar búsqueda».

## Garantías

- **Clave.** Solo se guarda el **nombre** de la variable de entorno, nunca el valor. Los errores de proveedor no incluyen la clave.
- **Peticiones.** No se siguen redirecciones; una respuesta 3xx se informa como error.
- **Límites.** Tiempo máximo de 10 s y respuesta máxima de 2 MiB. La pregunta se recorta a 400 caracteres. El proxy del sistema solo se usa con proveedores externos.
- **Resultados.** Se tratan como datos no confiables:
  - solo se aceptan enlaces `http(s)`;
  - se quitan los duplicados;
  - se elimina el HTML y se acotan las longitudes;
  - se aplica la política de dominios, que también cubre los subdominios.
- **Enlaces en pantalla.** Se abren con `rel="noopener noreferrer nofollow"`.
- **Dominios permitidos.** Si hay 5 o menos, se añaden a la consulta como `site:`, y los resultados se vuelven a filtrar a la vuelta.

## Límites conocidos

- **Sin síntesis.** Los resultados web se listan; el modelo no redacta con ellos.
- **Ámbito por biblioteca.** En Administración → Configuración → Búsqueda web se puede activar «Limitar la búsqueda web a bibliotecas autorizadas» y escribir sus IDs exactos. La biblioteca actual se muestra como ayuda. Con la restricción activada y la lista vacía, ninguna biblioteca consulta el proveedor. Incluye SearXNG, las peticiones explícitas, las conversaciones y la prueba de Mantenimientos. La búsqueda documental y sus permisos siguen independientes.

La vista previa muestra el cambio de bibliotecas antes de guardar; se aplica al reiniciar. Los archivos anteriores sin `web.allowedLibraries` conservan el permiso global existente: no se activan proveedores ni se alteran preferencias al actualizar. Una lista explícita usa `"allowedLibraries": ["manuales-publicos"]`; `[]` bloquea todas. Son como máximo 32 IDs distintos, sensibles a mayúsculas, sin comodines. No implica permisos de lectura: las ACL siguen siendo obligatorias.

El host puede fijarlo con `--web-search-libraries manuales-publicos,soporte` o `--web-search-libraries '[]'`. Como las demás opciones de arranque del grupo, prevalece sobre la configuración guardada y la pantalla muestra que lo controla el host. Un contexto sin una biblioteca identificada no queda autorizado por una lista explícita; el modo federado necesita una decisión específica antes de consultar la web.

## Pruebas

Ver [tests/Rag.WebSearch.Tests/README.md](../tests/Rag.WebSearch.Tests/README.md).
