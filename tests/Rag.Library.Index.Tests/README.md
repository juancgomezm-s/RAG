# Índice SQLite y compatibilidad documental

Usar directorios nuevos de ensayo. El arnés no instala dependencias ni debe recibir una biblioteca de trabajo.

```powershell
dotnet build tests/Rag.Library.Index.Tests/Rag.Library.Index.Tests.csproj -c Release -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
$env:RAG_TEST_INDEX_DOCS = '0'
$env:RAG_TEST_LIFECYCLE_DOCS = '0'
dotnet artifacts/bin/Rag.Library.Index.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/index-qa-nuevo
```

Por defecto se ejecutan corrección, ciclo de vida y paridad de primera cita. Para repetir sólo esta última:

```powershell
$env:RAG_TEST_FIRST_CITATION_ONLY = '1'
dotnet artifacts/bin/Rag.Library.Index.Tests/Release/net10.0/Rag.IntegrationTests.dll artifacts/primera-cita-nuevo
```

La paridad usa documentos propios y embeddings deterministas locales: facturación/facturacion, año/ano, MX-02/MX 02, términos repetidos, empates y revocación. Compara la primera ruta y texto literal y abre la cita en su almacén correspondiente. Dos ingestas independientes tienen evidencias independientes; una migración de la misma publicación, en cambio, debe conservar su ID de cita. También cubre la migración explícita de `external-index/1` sin perder su cita.

Las medidas de escala requieren habilitar explícitamente `RAG_TEST_INDEX_DOCS` o `RAG_TEST_LIFECYCLE_DOCS`; consumen disco y memoria. No acreditan inferencia real, otra máquina ni disponibilidad de fichas PDF. La migración sigue siendo una operación explícita, que primero se debe ensayar sobre copia consistente y con reversión preparada.

Regresión Web con 240 textos propios, proveedor de hashing local y Edge instalado (sin inferencia): compilar también `Rag.Cli` y publicar `Rag.Web` en una carpeta nueva bajo `artifacts`, sin generar un ZIP. Pasar la app publicada y el Python ya instalado:

```powershell
node tests/Rag.Library.Index.Tests/publish-run.cjs artifacts/publicacion-qa-nueva artifacts/app-qa-nueva PYTHON-INSTALADO
```

El arnés crea una biblioteca indexada explícitamente, pulsa Publicar en la pantalla real, comprueba el contador después del sellado, paginación de 200, filtro y consulta del último documento. Cierra sus procesos. No usar una app de trabajo ni el puerto 5079.
