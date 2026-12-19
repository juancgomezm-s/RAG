# Expediente F2: puntos y último pedido

**Actualización del 19-dic-2026:** Juan sustituyó el requisito de módulo y
revisor corporativos para este hito por un benchmark público determinista.
La [receta pública Odoo/Sports2000](../../../tests/Rag.PublicPoints.Benchmark/README.md)
fija fuentes, entradas y referencia antes del RAG; no requiere pedirle datos ni
experto de su empresa. No equivale a aceptación general F2/19 ACE.

El resto de esta ficha conserva el **alcance empresarial anterior**, que no
condiciona ese benchmark y no debe volver a solicitarse para ejecutarlo.

**Módulo elegido por Juan; admisión empresarial todavía incompleta.** Corte preparado el
19-dic-2026. Sólo datos y reglas de demostración propios. No hay aprobación D4,
experto/custodio identificado, referencia empresarial ni aceptación de los 19 ACE.
Se reutilizan [ficha y preflight](../README.md), sin otro importador o evaluador.

## Alcance disponible para probar ahora

| Recorrido existente | Qué demuestra / qué no unir |
| --- | --- |
| Consulta por nombre: `¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?` | Demo ficticio E001: saldo 1.300, movimientos +1.200/−200/+300, pedido P102. Citas independientes, identidad ambigua, corte/versiones y permisos. No calcula un período elegido ni acredita reglas de una empresa. |
| Preguntar → Puntos por periodo — demostración ficticia | Ámbito concedido por servidor, fechas UTC inclusivas, puntos ganados, último pedido pagado/no cancelado y corte declarado. Proveedor HTTP de laboratorio: no es Memgraph, Bolt o API empresarial. |
| Código/reglas F2 | La ficha conserva el requisito de módulo ABL representativo, perfil efectivo y referencia independiente. Una respuesta transaccional correcta no prueba descubrimiento de su regla en el código. |

Los dos demos son fuentes independientes. **E001 y person-a no se enlazan** por
parecido de nombre ni se mezclan sus cifras, pedidos, versiones o citas. La
pantalla por período no ofrece un selector `as-of`: la fuente devuelve su corte.
El ensayo cambia la instantánea sólo en el proveedor ficticio; no acredita una
consulta histórica de una API real ni aislamiento transaccional por una etiqueta.

## Ensayo reproducible

Desde el checkout canónico; directorios nuevos, .NET10/Node/Edge existentes:

```powershell
dotnet build tests/Rag.LoyaltyHttp.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.LoyaltyHttp.Tests/Release/net10.0/Rag.IntegrationTests.dll suite artifacts/puntos-periodo-core-nuevo
dotnet artifacts/bin/Rag.LoyaltyHttp.Tests/Release/net10.0/Rag.IntegrationTests.dll prepare artifacts/puntos-periodo-web-nuevo
dotnet artifacts/bin/Rag.LoyaltyHttp.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/puntos-periodo-web-nuevo

dotnet build tests/Rag.Points.Query.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Points.Query.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/puntos-nombre-core-nuevo
node tests/Rag.Points.Query.Tests/run-natural-variants.cjs artifacts/puntos-nombre-web-nuevo
```

El primer Edge usa la Web completa `/ask.html`, lector Windows y concesiones
sintéticas explícitas; el segundo usa la entrada normal Consulta con UI/lector
reales y host de escenarios reducido. Ambos son loopback/perfiles propios y
cierran sus procesos. No encender 5079 para reproducirlo. No cargar modelos ni
configurar una fuente real. Las instrucciones completas y límites están en
[período](../../../tests/Rag.LoyaltyHttp.Tests/README.md) y
[nombre](../../../tests/Rag.Points.Query.Tests/README.md).

La [fixture de corrección tardía](../../../tests/Rag.LoyaltyHttp.Tests/late-correction.fixture.json)
fija datos, reglas, fechas y respuestas esperadas literales **antes de ejecutar**:

| Período / corte ficticio | Resultado esperado |
| --- | --- |
| Enero; corte 1-feb | 25 puntos; último pedido elegible 20-ene |
| Mismo enero; corte 4-feb | 30 puntos; último elegible 12-ene: corrección de movimiento y cancelación registradas el 3-feb |
| Volver al corte 1-feb | 25 y 20-ene; no heredar valores del corte nuevo |
| 3–11 ene inclusive, corte 1-feb | 25 puntos; sin pedido elegible en esa ventana |
| Fuente completa con cero / fuente desconocida | Cero confirmado y ausencia declarada de pedido / valores desconocidos, nunca cero inventado |
| Sin concesión o permiso revocado | Sin cifras ni llamadas nuevas al proveedor; tampoco entrega una respuesta retenida tras revocación |

Cambiar datos no cambia por sí mismo la revisión del contrato. El resultado
conserva corte y hash de respuesta propios. La referencia de esta fixture es un
oráculo conocido de desarrollo, no una reserva ni una adjudicación independiente.
El proveedor contiene las reglas ficticias; el RAG valida y presenta su lectura
tipada. No se atribuye al generativo el cálculo o descubrimiento de esas reglas.

## Admisión que queda preparada

| D | Estado y responsabilidad |
| --- | --- |
| D1 | Elegido «puntos y último pedido»; falta identificar el módulo/versionado autorizado que lo implementa y acordar representatividad. El demo no lo sustituye. |
| D2 | El equipo captura perfil efectivo de ese módulo: versión, PROPATH ordenado, defines, encoding, esquema y fronteras. No importar `.pf`, secretos o datos corporativos por inferencia. |
| D3 | Falta experto/custodio. Debe fijar resultados y citas antes de ver salidas del RAG, con un recorte distinto para confirmación. Usar la [hoja existente](../referencia-custodio.template.csv). |
| D4 | [Nueva propuesta fechada, no aprobada](D4_PROPUESTA_20261219.md). No reconstruye el D4 perdido ni cambia las plantillas vacías o umbrales del producto. |

**Decisión mínima pendiente:** indicar la ruta/módulo autorizado y a la persona
que conoce las reglas. El equipo prepara los archivos, captura y ejecución; no
se pide que Juan escriba JSON o proporcione credenciales. Nadie ha sido contactado.
El experto debe decidir primero cómo se ganan/anulan/vencen puntos, período y
fecha de corte, pedido elegible, correcciones tardías, cobertura y permisos, sin
tomar las reglas ficticias de esta hoja como las de su empresa.
