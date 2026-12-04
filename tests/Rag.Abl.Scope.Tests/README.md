# Ámbito de ELSE FOR en métodos ABL

Regresión propia, sin código de terceros, base de datos, AVM, modelos o servicios.

```powershell
dotnet build tests/Rag.Abl.Scope.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.Scope.Tests/Release/net10.0/Rag.Abl.Scope.Tests.dll artifacts/abl-scope-check
```

El destino debe ser nuevo. El control comprueba `ELSE FOR EACH/FIRST/LAST`,
anidación y el método posterior. Mantiene los negativos de cierre explícito
incorrecto, cierre ausente y forma no soportada, y la distinción entre dos puntos
de miembro y de bloque. Incluye la regresión del `ELSE IF ... THEN DO` existente.
La estructura delimita ámbitos; no valida toda la sintaxis ABL ni evalúa guardas.

El defecto se midió al analizar como datos la clase pública
[Customers.cls de Consultingwerk](https://github.com/consultingwerk/RESTful-Samples/blob/5a46c9d1fd4954a6a137f9bd256bd18e59a1c7e9/Samples/Customer/Customers.cls),
cuya licencia del repositorio es MIT. La fixture de esta prueba es propia y no
redistribuye esa clase ni su configuración. El control externo y sus referencias
nativas permanecen en artefactos locales de ensayo, no en el repositorio público.

Este cambio sólo corrige la delimitación estructural: no resuelve imports,
despacho OO, rutas HTTP efectivas, `TEMP-TABLE LIKE`, opciones de serialización o
`BUFFER-COPY`, ni acredita lectura/escritura ejecutada. No altera contratos de
trazas ni promueve una copia de laboratorio a ejecución de la aplicación externa.
Los resultados parciales ya persistidos no se convierten automáticamente en
completos: se deben reanalizar por los controles de reintento/revisión existentes.
