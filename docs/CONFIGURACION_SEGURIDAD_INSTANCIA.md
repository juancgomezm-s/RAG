# Configuración de seguridad de la instancia

El asistente de Windows `Rag.Setup.Windows` prepara los archivos de configuración y el lanzador de una instancia. La selección se aplica al reiniciar el servidor; el asistente no modifica el firewall ni reinicia servicios.

El modo **sin cuentas ni seguridad** habilita consulta, alimentación y administración sin credenciales. Cualquier persona que alcance el servidor podrá utilizarlas. Puede elegirse escucha de red HTTP, sin certificado; exponerlo en una red hace accesibles también los datos y las operaciones de modificación.

El archivo de configuración para este modo contiene:

```json
{ "version": "instance-security/1", "mode": "open" }
```

Se indica con `--security-config RUTA`. El puerto local se especifica con `--port`; para añadir escucha en red se usan `--bind DIRECCION --bind-port PUERTO`, con un puerto distinto. El asistente genera estas opciones. La configuración admite además modo local sin cuentas y modo Windows con una política de acceso. Las cuentas propias de la aplicación están pendientes; no se deben confundir con cuentas Windows.
