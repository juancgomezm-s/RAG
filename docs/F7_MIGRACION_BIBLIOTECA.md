# Administración: migración de una biblioteca legada

En **Administración → Mantenimientos → Almacenamiento de biblioteca** se puede revisar y migrar la biblioteca configurada en ese host. También se conserva el enlace `/admin.html#library-index-migration`. El operador debe tener habilitada su administración documental (`--manage-library true`); un host de consulta no se convierte en escritor por abrir esta pantalla.

Este corte admite el formato legado de ocho documentos y usa la conversión `MigrateDocumentLibraryToIndex` existente. El destino es `sqlite-index/1`, con los límites indexados ya establecidos. No modifica el perfil, vectores, originales, extracción, identificadores de publicación/cita, ACL, visibilidad pública ni audiencias. Sólo convierte la publicación guardada: los cambios aún no ingeridos de la carpeta no se publican. No arranca modelos, servicios ni una migración al iniciar.

## Recorrido

1. Revisar biblioteca, formato origen/destino, publicación, revisión de estado y conteos. La vista previa también verifica originales y extracciones. Presenta bloqueos sin rutas personales, contenido documental ni secretos.
2. Marcar la confirmación que identifica esa biblioteca y publicación, y aplicar. El servidor recalcula la vista previa: no acepta un destino, ruta, permisos ni estado suministrados por el cliente.
3. Comprobar el estado, recibo y huella del respaldo. Cerrar la solicitud no implica que el cambio no se haya confirmado: actualizar el estado antes de reintentar.
4. Para volver al formato legado, revisar una **nueva vista previa de reversión** y confirmarla. Se rechaza si hubo cambios posteriores de biblioteca: acceso, audiencias, contenido, mantenimiento, trabajo de publicación o publicación. Nunca se restablece una concesión revocada después de migrar.

Todas las rutas requieren administración actual de la biblioteca, incluidos los GET. Se conservan validación de origen, JSON estricto y puerta de operaciones existentes. Lectores, contribuidores y credenciales lectoras no pueden usarlas. No se añade ninguna operación MCP. La pantalla no permite elegir otra biblioteca fuera del ámbito configurado y autorizado; un operador abre el ámbito correspondiente para administrar otra.

## Integridad, respaldo y reversión

La vista previa se vincula a ID, estado completo de biblioteca, dependencias verificadas y **revisión del workspace**. Incluso un cambio intermedio que deja iguales los permisos invalida la confirmación anterior. En este primer corte, una escritura de otro ámbito del mismo workspace también puede exigir revisar la vista previa de nuevo; no se sobrescribe su trabajo.

Migración, vista previa y reversión comparten los bloqueos locales existentes de productor por biblioteca, sincronización y acceso. La publicación Web legada mantiene ahora la concesión de productor durante todo el recorrido, incluido el intervalo entre sincronización y visibilidad. Los productores de otros procesos quedan excluidos por los mismos archivos. La comparación de revisión y biblioteca se repite dentro del reemplazo atómico del estado.

Antes de convertir se escribe y verifica un **punto de recuperación lógico por biblioteca** en `document-library/migrations/GUID.json`, dentro del estado privado del host. Contiene el manifiesto/configuración anterior de esa biblioteca, paquetes de extracción y evidencia, índice legado, bytes de originales publicados y expedientes visuales existentes de esa publicación/versión. Se verifica su SHA-256 antes de cambiar el estado; recibo y nuevo almacenamiento se guardan juntos en el reemplazo atómico. La migración no borra las dependencias legadas ni poda publicaciones. No tiene pasos destructivos o cancelables después del cambio confirmado.

La reversión usa ese manifiesto anterior únicamente si coincide el estado convertido exacto y se verifican también originales, extracciones y expedientes visuales **retenidos**. Si faltan o cambiaron, se bloquea y requiere recuperación local; no sustituye archivos por conjetura. Un fallo antes del sello conserva el estado anterior. Una caída después del sello deja el recibo consultable al reiniciar, sin conversión automática ni replay ciego.

El punto de recuperación contiene datos y no está cifrado. Hereda la protección del directorio de estado: escritura limitada a los operadores autorizados, sin exponerlo por HTTP/MCP ni colocarlo en la carpeta de documentos. La huella detecta daño accidental; no autentica a un operador que ya puede modificar todo el estado y volver a sellarlo. No es un respaldo integral de la aplicación ni una restauración en otra máquina; configuración de host, credenciales y dependencias externas quedan fuera. No se usa la operación de respaldo integral con una declaración falsa de estar fuera de servicio: ésta mantiene su contrato offline.

Límites propios: hasta 64 MiB por punto, comprobados durante la reunión de originales, paquetes y figuras; hasta 128 archivos y 512 MiB en el historial local. Al alcanzar la cuota se bloquea, sin borrar respaldos automáticamente. El operador debe revisar su retención. Estos archivos cuentan también para el presupuesto de cualquier respaldo integral del estado.

## Compatibilidad y alcance pendiente

- Una biblioteca sin el nuevo recibo sigue leyendo su formato anterior. La conversión es explícita; no cambia otras bibliotecas.
- **Revertir almacenamiento requiere esta versión compatible del RAG.** El recibo se conserva también después de volver al formato legado. Binarios antiguos que rechazan campos desconocidos necesitan un respaldo integral consistente compatible antes de volver a usarlos; no borrar campos a mano.
- El modo intermedio `external-v1` queda bloqueado en esta pantalla; su migración por operador con los controles existentes es un frente separado.
- No se ofrece recuperación física desde el punto si desapareció el staging retenido, compactación/retención automática, migración de varias bibliotecas en una transacción ni promesa de escala empresarial. La recuperación integral sigue siendo el flujo local de F6.
- Los controles se ensayan sobre disco local y escritores que respetan los locks. No acreditan OneDrive, red, fallos eléctricos, otro equipo, datos empresariales o aceptación F2/F6/F7.

Pruebas reproducibles: [arnés de migración](../tests/Rag.Library.Migration.Tests/README.md). El recorrido Edge usa endpoints y JavaScript reales con estado propio, PDF propio, Docling ya instalado y embeddings deterministas. La autorización Windows/Bearer se comprueba aparte del host reducido local de Edge. No se modifica el servicio ni la biblioteca del usuario.
