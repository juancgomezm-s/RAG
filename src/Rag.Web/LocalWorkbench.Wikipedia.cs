using Rag.Core;
namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    public byte[] WikipediaFigureBytes(string resultId, string evidenceId, string figureId, CancellationToken cancellation)
    {
        ValidateId(resultId); ValidateId(evidenceId); ValidateId(figureId);
        Wire.Require(_library is not null, "La figura nativa requiere una biblioteca publicada.");
        return _workspace.ReadWikipediaFigure(_library, resultId, evidenceId, figureId, cancellation);
    }
}
