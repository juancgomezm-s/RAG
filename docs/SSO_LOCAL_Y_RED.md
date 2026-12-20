# Identidad Windows local y perfiles HTTPS separados

El launcher abre `http://localhost:<puerto>/`. El listener local sigue siendo
`127.0.0.1`; también se conserva su URL anterior. El servidor sólo admite el alias
literal `localhost` con ese puerto, conexión loopback y Origin coincidente cuando
se suministra. Rechaza otros nombres, puertos, orígenes cruzados y solicitudes
`same-site`/`cross-site`. Después normaliza internamente Host/Origin para las
guardas existentes. No redirige, resuelve DNS ni confía en Forwarded o cabeceras
de identidad. Windows Negotiate y las concesiones de SID no cambian.

## Diagnóstico y reversión local

La versión anterior rechazaba `Host: localhost:<puerto>` antes de autenticar: 403
vacío, sin desafío Negotiate. En la URL numérica se llegaba al desafío 401. Ese
403 no prueba fallo de contraseña ni política de dominio. El arreglo permite que
localhost llegue a SSPI; no convierte un rechazo de Windows en acceso autorizado.

En Windows, comprobar con el cliente SSPI de sistema, sin escribir contraseñas:

```powershell
curl.exe --ipv4 --noproxy "*" --negotiate -u : --silent --show-error --output NUL --write-out "%{http_code}" http://localhost:5080/api/product
```

Sin autenticación debe ser 401 con Negotiate; con identidad concedida, 200. Si
permanece 401, registrar sólo estado y etapa, nunca tokens, nombres o credenciales.
403 después de una identidad acreditada puede indicar falta de concesión; el
operador debe comprobar el SID sin reemplazar la política. Edge decide si envía
credenciales automáticamente según sus políticas y clasificación del sitio; no
se instala allowlist ni se modifica GPO. Un resultado local positivo no acredita
SSO en otro equipo administrado.

La salud del launcher conserva la URL y la negociación `localhost`, pero conecta
directamente a `127.0.0.1` por IPv4, igual que su listener. No usa DNS, proxy ni
otro destino/puerto, y mantiene el límite de dos segundos. Así evita que la espera
por IPv6 de un cliente que sólo encuentra listener IPv4 consuma ese presupuesto.
No sustituye Windows por un acceso anónimo ni cambia IPv6 del equipo.

Actualizar mediante el instalador de la revisión corregida, conservando Data y
`Data/config/access-policy.json`; la política existente no se reescribe. El
launcher anterior y la Web anterior forman una pareja de reversión: volver a
ambos, sin cambiar Data. La Web anterior seguirá usando la URL numérica y su
limitación. No se cambia la autenticación como mecanismo de recuperación.

## Qué existe para la red y qué no configura el instalador

`NetworkExposure` ya permite **un** listener HTTPS adicional ligado a una IP
concreta. Exige identidad Windows, certificado PFX vigente con clave privada,
contraseña por nombre de variable de entorno y de 1 a 16 CIDR permitidos. Valida
interfaz/puerto, TLS, IP de cliente, Host público y Origin. Los permisos de la
biblioteca siguen sujetos a SID; las cabeceras de usuario no son identidad. No
se confía en un proxy HTTP. El instalador no crea certificados, cuentas, SPN,
reglas de firewall, DNS, confianza, ni concede acceso al tailnet o dominio.

Administración → Configuración permite revisar el grupo «Acceso desde la red»;
sus valores se guardan en `<estado>/rag-settings.json` y requieren reinicio. El
launcher aporta `--identity windows` y la política existente; el overlay aplica
la red explícita validada. Mantener `network.enabled=false` hasta verificar los
parámetros. También existen los argumentos de host:

```text
--bind <IP_CONCRETA_AUTORIZADA> --bind-port <PUERTO_HTTPS>
--public-name <NOMBRE_DNS_DEL_CERTIFICADO>
--allowed-clients <IP_LECTOR_1/32,IP_LECTOR_2/32>
--https-certificate <PFX_LOCAL_PROTEGIDO>
--https-certificate-password-env <NOMBRE_VARIABLE>
--identity windows --access-policy <POLITICA_SID_EXISTENTE>
```

