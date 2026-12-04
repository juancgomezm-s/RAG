# Validación pendiente por equipo, entorno o insumo

Compendio de preparación; no autoriza cambios de producción, red, permisos,
credenciales o migraciones. Las pruebas aisladas no sustituyen el cierre físico.

| Frente | Lo comprobado en laboratorio/local | Qué falta y condición de cierre |
| --- | --- | --- |
| Recuperación portable | Bibliotecas legacy/SQLite, perfiles y figuras; raíces ABL mapeadas; catálogo Git e historial con copias locales verificadas, reinicio, permisos y reversión. | Otro equipo autorizado con la misma compilación Core, runtime y dependencias locales. Mapear copias Git existentes, comprobar commit/huellas y ACL/SIDs sin conceder permisos nuevos. Arrancar, consultar documento y Código, abrir citas/figura y negar un usuario no autorizado. Registrar tiempos y pérdida conocida del escenario; no usar RTO/RPO sintéticos como compromiso empresarial. |
| Identidad y secretos | Rechazos locales, referencias opacas conservadas, almacenes de credenciales excluidos. | Cuenta/política del destino y resolución autorizada de SIDs. Aprovisionar secretos fuera del paquete por el canal aprobado; comprobar revocación. No traducir ACL ni instalar confianza automáticamente. |
| MCP físico | STDIO y protocolo HTTP/TLS en arneses aislados, acceso lector y negativos. | Equipo cliente elegido, disponible y autorizado; cliente/version exactos, transporte compatible, nombre/SAN y cadena TLS válidos, credencial lectora y alcance de red explícito. initialize, tools/list, consulta con cita, anónimo/otro espacio/revocación. No confundir puente STDIO con transporte HTTP nativo. La prueba física desde ThinkPad quedó pendiente/pausada; no abrir red para sustituirla. |
| Windows Server2016 | Ensayos del instalador en Windows de desarrollo; componentes autocontenidos según recibos de cada ZIP. | SO y runtime compatibles comprobados en el equipo destino. Instalación limpia, dependencias nativas, documento con figura/cita, MCP y permisos. No está acreditada compatibilidad con Server2016 y no se instala allí desde este corte. |
| Fuente empresarial de fidelización | Contratos y flujo de saldo/origen/pedido con fixtures; distinción de cero, ausente, parcial, cambio de corte y caída. | Proveedor real de sólo lectura habilitado por el dueño, identidad inequívoca, permisos y un corte/version común con referencia independiente. Sports2000 no contiene ese dominio y no reemplaza la fuente de fidelización. No enviar nombres a inferencia ni activar un proveedor por defecto. |
| OpenEdge/conector | Laboratorio11.7/Sports2000 real de sólo lectura y puente de arquitectura conforme a sus recibos. | Driver/runtime/licencia y TLS del host destino, configuración y credenciales locales autorizadas, consulta permitida desde la aplicación y negativos. No trasladar bases ni credenciales del laboratorio ni inferir compatibilidad de otro entorno. |
| F2 representativa | Análisis estático y capturas nativas de laboratorio con contratos separados RUN/QryInfo, anclas y perfiles. | Corpus ABL representativo autorizado, PROPATH/defines/codificación/esquema efectivos y referencia independiente congelada. Un entorno PASOE/TAS aislado autorizado si corresponde al criterio. El material empresarial y su selección siguen siendo decisión del dueño/custodio; no se solicitan ni seleccionan aquí. F2 sigue sin aceptación. |
| Escala |15k documentos consultables con fixture y guardas; perfil pequeño de retención. |20k/50k sin acreditar. Necesita ventana con margen RAM/disco/tiempo y perfil comparable que demuestre el dominador antes de otra subida. No correr mientras comprometa Ollama; no atribuir tiempos de embeddings deterministas a modelos reales o calidad. |
| PDF/OCR | Texto nativo, citas/versiones y figuras con controles sintéticos y casos autorizados según recibos. | PDF escaneado y OCR requieren alcance/runtime explícitos y evidencia del corpus correspondiente. Una imagen visible o HTTP200 no acredita OCR ni extracción fiel de toda la guía. |

La evidencia y los límites concretos están en [recuperación portable](RECUPERACION_PORTABLE.md),
[MCP en otro equipo](MCP_OTRO_EQUIPO_20261202.md), [Administración/Consulta/MCP](ADMIN_CONSULTA_MCP.md),
[RUN de laboratorio](F2_RUN_LABORATORIO.md) y [capacidad medida](F7_H6_CAPACIDAD.md).
Los recibos locales no se publican con documentos, bases, trazas crudas, tokens o rutas
privadas. Antes de un ensayo físico: verificar el equipo y autorización, comprobar
preflight sin cambios, acordar el corte concreto y su reversión; detenerse ante un
bloqueo de acceso o dependencia, sin simular que se completó.
