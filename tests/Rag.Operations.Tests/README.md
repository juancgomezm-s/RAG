# Operación y escala

Datos sintéticos, vectores de prueba y servidores locales de la propia prueba. Cada ejecución exige una salida nueva.

```powershell
dotnet build tests/Rag.Operations.Tests -c Release -p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Operations.Tests/Release/net10.0/Rag.IntegrationTests.dll <modo> <salida>
node --test tests/Rag.Operations.Tests/panel.test.cjs
```

| Modo | Qué comprueba |
| --- | --- |
| `suite` | Respaldo de más archivos y contenido que antes, restauración idéntica y paquetes alterados o cortados. |
| `mantenimiento` | Comprobación de la biblioteca con daños provocados, reconstrucción de los vectores, preguntas simultáneas y cancelación. |
| `panel` | Rutas de «Uso y mantenimiento», permisos, un trabajo a la vez y el ajuste de memoria. |
| `inventario` | El inventario en paralelo da lo mismo que leer los archivos de uno en uno, con carpetas al azar, enlaces y archivos ocupados. |
| `comprobantes` | Citas de publicaciones anteriores con más de mil documentos, cambio de modelo de vectores y comprobantes dañados. |

La pantalla en Edge necesita la aplicación publicada dentro de `artifacts`:

```powershell
dotnet publish src/Rag.Web -c Release -p:IncludeBundledOmniIkRuntime=false -o artifacts/operacion-app
node tests/Rag.Operations.Tests/edge.cjs <salida> artifacts/operacion-app
```

Publicar deja `release-info.json` en `artifacts/bin/Rag.Web/Release/net10.0/wwwroot`. Bórralo antes de ejecutar las pruebas de conectores: cambia la página de inicio.

## Ensayos largos

No forman parte de la validación habitual. Revisa antes el disco y la memoria libres.

- `volumen <salida> <documentos>` crea y publica la biblioteca; `volumen-abrir <salida>` la abre en otro proceso, pregunta, abre citas y publica dos cambios.
- `grande <salida> <archivos> <MiB> [aleatorio] [restaurar]` respalda un estado de ese tamaño. Con `aleatorio` el contenido no se comprime.
- `biblioteca <salida> <estado>` respalda una biblioteca creada con `volumen`.
