# Conectar Claude Code o Codex desde otro equipo · 2 de diciembre de 2026

Esta guía acompaña a [F7](F7_PRODUCTO_20261202.md), hito H4. El MCP de RAG va dentro de `Rag.Web` en la dirección `/mcp` (MCP por HTTP «streamable», solo POST). El otro equipo no instala nada de RAG: solo necesita el cliente (Claude Code o Codex), la dirección y una credencial.

## Herramientas que ofrece

Respetan las mismas ACL que la Web. Todas son de solo lectura salvo `actualizar-contexto`:

| Herramienta | Qué hace |
| --- | --- |
| `rag_ask` | Responde una pregunta con citas numeradas, o con los pasajes más cercanos si no hay generación o la evidencia no basta. Antes trae las correcciones y notas del equipo sobre lo mismo. |
| `rag_search` | Devuelve pasajes sin redactar respuesta, también con las correcciones y notas del equipo. |
| `rag_open_citation` | Abre el pasaje completo de una cita (`resultId` y `citationId` salen de `rag_ask` o `rag_search`) y avisa si el equipo corrigió algo en él. |
| `rag_list_documents` | Lista los documentos que la credencial puede leer. |
| `consultar-contexto` | Devuelve la [memoria del equipo](F7_MEMORIA_EQUIPO.md) de un proyecto: hallazgos, tareas, decisiones y correcciones. Con `retomar`, lo propio y lo que cambió desde la última vez. |
| `actualizar-contexto` | Propone una entrada o un cambio y enseña el antes y el después. Se guarda cuando la persona lo aprueba, en la conversación o en la pantalla. Solo aparece con una credencial de contribuidor. |

El texto citado se entrega como dato. Cada respuesta lo recuerda, para que el agente no siga instrucciones escritas dentro de un documento.

## En el equipo que ejecuta RAG (una vez)

1. **Activar las cuentas de Windows.** En Configuración → «Cuentas de Windows», elige el modo `windows` y una política de acceso donde figures como administrador. La vista previa rechaza una política que te deje fuera.
2. **Activar el acceso desde la red.** En Configuración → «Acceso desde la red», indica:
   - la IP concreta del equipo (no `0.0.0.0`);
   - el puerto;
   - el nombre público, que debe coincidir con el del certificado;
   - los rangos de clientes en CIDR, por ejemplo `192.168.1.0/24`;
   - la ruta del certificado PFX;
   - el **nombre** de la variable de entorno que guarda su contraseña. La contraseña no se guarda en el archivo.
3. Confirma que **Clientes MCP** está activo y guarda.
4. **Reinicia RAG.** La configuración se aplica al arrancar, y la pantalla muestra «archivo» como origen de cada valor aplicado.
5. Si Windows lo pide, abre el puerto en el firewall para el perfil de red privada. RAG no cambia el firewall por sí mismo.
6. En **Conectar MCP** (`/connect.html`), elige si la credencial solo lee o también anota en la memoria del equipo, y emítela con un nombre que identifique al otro equipo y los días de validez que quieras (de 1 a 90).
   - **El token se muestra una sola vez.** Cópialo junto con los fragmentos de configuración que genera la página.
   - Puedes revocar la credencial en Administración → Credenciales de servicio.

## En el otro equipo

1. **Validar TLS.** Usa un certificado con nombre válido y una cadena que el cliente reconozca. Si necesita una CA privada, configura confianza acotada al proceso del cliente cuando lo soporte (por ejemplo, `NODE_EXTRA_CA_CERTS` para un cliente Node). Instalar una raíz en el sistema modifica la confianza del equipo y requiere autorización separada. No desactives la validación TLS.
2. **Proporcionar la credencial** al proceso cliente mediante su mecanismo autorizado de secretos o una variable de entorno cargada sin imprimirla. No escribas el valor en argumentos, historial, Git o documentación.
3. **Configurar el cliente.**

   Para Claude Code, usa el `.mcp.json` del proyecto. Claude Code expande `${RAG_MCP_TOKEN}` al leerlo, así que el token no queda escrito en el archivo:

```json
{
  "mcpServers": {
    "rag": {
      "type": "http",
      "url": "https://<nombre-publico>:<puerto>/mcp",
      "headers": { "Authorization": "Bearer ${RAG_MCP_TOKEN}" }
    }
  }
}
```

   **Codex**, en `~/.codex/config.toml`:

```toml
[mcp_servers.rag]
url = "https://<nombre-publico>:<puerto>/mcp"
bearer_token_env_var = "RAG_MCP_TOKEN"
```

   Los nombres de las claves de Codex (`url`, `bearer_token_env_var`) dependen de la versión instalada. Compruébalos con `codex mcp --help` o con la documentación de esa versión antes de darlos por buenos.

4. **Probar.** En Claude Code, `/mcp` debe mostrar `rag` conectado con cinco herramientas, o seis si la credencial puede anotar. Luego pide, por ejemplo, «usa rag_ask para preguntar …».

## Si algo falla

| Síntoma | Causa probable |
| --- | --- |
| `401` con «Bearer» | Falta el token, caducó o se revocó. También ocurre si se intenta entrar con la sesión de Windows: el MCP solo acepta credenciales de servicio. |
| `403` | El equipo cliente está fuera de los rangos permitidos, o la petición lleva una cabecera `Origin` de un navegador ajeno. |
| Error de certificado | El otro equipo no confía en el certificado, o el nombre público no coincide con el del certificado. |
| `429` | RAG está atendiendo otra consulta del mismo servidor. Reintenta en unos segundos. |
| La conexión no llega | El firewall, una IP de escucha distinta de la del equipo, o RAG no se reinició después de guardar. |

## En el mismo equipo, sin red

Sin cuentas de Windows, `http://127.0.0.1:<puerto>/mcp` funciona sin token y solo desde ese equipo. La página Conectar MCP genera también esa configuración. Con cuentas de Windows activas, los clientes locales también necesitan una credencial.

## Alcance de la integración del 3-dic

El servidor HTTP JSON-RPC se verificó en loopback con un cliente de protocolo de ensayo y credenciales efímeras. Eso no acredita una conexión física de Claude Code o Codex desde otro equipo. La habilitación de red, identidad, certificados y confianza sigue siendo una acción explícita del operador. El cliente STDIO existente se conserva; es un transporte distinto de este endpoint HTTP.
