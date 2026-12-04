# Recorridos visuales en Preguntar

Preguntar presenta los manifiestos publicados `visual-walkthrough/1` con pasos
ordenados, acción, condición, captura disponible y cita desplegable de la línea
original. No hace falta entrar en Herramientas avanzadas. Se reutilizan el contrato,
almacén de capturas y rutas de evidencia existentes; no hay un segundo menú ni
captura automática de sitios. La ingesta autorizada sigue en mantenimiento.

Una pregunta puede precisar aplicación, `rol operador` o `versión 2.0`. La selección
se realiza sobre las citas que recupera la búsqueda existente, con sus límites de
recuperación: no descubre un inventario completo de aplicaciones. Si recupera varias
variantes pertinentes y autorizadas, pide aclaración sin devolver sus citas. Si no
hay evidencia de la variante solicitada, no completa pasos ni toma una captura de
otra variante. Los documentos corrientes, PDF, Puntos y rutas MCP conservan su flujo.

El rol del manifiesto describe el recorrido: no autentica ni concede acceso. Las
audiencias y permisos vigentes de cada documento se aplican antes de recuperar texto,
informes, originales o PNG. Cada paso conserva aplicación/versión/rol del manifiesto,
SHA del documento, versión de contenido, línea, rango UTF-8 y huella de su cita.
Una captura ausente o rechazada deja el paso textual y un estado explícito. Una
transición sin verificar se identifica; las verificaciones sintéticas no se convierten
en observaciones de la aplicación real.

Los turnos nuevos guardan SHA y versión junto a sus citas. Al reabrir se contrastan
con el catálogo y acceso vigentes. Una revisión sustituida o retirada queda oculta
con un aviso; no se reemplaza por la nueva. El contrato de biblioteca sigue sin
conceder acceso histórico por conservar archivos. Las conversaciones antiguas sin
esas identidades se resuelven por evidencia exacta, con presupuesto de 128 citas
distintas por lectura; las restantes quedan no verificables. No hay migración de
sesiones ni bibliotecas. Los identificadores, rutas y textos de una cita denegada
no se devuelven en la lectura del turno.

El navegador comprueba identidad de fuente/versión y acepta imágenes y original
únicamente en sus rutas de evidencia del mismo origen. Una respuesta tardía no se
inserta en otra conversación. Una revocación impide lecturas posteriores; no borra
los píxeles que un navegador ya recibió.

Reproducción y alcance de QA: [prueba de recorridos](../tests/Rag.Ask.Walkthrough.Tests/README.md).
La cobertura sintética de este corte no acepta F2 ni acredita una aplicación privada,
un teléfono físico o captura nativa de sus transiciones.
