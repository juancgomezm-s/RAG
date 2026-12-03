# Disponibilidad de fidelización en Administración

Desde `/admin.html`, abrir **Fuente de fidelización**. Leer la pantalla sólo revisa la configuración. El botón **Verificar control sintético** aparece únicamente cuando el host conoce un control cerrado sin datos reales. La comprobación puntual no garantiza consultas futuras ni disponibilidad global.

- Sin fuente habilitada: deshabilitada, sin lecturas.
- Lector configurado sin sondeo seguro: cargada, sin verificar; no se ejecuta ninguna consulta, tampoco con POST explícito.
- Fixture SQLite privada: control ficticio cerrado; no se afirma corte externo.
- Transporte HTTP de ensayo en memoria: completo y mismo corte declarado, parcial, acceso rechazado (no distingue autenticación de autorización), caída/timeout o corte cambiado. Una respuesta recuperada reemplaza el estado anterior.

La API no recibe nombres, IDs, URLs, SQL ni secretos. Sólo devuelve estados y mensajes fijos sin registros, cifras, versiones del proveedor o excepciones. Requiere administrador, rechaza identidad de servicio, mantiene no-store y usa la protección de origen/JSON existente para el POST. No se amplían MCP ni los permisos de Consulta.

## Reproducir

Requiere .NET 10, Node con WebSocket y Edge instalado; perfiles temporales propios. Desde la raíz del checkout:

```powershell
dotnet build tests/Rag.Points.Readiness.Tests/Rag.Points.Readiness.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:ConcurrentBuild=false /p:IncludeBundledOmniIkRuntime=false /p:DebugType=none /p:DebugSymbols=false --nologo
node tests/Rag.Points.Readiness.Tests/run.cjs artifacts/readiness-qa
node tests/Rag.Points.Readiness.Tests/program.cjs artifacts/readiness-program-qa
```

Ejecutar los dos arneses en secuencia para no competir por puertos. El segundo arranca el Program real, primero sin fuente y luego con la fixture SQLite cerrada, y comprueba también que saldo y pedido no cambien tras el sondeo. Usar un directorio de evidencia nuevo. Sólo puertos de QA loopback 5185–5193; cada host y perfil Edge son propios y se cierran al terminar. Los selectores de fallos/permisos son exclusivamente del arnés; no existen en el producto. No se toca el servicio 5079. `core-checks.json`, `edge/checks.json`, `edge/result.json`, capturas y `closed.json` separan código/API de navegador real. La vista 390×844 es emulación, no prueba física en teléfono. Las autorizaciones se ejercitan con un principal sintético y el predicado administrativo inyectado; no se acreditan cuentas reales de Windows/AD.

## Requisito pendiente para una fuente real

El contrato actual `points-http/1` sólo ofrece lecturas transaccionales por persona y exige `isFictional=true`; abrir una sesión no comprueba conectividad. No se sondea un ID supuesto ni se habilita un proveedor empresarial. Para verificarlo de forma segura se requiere un contrato aprobado de metadatos/sondeo sin personas o un control sintético expresamente autorizado por ese proveedor, con alcance de permisos y garantía de corte definidos. Hasta entonces se informa **sin verificar**, no “lista”. No se cambian contratos de negocio ni se envían datos a inferencia.
