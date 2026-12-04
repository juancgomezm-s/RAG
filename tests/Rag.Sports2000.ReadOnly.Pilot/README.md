# Piloto local de ejemplos Sports2000

Control opcional de ingeniería, no aceptación F2. Requiere Windows, PowerShell 7 y la instalación existente OpenEdge 11.7.0.1388 con compilador/licencia y Sports2000. El script fija la huella del AVM comprobado; rechaza otro binario. No instala componentes, inicia brokers ni usa TAS/PASOE.

Se construyen programas propios de ensayo, inspirados únicamente en las relaciones Customer → Order → OrderLine documentadas por Progress: [Usage of labels](https://docs.progress.com/bundle/openedge-abl-error-handling/page/Usage-of-labels.html) y [DEBUGGER system handle](https://documentation.progress.com/output/ua/OpenEdge_latest/pdsoe/PLUGINS_ROOT/com.openedge.pdt.langref.help/rfi1424919908934.html). **No se ejecutan esos ejemplos literalmente:** el primero escribe datos y el segundo activa el depurador. Las páginas actuales no sustituyen comprobar el código y nombres contra 11.7.

```powershell
$lab = Join-Path ([IO.Path]::GetTempPath()) ('rag-sports-examples-' + [Guid]::NewGuid().ToString('N'))
./tests/Rag.Sports2000.ReadOnly.Pilot/Invoke-Lab.ps1 -Root $lab -InstallationRoot $env:DLC
```

`DLC` debe señalar explícitamente la instalación autorizada local, no un archivo de conexiones. El destino debe ser nuevo, hijo directo de Temp. Se copia exclusivamente Sports2000 instalado mediante `procopy`. Todas las sesiones de compilación/lectura conectan **sólo esa copia con `-RO -1`**, usando INI/PF de ensayo y entorno Progress explícitos. Cada hijo tiene tope de 30 segundos y cierre en `finally`. Sólo se terminan procesos propios.

Casos:

- `main.p` incluye `selection.i`, llama a `static-orders.p` y después usa `RUN VALUE(cTarget)`. Dos selectores ficticios conservan el mismo PROPATH, eligiendo `dynamic-lines.p` o `dynamic-empty.p`.
- La primera ruta cuenta pedidos del cliente de control y sus líneas; la segunda cuenta un conjunto vacío definido por predicado. `reference.p` contrasta ambos mediante consultas directas separadas, sin fachada, include ni llamada a esos procedimientos. Lee también nombres/tipos desde `_File/_Field`.
- Compilación, XREF, PREPROCESS, DEBUG-LIST y r-code quedan separados de las ejecuciones observadas. El include se contrasta con XREF/PREPROCESS. Los parámetros son selectores de prueba, nunca datos de una persona real.
- `probe.r` produce una captura QryInfo de una sola consulta dinámica a Order con cierre. Los contadores ABL y servidor se conservan separados; no significan lecturas físicas ni escritura.

Se conservan `receipt.json`, argumentos efectivos sin secretos, PIDs/cierre, huellas de fuentes/salidas, trazas y referencia en la raíz local. No copiar esa raíz a Git, bibliotecas de usuario, instaladores ni publicaciones. El repositorio contiene sólo el generador propio; no contiene base, registros, r-code, trazas ni rutas personales. Los números concretos dependen de la copia instalada: el criterio es la igualdad con la referencia directa, no cifras prefijadas.

## Contraste con el RAG

El control local del corte de publicación durable comprobó Core y la Web desde Preguntar y Código → Linaje, con estado desechable. Preguntar leyó una ficha documental del resultado medido con cita; **no** es una consulta transaccional a Sports2000 ni generación por LLM. El vectorizador de esa biblioteca de ensayo fue determinista y no acredita calidad semántica.

Límites medidos del producto: la dinámica cuya asignación está en el include permanece desconocida en el mapa básico. El importador RUN actual `abl-runtime-observations/1` exige marcadores de sesión **sin BD** y rechaza honestamente esta captura conectada; no cambiar esos marcadores para admitirla. Además, la línea nativa expandida necesita correspondencia con PREPROCESS/DEBUG-LIST antes de citarla como línea original. QryInfo tiene un contrato separado que sí admite laboratorio, con hash, anclas y revisión. Sin contexto efectivo compatible y vínculo de mapa no se adjudica una base por el nombre de tabla.

Las relaciones, llamadas y contadores de este piloto no demuestran reglas empresariales, permisos de una aplicación, cobertura del corpus, referencia bajo custodia independiente ni paridad TAS/PASOE. Un oráculo separado del programa no equivale a independencia de revisor. La matriz de admisión y sus umbrales siguen pendientes de su expediente; este script no decide criterios.
