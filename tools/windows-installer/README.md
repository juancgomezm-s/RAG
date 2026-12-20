# Instalador Windows x64

Código propio del instalador ya ensayado localmente, ahora integrado al repositorio y parametrizado por el commit de producto. No contiene bibliotecas, credenciales ni binarios.

Build-WindowsInstaller.ps1 requiere una copia autorizada del payload portátil de dependencias con su payload.json auditado y un directorio de salida nuevo. Verifica en origen cada hash antes de reutilizar solo Python/Docling y los avisos de terceros. Publica la Web autocontenida y el setup, copia el worker y el helper ODBC desde esta revisión, y genera manifiestos y ZIP SHA-256. No descarga modelos ni instala drivers o servicios. Las dependencias y sus licencias se conservan en el paquete, fuera de Git.

```powershell
./tools/windows-installer/Build-WindowsInstaller.ps1 -DependencyPayload $env:RAG_PORTABLE_DEPENDENCIES -OutputDirectory $env:RAG_INSTALLER_OUTPUT
```

La opción de build IncludeBundledOmniIkRuntime=false se usa solo en el instalador portátil: omite los assets nativos opcionales; el valor predeterminado permanece true para los builds habituales. El código de inferencia y los proveedores explícitos se mantienen. El kit abre Preguntar y el flujo Documentos → Añadir documentos → Subir archivos → Publicar, con un adaptador local de hashing autenticado rotulado como no semántico. El servidor elige el modo de recuperación sin exigir Léxica manual. No es un fixture de negocio ni sustituye datos faltantes.

El auxiliar OpenEdge se publica en app/workers/openedge_odbc/read.ps1. El proveedor solo se habilita si se suministra expresamente Data/config/openedge-odbc-host.json; requiere driver legítimo instalado, TLS y cuenta SELECT. No se incluye esa configuración ni se genera una cuenta o base. Probar el paquete extraído con Run-Sports2000.ps1 -PublishedAppDirectory <app-extraída> acredita esa copia del ejecutable y del helper, no los del checkout.

Los directorios de aplicación, configuración OpenEdge, helper y truststore deben tener escritura restringida al administrador del despliegue. No hay cambios automáticos de ACL, firewall ni confianza. No se declara compatibilidad con Windows Server 2016, que no se ha probado. No confundir una instalación limpia en perfil aislado de la Zephyrus con una máquina nueva.

El launcher exige identidad Windows y `Data/config/access-policy.json`. En datos nuevos
crea únicamente la concesión de administrador para el SID del instalador; conserva una
política existente y bloquea datos antiguos sin política. No crea cuentas ni contraseñas.
Un lector de producción requiere concesión explícita a su identidad, separada del propietario
administrativo inicial; la instalación por usuario y loopback no sustituyen esa validación.
El launcher usa `localhost` para el navegador y su prueba de salud; el listener sigue
en `127.0.0.1` y la URL numérica continúa admitida. Ver [SSO local y perfiles HTTPS](../../docs/SSO_LOCAL_Y_RED.md)
para diagnóstico sin cambiar políticas, límites del instalador y los parámetros
separados de casa, Tailscale y dominio. No se habilita red al instalar.
Los totales contables del smoke son valores explícitos de un CSV ficticio, no una agregación
financiera o síntesis validada. Ver las instrucciones de actualización/reversión del LEEME.


El LEEME distingue el ejecutable MCP STDIO y el endpoint HTTP /mcp de Web; el paquete no habilita red ni confianza TLS. Para QA usar una instalación y datos nuevos, un puerto diferente de 5078/5079 y los comandos --root/--data/--no-shortcuts documentados; no cambiar rutas del perfil o permisos del sistema. Las notas de rutas locales son diagnóstico y no una prueba de Server 2016.
