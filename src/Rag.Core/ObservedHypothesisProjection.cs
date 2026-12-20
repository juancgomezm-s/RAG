using System.Text;

namespace Rag.Core;

// A source-name proposal, not a translation, business ontology or approved rule.
internal static class ObservedHypothesisProjection
{
    internal const string Version = "conditioned-hypothesis/1";
    internal static string? Name(string member)
    {
        var name = member.Split('.').Last();
        if (name.Length > 80 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        var words = new List<string>(); var word = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '_') { if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); } continue; }
            if (i > 0 && word.Length > 0 && char.IsAsciiLetterUpper(c)
                && (char.IsAsciiLetterLower(name[i-1]) || i+1 < name.Length && char.IsAsciiLetterLower(name[i+1]) && char.IsAsciiLetterUpper(name[i-1])))
            { words.Add(word.ToString()); word.Clear(); }
            word.Append(c);
        }
        if (word.Length > 0) words.Add(word.ToString());
        // A single opaque name is not evidence for a new business concept.
        return words.Count >= 2 && words.All(w => w.Length > 0 && w.Any(char.IsAsciiLetter)) ? string.Join(' ', words) : null;
    }
    internal static HypothesisProposal? Proposal(ConditionedRuleCandidate c)
    {
        var body = c.Scope.Citations.Single();
        var form = AblAccumulatorSource.Read(Encoding.Latin1.GetBytes(body.Text!), body.UnitPath);
        if (form is null || Name(form.Destination) is not { } alias) return null;
        return new(c.Key, form.Destination.Split('.').Last(), new[] { alias, form.Destination }.Distinct(StringComparer.Ordinal).ToList(),
            $"Relación candidata de acumulación: {form.Value} → {form.Destination}. Alias léxico de la declaración; significado comercial no aprobado.",
            [new("selection","Condition",c.Condition.Summary,c.Condition.Citations.Select(x=>x.EvidenceId).ToList()),
             new("accumulation","Effect",$"Se acumula el campo almacenado {form.Value} en {form.Destination}; selección: {form.Selection.Citation.Quote}",c.Effect.Citations.Concat(c.Condition.Citations).Select(x=>x.EvidenceId).Distinct().ToList()),
             new("exceptions","Exception",null,[]),
             new("scope","Scope",c.Scope.Summary,c.Scope.Citations.Select(x=>x.EvidenceId).ToList()),
             new("validity","Validity",null,[])], []);
    }
    internal static HypothesisSpec Select(WorkspaceState s, AblExploreResult result, HypothesisSuggestionOrigin origin)
    {
        Wire.Require(origin.Version == Version && origin.MemberAssignmentMapId is null && origin.Limits == new HypothesisSuggestionLimits()
            && s.ObservedRuleAdmissions is not null && s.ObservedRuleAdmissions.ContainsKey(origin.ReportId), "Origen de relación candidata desconocido.");
        var a = s.ObservedRuleAdmissions![origin.ReportId]; ObservedRuleContract.Validate(s,a);
        var d = s.RuleIngestionDossiers![a.DossierId];
        Wire.Require(d.Report?.ExploreResultId == result.Id && origin.SelectedKeys is {Count: >0 and <=32}
            && origin.SelectedKeys.Distinct().Count() == origin.SelectedKeys.Count
            && origin.SelectedKeys.SequenceEqual(origin.SelectedKeys.Order(StringComparer.Ordinal)), "Selección de otro expediente/recorrido.");
        var proposals = a.Candidates.Select(Proposal).OfType<HypothesisProposal>().Where(c=>origin.SelectedKeys.Contains(c.Key,StringComparer.Ordinal)).OrderBy(c=>c.Key,StringComparer.Ordinal).ToList();
        Wire.Require(proposals.Count == origin.SelectedKeys.Count, "El significado o nombre no tiene respaldo en la forma admitida.");
        return new(proposals);
    }
    internal static void Allow(WorkspaceState s,AblExploreResult result,HypothesisSpec spec,HypothesisSuggestionOrigin origin,HashSet<string> allowed)
    {
        var expected=Select(s,result,origin);
        Wire.Require(Wire.Encode(expected)==Wire.Encode(spec),"La hipótesis cambió respecto de las cláusulas admitidas.");
        foreach(var id in expected.Candidates.SelectMany(c=>c.Aspects).SelectMany(f=>f.EvidenceIds)) allowed.Add(id);
    }

    internal static List<string> Tokens(string value) => value.ToLowerInvariant().Split(new[]{' ','.','_','?', '¿',',',':',';','!'},StringSplitOptions.RemoveEmptyEntries).ToList();
    internal static bool Matches(HypothesisCandidate c,string question)
    {
        var terms=Tokens(question);
        // Closed, declared query capability: resolve a source alias and ask for its accumulation relation.
        if (!terms.Any(t=>t is "calcula" or "acumula" or "compone" or "calculated" or "accumulated" or "combined" or "comprises")) return false;
        return c.Aliases.Append(c.Concept).Any(a=>Tokens(a) is {Count:>0} words && words.All(terms.Contains));
    }
}

public sealed record ObservedHypothesisAnswer(string State,string Reason,string PackageId,List<HypothesisCandidate> Candidates,
    List<RuleCandidateCitation> Citations,List<HypothesisContrast> Contrasts,string ScopeStatement);
