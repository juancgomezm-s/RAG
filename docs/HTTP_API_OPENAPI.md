# Lecturas HTTP aprobadas desde OpenAPI

Este corte permite descubrir un contrato local, aprobar lecturas concretas y ejecutarlas con parámetros desde **Administración → Conectores → Servicios HTTP de lectura**. Reutiliza el catálogo versionado y `RemoteDataDispatcher`. No necesita inferencia ni entrega herramientas libres al modelo. No habilita ejecución desde Preguntar o MCP.

La [demostración estructurada de puntos por periodo](HTTP_API_PUNTOS_PERIODO.md) es una opción adicional de Preguntar, apagada por defecto, con mapeo del operador y concesiones propias de persona/red/sujeto. No expone las rutas administrativas al lector ni habilita herramientas HTTP generales en Preguntar o MCP.

Es un primer adaptador para servicios HTTP, incluidos los que pudieran estar respaldados por Memgraph. Sin la API real no acredita compatibilidad con su contrato, autenticación o reglas empresariales. Bolt directo requiere otro adaptador. No implica aceptación de F2.

## Configuración del operador

El servicio está deshabilitado por defecto. El operador añade `--http-api-host RUTA_CONFIG_LOCAL.json` al arranque habitual de la Web. Ese archivo vive fuera del repositorio y sus permisos de escritura, al igual que los del estado, deben quedar restringidos al administrador del despliegue. Ejemplo sin credenciales:

```json
{
  "sources": [
    {
      "id": "catalogo",
      "label": "Catálogo autorizado",
      "origin": "https://api.example.invalid/v1/",
      "allowedPathPrefixes": ["/products"],
      "allowLoopbackHttpFixture": false
    }
  ]
}
```

La URL base termina en `/`; `GET /products/{id}` se ejecutaría bajo `/v1/products/{id}`. El origen y los prefijos los fija el host, separados del documento importado. La interfaz no permite introducir destinos. `servers`, ejemplos y descripciones de OpenAPI no cambian ese origen. Cambiar la configuración requiere reiniciar el host y aprobar de nuevo cuando cambie su huella.

El conector exige HTTPS con la validación TLS normal, sin proxy ni redirecciones. No admite credenciales inline ni implementa autenticación del proveedor en este corte: operaciones que declaren seguridad se excluyen. No deben emplearse credenciales en parámetros. La excepción HTTP requiere simultáneamente `allowLoopbackHttpFixture: true`, un ID `fixture-*` y host exactamente `127.0.0.1`; la interfaz la identifica como ensayo ficticio. No habilita HTTP para una API real.

## Recorrido de Administración

1. Abrir **Administración → Conectores** y seleccionar un servicio previamente configurado por el operador.
2. Seleccionar un OpenAPI JSON local y pulsar **Previsualizar contrato**. No consulta el proveedor ni concede acceso. Muestra las operaciones candidatas, sus parámetros y las operaciones excluidas.
3. Marcar sólo las lecturas autorizadas, confirmar que son de lectura y pulsar **Aprobar lecturas seleccionadas**. GET por sí solo no demuestra ausencia de efectos: esta comprobación corresponde al administrador que conoce el servicio. Aprobar tampoco realiza una petición.
4. Elegir una lectura y completar sus parámetros. **Revisar parámetros** aún es local; **Leer servicio HTTP** realiza la petición explícita.
5. Revisar la respuesta y **Fuente y contrato**. La procedencia incluye servicio, plantilla de ruta, revisión del catálogo, huella del contrato, huella de respuesta y fecha UTC; no afirma que exista un corte consistente de datos, cobertura global o una relación empresarial.
6. **Revocar lecturas HTTP** invalida nuevas peticiones y descarta respuestas en vuelo cuando la autorización ya cambió al terminar el transporte. La revocación persiste tras reiniciar. Cambiar servicio, parámetros o archivo invalida los resultados y revisiones de la pantalla anterior.

Todas las rutas `/api/http-api/*`, incluso vista previa y lectura, requieren administrador según la autorización existente del servidor. Las peticiones POST también requieren JSON y el mismo `Origin`. Un lector o una credencial lectora no puede importar, aprobar ni ejecutar estas operaciones.

## Subconjunto y límites

Se admiten contratos JSON [OpenAPI 3.0.x](https://spec.openapis.org/oas/v3.0.3.html) y [3.1.x](https://spec.openapis.org/oas/v3.1.0.html), no un validador completo de esas especificaciones:

- Máximo 256 KiB de texto UTF-8, profundidad 24, 32 rutas y 64 operaciones. JSON con propiedades duplicadas se rechaza.
- Sólo GET candidato; parámetros escalares obligatorios `path`/`query` de texto, entero o booleano, hasta 8. No cuerpos, cabeceras arbitrarias, cookies, parámetros opcionales ni rutas dinámicas fuera de la plantilla aprobada. Las rutas deben tener segmentos seguros; `/` como operación raíz no está soportado.
- Referencias locales acotadas a `components/schemas` y `components/parameters`, hasta 8 saltos, sin ciclos. Referencias remotas se rechazan sin descargarlas.
- Sólo respuesta 200 `application/json`: objeto plano o array de objetos, hasta 16 campos escalares. Se excluyen las restricciones de esquema no soportadas, en vez de ignorarlas para aprobar una operación. No se admiten esquemas anidados, compuestos, formatos especiales o uniones nullable de 3.1.
- Cada lectura tiene límites fijos de 100 filas, 64 KiB, 5 segundos y 2 ejecuciones simultáneas por operación y proceso. No hay paginación automática, reintentos, compresión ni seguimiento de redirecciones. Un error no ejecuta una operación alternativa. Propiedades inesperadas o tipos incorrectos se rechazan; un dato ausente nunca se inventa como cero.

La huella del contrato corresponde al texto transmitido recodificado como UTF-8; no acredita los bytes físicos originales de un archivo con BOM u otra codificación. El estado conserva la selección aprobada actual, no el documento completo, sus ejemplos ni un historial consultable de catálogos. El sello SHA-256 detecta corrupción, no sustituye permisos de archivos ni autentica a quien puede escribirlos.

La aprobación se publica mediante exclusión de archivo entre procesos, revisión esperada y reemplazo atómico; una repetición exacta es idempotente. Una revisión obsoleta o una configuración cambiada requiere nueva revisión. Las respuestas se devuelven con procedencia y evento de auditoría en la petición; este corte no añade un almacén histórico de resultados ni registra sus parámetros o contenido.

## Verificación reproducible

Véase [el arnés de prueba](../tests/Rag.HttpApi.Tests/README.md). Se verificaron dos contratos diferentes con transporte controlado y dos servidores HTTP ficticios reales en loopback, desde la Web completa y Edge con perfil propio. Ninguna prueba acredita una conexión real a Memgraph, TLS del proveedor real, credenciales empresariales o calidad de una respuesta de negocio. Para habilitar un proveedor real faltan su contrato, origen, autorización y una validación de sólo lectura con el dueño de la API; no basta con que exista OpenAPI.
