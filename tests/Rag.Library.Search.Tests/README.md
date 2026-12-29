# Búsqueda con memoria acotada

Datos sintéticos, sin Internet ni modelos. Cada ejecución exige una salida nueva.

```powershell
dotnet build tests/Rag.Library.Search.Tests -c Release -p:IncludeBundledOmniIkRuntime=false
```

| Argumentos | Qué hace |
| --- | --- |
| `<salida>` | Compara la búsqueda con una referencia que carga todos los vectores y revisa todas las coincidencias; prueba límites de memoria, copia ausente o dañada, solo lectura, concurrencia, publicación podada y cancelación |
| `<salida> build <fragmentos> <dimensiones>` | Crea una biblioteca del tamaño pedido |
| `<salida> measure new [MiB]` | Mide tiempos y memoria de la búsqueda con ese límite de vectores |
| `<salida> measure reference` | Mide la referencia, que necesita todos los vectores en memoria |

El ejecutable es `artifacts/bin/Rag.Library.Search.Tests/Release/net10.0/Rag.IntegrationTests.dll`. La huella que imprime `measure` debe coincidir entre límites y con la referencia.
