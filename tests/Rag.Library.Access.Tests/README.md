# Contencion del acceso a bibliotecas

```powershell
dotnet build tests/Rag.Library.Access.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Library.Access.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/library-access-qa
```

Usa una salida nueva y solo crea documentos, vectores y bibliotecas sinteticos.
No arranca servicios, descarga modelos ni necesita datos de usuario.

El ensayo mantiene un handle real sobre `access.lock` y una barrera de
contencion del Core permite ordenar los actores sin sleeps en las pruebas.
Comprueba espera del escritor y del lector, revocacion comprobada despues
de adquirir el bloqueo, denegacion de cita directa, cancelacion, agotamiento
explicito de la espera, reapertura y biblioteca independiente sin cambios.
La prueba del bloqueo de productor conserva el rechazo inmediato.

Solo la adquisicion de `access.lock` espera hasta cinco segundos ante una
violacion de comparticion/bloqueo del sistema operativo. Se conserva el
protocolo FileShare existente, el modo de solo lectura y las verificaciones
de rutas; otros errores no se reintentan. El limite no garantiza espera
ilimitada ni una cuota de latencia y no modifica permisos o formatos.

El defecto se observo primero por las rutas reales de Documentos y Preguntar:
al registrar un lote SQLite, una pregunta sobre la publicacion anterior
recibia HTTP 409 por contencion del archivo de acceso. Esta regresion
comprueba el mecanismo que producia ese rechazo; las medidas de escala
requieren ademas el flujo de producto y su evidencia correspondiente.
# Registro por lote y lectores anteriores

El arnés también retiene el escaneo de fuente en una barrera explícita. La
publicación anterior debe responder mientras el productor conserva su lease de
sincronización. El escaneo no ocupa `access.lock`: éste protege sólo el commit,
que vuelve a comprobar mantenimiento y generación del trabajo. No se amplía el
plazo de cinco segundos ni se omiten comprobaciones de acceso.

Incluye revocación durante el escaneo, cancelación antes de confirmar el lote y
conservación de otra biblioteca. Las barreras y la señal de contención deciden
el orden, sin sleeps. La evidencia roja conserva el comportamiento anterior.
