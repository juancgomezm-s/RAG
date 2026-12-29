# Memoria del equipo (bloque 5)

Lo que personas y agentes van aprendiendo de un proyecto, en un solo sitio: hallazgos, tareas y decisiones con sus evidencias. Se usa desde la pantalla «Memoria del equipo» y desde un cliente MCP como Claude Code o Codex. Es una información distinta de los documentos: no se mezcla con ellos ni aparece en sus búsquedas.

## Qué se guarda

| Dato | Contenido |
| --- | --- |
| Tipo y estado | Hallazgo (vigente, descartado), tarea (pendiente, en curso, hecha, descartada) o decisión (vigente, reemplazada) |
| Alcance | Proyecto, tema, componente o archivo |
| Texto | Título de hasta 200 caracteres y cuerpo de hasta 16.000 |
| Evidencias | Hasta 20: pasaje de un documento, código con líneas y commit, enlace o prueba con su resultado |
| Historia | Todas las revisiones, con autor, herramienta, fecha y motivo |

## Herramientas MCP

- **`consultar-contexto`** devuelve lo que se sabe de un proyecto y pone primero lo del archivo o componente indicado. Si se da un archivo, también trae lo de su componente y lo de todo el proyecto. Busca por texto, por tipo y por estado; `desdeCambio` trae solo lo nuevo, y `documentos` añade pasajes de la biblioteca que sirven como evidencia. Sin argumentos lista los proyectos.
- **`actualizar-contexto`** crea una entrada o cambia una existente. Solo la ven las credenciales con rol de contribuidor.

**Dos agentes a la vez.** Para cambiar una entrada hay que indicar la revisión que se leyó. Si otro la cambió antes, no se guarda nada: se recibe la versión actual y qué campos cambiaron, para combinar y repetir. Con `solicitud`, repetir una escritura tras un corte no la duplica.

## Permisos y procedencia

- Con cuentas, leer exige el rol de lector; anotar, el de contribuidor; borrar, el de administrador. El autor sale de la cuenta o de la credencial y no se puede firmar por otra persona.
- En acceso abierto, el autor es un nombre declarado y la pantalla lo dice.
- Una evidencia de documento se comprueba al guardarla y al leerla con los permisos de quien lee. Si el documento cambió o se retiró, se marca.
- Se rechazan textos que parecen contraseñas, claves o tokens. Es una ayuda, no una garantía: lo escrito lo lee todo el equipo.

## Dónde está

En `<estado>/team-memory.sqlite`, un archivo local que entra en el respaldo. Un binario anterior lo ignora. La pantalla descarga la memoria en Markdown. Al borrar una entrada se eliminan su historial y su texto del archivo, pero siguen en los respaldos hechos antes.

Rutas: `GET /api/team-memory`, `/entries`, `/entries/{id}` y `/export`; `POST /entries`, `/entries/{id}` y `/entries/{id}/erase`.

## Validación local

.NET 10 Release, datos sintéticos, sin GitHub Actions ni Internet.

| Comprobación | Resultado |
| --- | --- |
| Núcleo, HTTP y MCP, con cuentas y en acceso abierto. Incluye siete procesos que escriben a la vez (175 cambios, ninguno perdido) y un corte durante una escritura | 93 |
| Edge: alta, conflicto entre pantalla y agente, historial, búsqueda, teléfono | 14 |
| Presentación en Node | 2 |
| Regresión de producto, MCP y búsqueda web | 23, 38 y 72 |

## Límites

- `documentos` busca en la biblioteca documental. El análisis de código no se consulta desde aquí: una evidencia de código es una ruta con líneas y commit que se guarda como se escribió, sin comprobarla.
- La memoria es una por instancia y la leen todas las cuentas con acceso; no hay permisos por proyecto.
- No se ha probado con Claude Code y Codex conectados a la vez. Los dos agentes de la prueba son clientes del protocolo.
