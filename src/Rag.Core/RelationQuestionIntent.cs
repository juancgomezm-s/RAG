using System.Globalization;
using System.Text;
namespace Rag.Core;

// Closed grammar for querying an already evidenced relation, not general NLP.
// The full object slot must name the relation. A mention in a tax/shipping/etc.
// adjunct is not its object. No operation/domain noun is blacklisted.
internal static class RelationQuestionIntent
{
    static List<string> Words(string text)=>new string(text.Normalize(NormalizationForm.FormD)
        .Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)
        .Select(c=>char.IsLetterOrDigit(c)?char.ToLowerInvariant(c):' ').ToArray())
        .Split(' ',StringSplitOptions.RemoveEmptyEntries).ToList();
    static bool Prefix(List<string> words,string phrase)=>words.Take(phrase.Split(' ').Length).SequenceEqual(phrase.Split(' '));
    static List<string> Canonical(IEnumerable<string> words)=>words.Where(w=>w is not ("the" or "el" or "la" or "los" or "las" or "de" or "del" or "un" or "una")).ToList();
    // Routing only, including unsupported secondary rules. Targets still requires
    // an exact complete object. A documentary mention is not a relation query.
    internal static bool IsQuestion(string question)
    {
        var words=Words(question);
        if((Prefix(words,"how is")||Prefix(words,"how are"))&&words.Any(w=>w is "calculated" or "accumulated" or "combined"))return true;
        return new[]{"como se calcula","como se obtiene","de donde se obtiene","como se acumula","como se compone","que compone","que se acumula en","what comprises","which fields are accumulated in"}.Any(p=>Prefix(words,p));
    }
    internal static bool Targets(IEnumerable<string> aliases,string question)
    {
        var words=Words(question);List<string>? target=null;
        // These clarifiers request fields already present in this relation, not
        // an additional rule. All other trailing clauses stay in the object.
        foreach(var suffix in new[]{"y que campo se acumula","and which field is accumulated"})
        {var tail=suffix.Split(' ');if(words.Count>tail.Length&&words.TakeLast(tail.Length).SequenceEqual(tail)){words=words.Take(words.Count-tail.Length).ToList();break;}}
        if((Prefix(words,"how is")||Prefix(words,"how are"))&&words.Count>=4
            &&words[^1] is "calculated" or "accumulated" or "combined")
            target=words.Skip(2).Take(words.Count-3).ToList();
        else foreach(var prefix in new[]{"como se calcula","como se obtiene","de donde se obtiene","como se acumula","como se compone","que compone","que se acumula en","what comprises","which fields are accumulated in"})
            if(Prefix(words,prefix)){target=words.Skip(prefix.Split(' ').Length).ToList();break;}
        if(target is null)return false;
        var normalized=Canonical(target);if(normalized.Count==0)return false;
        return aliases.Any(a=>Canonical(Words(a)).SequenceEqual(normalized));
    }
}
