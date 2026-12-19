# Benchmark público de puntos y último pedido

Implementación propia de un subconjunto documentado, con referencia congelada
antes del RAG. No necesita módulo ni revisor corporativo. No es una instalación
Odoo, un conector Odoo, ni aceptación general de F2/19 ACE.

## Fuente y frontera

* [Odoo 18, descuentos y fidelización](https://www.odoo.com/documentation/18.0/applications/sales/sales/products_prices/loyalty_discount.html):
  [documentación fijada](https://github.com/odoo/documentation/blob/6ca47260e08600b4a8d8ad3676b27d299c204ad5/content/applications/sales/sales/products_prices/loyalty_discount.rst),
  revisión `6ca47260e08600b4a8d8ad3676b27d299c204ad5`, Odoo SA y colaboradores,
  CC-BY-SA-4.0. Se comprueban blob Git y SHA-256 de los bytes descargados.
* [Implementación](https://github.com/odoo/odoo/blob/c15bbc7be570d80163bc73eb95ba89c00d17d3bf/addons/sale_loyalty/models/sale_order.py#L1238)
  y [pruebas oficiales](https://github.com/odoo/odoo/blob/c15bbc7be570d80163bc73eb95ba89c00d17d3bf/addons/sale_loyalty/tests/test_program_rules.py),
  revisión `c15bbc7be570d80163bc73eb95ba89c00d17d3bf`. El manifiesto del módulo
  declara LGPL-3. Odoo SA y colaboradores. Se revisan como datos; **no se ejecuta
  la suite oficial**: este ensayo no dispone de su entorno ORM/PostgreSQL.
* Puntos: ambos mínimos (cantidad e importe), importe con/sin impuestos y
  otorgamiento por pedido, unidad o moneda gastada. Un producto elegible A,
  resultados enteros, sin descuentos, conversiones, líneas de recompensa,
  redenciones, caducidad ni puntos divididos. No acredita esas otras reglas.
* Último pedido: Sports2000 instalado, copia local `-RO -1`, AVM 11.7.0.1388.
  Política **propia del benchmark**: cliente de laboratorio 1, fecha conocida,
  máximo `(OrderDate, OrderNum)`. No implica pagado/no cancelado ni es una regla
  de Odoo. El importe mostrado es `Qty*Price` nominal en USD del benchmark;
  no acredita total facturado, impuestos, descuentos ni moneda original.
* El puente entre las compras ficticias y ese pedido público de laboratorio es
  explícito. Sports2000 no tiene fidelización. Una búsqueda acotada de ejemplos
  públicos ABL de fidelización no identificó uno verificable; no demuestra que
  no exista. No se inventa un origen ABL para las reglas de Odoo.

Sólo receta propia, enlaces y atribución se versionan aquí. Fuentes externas,
catálogo, filas Sports2000 y referencias resultantes quedan en `artifacts/`
local, fuera de Git. No se incluyen base de datos ni binarios de terceros.

## Reproducción

Requisitos: Windows, SDK .NET 10, Python stdlib, Node con WebSocket y Edge.
La captura nativa requiere OpenEdge 11.7 autorizado y Sports2000 instalado; no
se instala ni descarga. Revisar `Invoke-Native.ps1` y el lanzador reutilizado
`Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1` antes de ejecutar. Nunca apuntar a
una base empresarial. Todos los directorios de salida deben ser nuevos.

```powershell
# No usa 5079 ni Ollama. Sustituir <salida-absoluta-nueva> y <raiz-native>.
./tests/Rag.PublicPoints.Benchmark/Invoke-Native.ps1 -InstallationRoot C:/Progressx86/OpenEdge -OutputDirectory <salida-absoluta-nueva>
# El comando anterior escribe native-root.txt; usar su ruta como <raiz-native>.
python tests/Rag.PublicPoints.Benchmark/capture.py artifacts/public-points-frozen <raiz-native>

dotnet build tests/Rag.PublicPoints.Benchmark -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.PublicPoints.Benchmark/Release/net10.0/Rag.IntegrationTests.dll verify artifacts/public-points-frozen artifacts/public-points-core
node tests/Rag.PublicPoints.Benchmark/edge.cjs artifacts/public-points-frozen artifacts/public-points-edge
python tests/Rag.PublicPoints.Benchmark/sealed_input_tests.py artifacts/public-points-frozen artifacts/public-points-integrity
```

La captura descarga sólo seis archivos de texto HTTPS desde revisiones fijadas
de repositorios primarios, con límite de 512 KiB por archivo. No ejecuta ese
código. Se contrastan dos programas ABL propios: selector ordenado y acumulador
independiente sin ese orden, más pedido ausente y empate en temp-table. Conserva
PREPROCESS, XREF, DEBUG-LIST, perfil y recibos de procesos cerrados. El perfil
fija PROPATH, encoding Latin1/Basic y esquema extraído por el AVM.

`capture.py` calcula la referencia con Python Decimal, sin importar RAG ni leer
sus resultados. Sella entradas crudas, referencia, fuente y esquema **antes** de
la ejecución. El productor C# recibe sólo entradas, reglas y filas crudas;
calcula los movimientos y selecciona el pedido sin abrir `expected.json`.
El comparador y el proceso Node sí leen la referencia. El sello local es una
comprobación de integridad del ensayo, no una firma de un tercero ni una defensa
contra quien pueda reemplazar conjuntamente datos y sello.

La regla de aprobación del benchmark es exactitud en todos los casos, identidad
y corte correctos, citas de las filas originales, rechazo sin concesión y ninguna
escritura física atribuida. Cualquier discrepancia falla; no se reajustan los
esperados tras ver resultados. No aplica los umbrales D4 propuestos para otro
alcance ni adjudica las siete dimensiones de descubrimiento de reglas.

## Entrada probada y límites

Edge propio abre la **Consulta existente** `/#consulta`, escribe la pregunta
completa por nombre y abre la cita de saldo. No se presenta como prueba de
`ask.html`, login de producción, inferencia o cliente físico remoto. Usa el
lector/dispatcher/catálogo/HTML reales sobre transporte HTTP controlado que
jamás abre sockets hacia el proveedor. El host QA es reducido y sólo loopback;
no configura fuentes reales. La guardia del producto para periodos 2000–2100
se mantiene: las fechas 1998 de Sports2000 se prueban por Consulta por nombre.

Casos: por pedido, moneda, unidad, cantidad insuficiente, importe insuficiente,
límite exacto, impuesto incluido/excluido, varios pedidos, ninguno y producto
ajeno. Cero documentado se distingue de lectura parcial/no disponible. Se
contrastan cambio de corte, procedencia incorrecta y alcance vacío/sin permiso.
El análisis ABL conserva cita archivo/línea y dependencia física estática de
Order, sin convertirla en ejecución observada o escritura.

El navegador y host propios se cierran al terminar. Conservar recibos y
capturas; retirar a Papelera únicamente las raíces de pruebas cerradas después
de conservar su evidencia. No deja worktree ni rama adicional.

Quedan separados: integración Odoo real, cobertura de sus reglas completas,
descubrimiento de esas reglas en ABL, TAS/PASOE y aceptación general F2.

## Resultado de referencia del 19-dic-2026

Congelado a `2026-12-19T21:25:32.865205+00:00`, antes del RAG. Los 11 saldos
esperados fueron `5, 200, 6, 0, 0, 7, 5, 0, 10, 0, 0`. En diez casos se enlaza
explícitamente el pedido de laboratorio `6055`, `1998-03-02`; el caso sin compras
y sin pedidos tiene cero declarado y ningún último pedido. El control de empate
de fecha elige `200` frente a `100` en una temp-table propia.

43 controles del lector/linaje y 38 de Edge pasaron; cinco alteraciones del
paquete/referencia se rechazaron antes de llamar al proveedor. La carpeta del
servidor Edge no contenía el archivo de respuestas esperadas. El error inicial
del ensayo era su identificador configurado de fuente: no coincidía con el
proveedor de prueba. Se corrigió el ensayo sin relajar la comprobación del
producto ni cambiar el oráculo. No hubo cambio de producto ni despliegue.
