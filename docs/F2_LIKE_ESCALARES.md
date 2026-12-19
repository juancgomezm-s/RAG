# F2: tipos escalares de FIELD LIKE y frontera de aceptación

El contraste sobre Main `a0ad9d1` reprodujo una limitación concreta: una
declaración `FIELD ... LIKE base.tabla.campo`, con catálogo único y perfil
completo, quedaba sin tipo para DECIMAL y DATE. La proyección anterior sólo
admitía INTEGER y CHARACTER escalares. No falló la extracción del destino:
faltaba admitir esos tipos en la dependencia de esquema.

`data-lineage/6` añade exclusivamente DECIMAL y DATE con EXTENT 0 explícito.
Conserva las guardas de perfil, ámbito, calificación, catálogo y autorización,
las citas de declaración/campo/catálogo y la incertidumbre sobre conexión
efectiva y ejecución. La declaración nunca se convierte en lectura de filas.
Los informes /1–/5 conservan su proyección exacta, incluidos los campos antes
no resueltos. Preparar un análisis nuevo es explícito; abrir Código no regenera
resultados históricos ni migra una biblioteca.

## Contraste independiente y reproducción

El launcher existente de [FIELD LIKE](../tests/Rag.Abl.FieldLike.Tests/README.md)
incorpora la opción `-ScalarTypes`. Usa una copia Sports2000 `-RO -1` y el AVM
11.7 fijado por huella. Captura primero los metadatos del diccionario y compara
después el buffer temporal por nombre, tipo y EXTENT, sin deducir identidad por
ordinal ni consultar filas de negocio. Price de OrderLine y OrderDate de Order
proporcionan el contraste DECIMAL/DATE; los nombres no forman parte del código
de producto. PREPROCESS/XREF/DEBUG-LIST son evidencia de compilación separada.

```powershell
./tests/Rag.Abl.FieldLike.Tests/Invoke-Native.ps1 -InstallationRoot '<OpenEdge11.7 autorizado>' -OutputDirectory '<salida absoluta nueva>' -ScalarTypes
dotnet build tests/Rag.Abl.FieldLike.Tests -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.FieldLike.Tests/Release/net10.0/Rag.IntegrationTests.dll '<Core nuevo>' '<raíz indicada en native-root.txt>'
```

La suite conserva el rojo anterior, contrasta el catálogo y las citas originales,
rechaza arrays/EXTENT desconocido, perfil incompleto, ambigüedad, otros tipos e
includes pendientes, y prueba reinicio e informes históricos. El arnés Web
existente permite `prepare-field-like '<Core>/native'`; imprime la carpeta
`native-browser` que se pasa a `edge`, sin modificar la instancia de trabajo.
Código → Linaje muestra los tipos candidatos, las citas y la ruta de esquema;
el lector sin permiso y la fuente retirada siguen rechazados.

## Qué detiene realmente F2

Se volvieron a cotejar el plan original y las 19 filas con `fase=F2`, cuyo
CSV conserva SHA-256
`3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44`.
La [matriz por ACE](F2_ESTADO_19_ACE.md) sigue siendo el dictamen: evidencia
insuficiente para aceptación, no diecinueve defectos demostrados del producto.

| Capa | Estado comprobable / siguiente condición |
| --- | --- |
| TEMP-TABLE LIKE | La expansión completa de campos del catálogo seleccionado ya existe. Mantiene nombre/tipo/EXTENT y campos locales, sin lectura física. No es un pendiente entero. Catálogo incompleto, conflicto u opciones fuera del subconjunto conservan incertidumbre. |
| FIELD LIKE | Este corte cierra DECIMAL/DATE escalares. Arrays, overrides y otros tipos siguen fuera de su contrato. No se expanden por parecido de nombre. |
| Includes/esquema | Existe procedencia por ocurrencia/perfil y puentes nominales acotados de retorno. Un include ausente, homónimo no resuelto o esquema no fijado sigue siendo una dependencia pendiente. No se ha demostrado expansión general de macros ni resolución dinámica global. |
| Semántica F2 | Reaching definitions, dispatch/handles, condiciones/excepciones/transacciones y descubrimiento de conceptos de negocio no están resueltos globalmente. El ciclo DES-012 tiene un dominio finito documentado, no convergencia semántica general. Se necesita un caso anotado del alcance aceptado para reproducir y cerrar cada hueco exigible. |
| Admisión y evaluación | Faltan D1–D4 acreditados para el ensayo de aceptación: módulo representativo autorizado, perfil efectivo, referencia independiente/custodia y protocolo acordado antes de medir. No se sustituyen por los ejemplos ajustados de laboratorio. |

El mínimo dato que debe aportar Juan es **el módulo/trámite autorizado y la
persona que conoce sus reglas**. El equipo prepara inventario, versión,
PROPATH/defines/encoding/esquema y preflight. Ese experto/custodio fija resultados
esperados: entradas, regla/condición/efecto/excepción/ámbito/vigencia y citas
originales, sin utilizar la salida del RAG como oráculo; reserva un recorte
distinto para confirmación. Después se acuerdan matching, mínimos, umbrales,
presupuesto y paradas con la [ficha existente](f2-admision/README.md). Los valores
numéricos no recuperados de D4 siguen vacíos: no hay una aprobación implícita.

Sports2000 y los fixtures propios permiten continuar ingeniería sin ese dato;
no acreditan por sí solos representatividad empresarial, custodia independiente
o F2 completa. TAS/PASOE sólo son dependencia si el alcance aceptado exige esa
ejecución; este corte no requiere instalar ni provisionar esos servicios.
