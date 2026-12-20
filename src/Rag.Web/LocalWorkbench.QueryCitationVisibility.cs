using Rag.Core;
namespace Rag.Web;
internal sealed partial class LocalWorkbench
{
    // One current catalog per history read. New citations are pinned; old records use bounded exact resolution.
    internal Func<QueryTurnCitation,bool> QueryCitationVisibility()
    {
        var allowed=_library is null?null:_workspace.GetDocumentLibraryAdministration(_library)?.Documents
            .Where(d=>d.Allowed&&DocumentReaderScope.Allows(d.Audiences)).ToDictionary(d=>d.Document.Path,d=>d.Document,StringComparer.Ordinal);
        var cache=new Dictionary<(string,string,string,string?,string?,string?),bool>();var legacy=0;
        return citation=>
        {
            if(citation.Code is {} code) return _codeRelations?.Verify(code,citation,default)==true;
            var key=(citation.ResultId,citation.Id,citation.UnitPath,citation.SourceSha256,citation.ContentVersionId,
                citation.SourcePage is null?null:Wire.Encode(citation.SourcePage));if(cache.TryGetValue(key,out var prior))return prior;
            if(citation.SourcePage is {} page)
            {
                try
                {
                    var actual=SourcePageCitation(citation.ResultId,citation.Id,page.Page,default,page.SourceSha256).SourcePage!;
                    if(Wire.Encode(actual with{Text=""})!=Wire.Encode(page with{Text=""}))return cache[key]=false;
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException){return cache[key]=false;}
            }
            if(_library is not null)
            {
                if(allowed is null||!allowed.TryGetValue(citation.UnitPath,out var document))return cache[key]=false;
                if(citation.SourceSha256 is not null&&citation.ContentVersionId is not null)
                {
                    // Verify the pinned extraction, not equality with the latest version.
                    // Evidence checks the current source ACL and the historical proof.
                    try{var view=Evidence(citation.ResultId,citation.Id,default).View;return cache[key]=view.UnitPath==citation.UnitPath
                        &&view.SourceSha256==citation.SourceSha256&&view.SnapshotId==citation.ContentVersionId;}
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException){return cache[key]=false;}
                }
            }
            // Never use a same-name path as proof for an unpinned or fixed-index citation.
            if(++legacy>128)return cache[key]=false;
            try{var view=Evidence(citation.ResultId,citation.Id,default).View;return cache[key]=view.UnitPath==citation.UnitPath
                &&(citation.SourceSha256 is null||citation.SourceSha256==view.SourceSha256)
                &&(citation.ContentVersionId is null||citation.ContentVersionId==view.SnapshotId);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException){return cache[key]=false;}
        };
    }
}