Es una plantilla, no un comando listo para ejecutar. El cliente debe validar la
cadena y el nombre SAN; el runtime sólo comprueba vigencia y clave al cargar el
PFX, no acredita que el nombre/cadena sean correctos para todos los clientes.
Proteger escritura del PFX/configuración y asegurar renovación; nunca poner la
contraseña en Git, argumentos, interfaz o recibos. El acceso al puerto debe estar
autorizado por el administrador del equipo. No hay permiso implícito por estar
en la misma Wi-Fi, red Tailscale o dominio.

| Perfil, uno por despliegue | Parámetros que deben confirmarse | Primera prueba real pendiente |
| --- | --- | --- |
| Casa | IP de la interfaz doméstica, nombre resoluble con certificado confiable, IP de cada lector, SID autorizado | Segundo Windows de casa → HTTPS con documento ficticio, identidad concedida y denegación de otra identidad/origen |
| Tailscale privado | IP Tailscale del host, nombre exacto `*.ts.net` y certificado aprobado, IP Tailscale concreta de cada lector, permisos del tailnet aprobados y SID | Segundo equipo verificado del tailnet → TLS directo al RAG; no Serve HTTP ni Funnel |
| Corporativo | Parámetros aprobados por TI: interfaz/subred o equipos, DNS/SAN/cadena, cuentas/grupos por SID, cuenta del proceso y SPN si se exige Kerberos | Cliente corporativo autorizado, paquete realmente negociado y denegaciones; no modificar GPO para conseguir el pase |

El runtime no combina tres interfaces/perfiles con una sola configuración. No
usar `0.0.0.0`, ni todo `100.64.0.0/10`, ni rangos amplios por comodidad. Para
habilitar varias interfaces simultáneas haría falta un corte explícito con
aislamiento y pruebas por perfil. Las ACL actuales son por identidad/espacio,
no una matriz distinta de roles por cada red.

Para Tailscale, la ruta reutilizable más pequeña es certificado autorizado en
PFX y TLS **directo** a su interfaz concreta, conservando la conexión SSPI.
`tailscale cert` puede emitir certificado y clave para el nombre del nodo, pero
su emisión/renovación y conversión segura a PFX requieren operación aprobada y
no las realiza el instalador. No se ha probado aquí el certificado del destino,
la disponibilidad del comando ni la conexión física. No se recomienda Serve
como proxy de Negotiate sin demostrar afinidad 1:1; sus cabeceras no sustituyen
a Windows ni a las concesiones del RAG.

Un celular o Windows ajeno al dominio no hereda la sesión del servidor: necesita
un mecanismo de autenticación admitido y autorizado. Este corte no crea un login
alternativo. Tampoco acredita Kerberos, SPN, protección extendida por CBT o una
política NTLM corporativa concreta; el middleware SSPI permanece sin cambios.

## Cobertura reproducible

```powershell
dotnet build tests/Rag.LocalSso.Tests/Rag.LocalSso.Tests.csproj -c Release /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.LocalSso.Tests/Release/net10.0/Rag.IntegrationTests.dll <SALIDA_NUEVA_ABSOLUTA> <Rag.Web.dll_ABSOLUTO> <tests/Rag.LocalSso.Tests/edge.cjs_ABSOLUTO> edge
```

El ensayo inicia y cierra el Program real en puerto loopback libre y prueba
Negotiate con el SID actual, origen de POST y negativos. Edge instalado usa
perfil desechable sin `auth-server-allowlist`, sin contraseña/token ni cambios de
políticas. El ensayo HTTPS usa otro listener efímero **loopback**, certificado
ficticio y raíz confiada sólo por el cliente en memoria; conserva validación TLS
de nombre y cadena. Prueba middleware Windows real y gate de red compartido,
no instalación de certificado ni acceso físico LAN/Tailscale/dominio. Retirar
después sus carpetas runtime y perfil de navegador; conservar sólo resultados
sanitizados y capturas sin identidad.

Fuentes de los requisitos externos: [Edge AuthServerAllowlist](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/authserverallowlist),
[Windows Authentication y afinidad de conexión](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/windowsauth),
[Tailscale cert y renovación](https://tailscale.com/docs/reference/tailscale-cli#cert),
[Serve y cabeceras de identidad](https://tailscale.com/docs/features/tailscale-serve).
