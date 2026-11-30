using Rag.Core;

namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    /// <summary>True when the Web was started with an embeddings profile, so connector copies can be indexed.</summary>
    internal bool ConnectorEmbeddingsAvailable => _embeddings is not null;

    /// <summary>Creates the same embeddings provider used by the main library, for connector libraries.</summary>
    internal IDocumentEmbeddings CreateConnectorEmbeddings() =>
        (_embeddings ?? throw new InvalidOperationException("La Web se inició sin --provider; no se pueden indexar copias de conectores.")).Create();
}
