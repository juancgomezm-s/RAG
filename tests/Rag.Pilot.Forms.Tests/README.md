# Formularios F6: concurrencia, foco y borradores

Control con el `Program` real de Rag.Web y Edge instalado, en estado sintético nuevo.
El host sólo escucha loopback; el arnés escoge un puerto libre 5185–5193, nunca 5079/5197.
No usa biblioteca real, credenciales, modelos o ABL, ni invoca inferencia.
El perfil ficticio requerido por el host declara un endpoint local sin servidor;
ninguna operación de este recorrido llama inferencia.

```powershell
dotnet build src/Rag.Web/Rag.Web.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false
node tests/Rag.Pilot.Forms.Tests/run.cjs artifacts/pilot-forms-qa after
```

Requiere Node con WebSocket y Edge ya instalado. El directorio de salida debe ser nuevo.
Se necesita la aprobación normal del sandbox si restringe sockets loopback/Edge; una
denegación no debe eludirse. El arnés cierra sólo su servidor y perfil de navegador.
`before` es exclusivamente para reproducir el defecto en un checkout sin corrección de
c8bbe92 con esta carpeta de pruebas copiada; no es un criterio de éxito para el cliente corregido.

## Qué se comprueba

Desde `/pilot.html`, los botones reales se activan con Enter mediante eventos nativos.
Las solicitudes llegan al servidor y ejecutan validación/persistencia reales. El arnés
retiene sus cuerpos de respuesta con promesas y libera la segunda respuesta antes de
la primera, en ambos órdenes de envío. No inventa respuestas, estados HTTP ni éxitos.

- Errores de objetivos e incidentes no cambian un foco que el usuario ya movió.
- Cada resultado se anuncia en una región viva rotulada por su formulario.
- Sin otro movimiento de foco, el error vuelve al control que lo originó.
- Registrar un incidente mientras objetivos sigue pendiente conserva los mismos
  controles, su bloqueo, los borradores y el texto de un recorrido sin enviar.
- Una respuesta tardía tras ese refresco conserva el foco y los textos nuevos.
- Guardar sólo persiste la instantánea enviada. Las ediciones posteriores siguen
  visibles y se avisa que están pendientes; no se muestran como guardadas.
- Guardar objetivos y registrar/cerrar incidentes siguen persistiendo por sus rutas.
  El texto nuevo de incidente no se borra al confirmar un envío anterior.
- Un editor de resolución conserva texto y foco al refrescar otra sección; cancelar
  vuelve a su origen. Los recorridos conservan su registro y borradores ajenos.

El cambio está limitado al cliente `pilot.js`. Los controles de entrada se crean una vez;
los datos y listas se refrescan sin reconstruir formularios. Las respuestas conservan
su propio origen y época de foco; las lecturas antiguas de objetivos se descartan tras
un envío. Servidor, autorización y contratos de persistencia no cambian.

`checks.json`, capturas, respuestas entregadas en orden y metadatos de Edge acreditan el
recorrido. Las regiones ARIA y sus mutaciones se inspeccionan en navegador; esto no es
una comprobación de voz con NVDA/JAWS ni una aceptación de accesibilidad o de F6.
