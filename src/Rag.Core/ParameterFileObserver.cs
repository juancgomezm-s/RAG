using System.Text;

namespace Rag.Core;

internal static class ParameterFileObserver
{
    private static readonly Dictionary<string, ParameterFileOption> Options = new(StringComparer.Ordinal)
    {
        ["-pf"] = ParameterFileOption.NestedFile,
        ["-db"] = ParameterFileOption.Database,
        ["-ld"] = ParameterFileOption.LogicalDatabase,
        ["-H"] = ParameterFileOption.Host,
        ["-S"] = ParameterFileOption.Service,
        ["-N"] = ParameterFileOption.Network,
        ["-U"] = ParameterFileOption.User,
        ["-P"] = ParameterFileOption.Password,
        ["-cpinternal"] = ParameterFileOption.InternalCodePage,
        ["-cpstream"] = ParameterFileOption.StreamCodePage
    };

    private readonly record struct Token(int Start, int End, bool Quoted);

    internal static (ParameterFileCoverage Coverage, string? Diagnostic, List<ParameterFileFinding> Findings) Observe(
        byte[] bytes, string? encodingName, string unit, HashSet<string> selection, int maxOccurrences, CancellationToken cancellation)
    {
        if (!AblAnalyzer.TryEncoding(encodingName, out var encoding))
            return (ParameterFileCoverage.Partial, "ENCODING_UNKNOWN", []);
        var bom = AblAnalyzer.Bom(bytes);
        if (bom.Length > 0 && bom.CodePage != encoding.CodePage)
            return (ParameterFileCoverage.Partial, "ENCODING_BOM", []);
        string text;
        try { text = encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length); }
        catch (DecoderFallbackException) { return (ParameterFileCoverage.Partial, "ENCODING_INVALID", []); }

        var byteOffset = bom.Length;
        var findings = new List<ParameterFileFinding>();
        var unsupported = false;
        for (int start = 0, line = 1; start < text.Length; line++)
        {
            cancellation.ThrowIfCancellationRequested();
            var tail = text.AsSpan(start);
            var end = tail.IndexOfAny('\r', '\n');
            if (end < 0) end = tail.Length;
            var row = tail[..end];
            var next = end == tail.Length ? end : end + (tail[end..].StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1);
            var trimmed = row.TrimStart(" \t");
            if (!trimmed.IsEmpty && trimmed[0] != '#')
            {
                if (row.Length > 256 || !TryTokens(row, out var tokens))
                {
                    if (findings.Count == maxOccurrences) return (ParameterFileCoverage.Partial, "OCCURRENCE_BUDGET", findings);
                    findings.Add(new(line, null, ParameterFileFindingStatus.UnsupportedLine, new(byteOffset, encoding.GetByteCount(row), null), []));
                    unsupported = true;
                }
                else
                {
                    for (var i = 0; i < tokens.Count;)
                    {
                        if (findings.Count == maxOccurrences) return (ParameterFileCoverage.Partial, "OCCURRENCE_BUDGET", findings);
                        var flag = tokens[i++];
                        var name = row[flag.Start..flag.End];
                        var loc = new EvidenceLocation(byteOffset + encoding.GetByteCount(row[..flag.Start]), encoding.GetByteCount(name), null);
                        if (flag.Quoted || !Options.TryGetValue(name.ToString(), out var option))
                        {
                            findings.Add(new(line, null, ParameterFileFindingStatus.Unclassified, loc, []));
                            unsupported = true;
                            break; // La aridad desconocida impide atribuir lo que sigue en esta línea.
                        }
                        if (i == tokens.Count || AmbiguousArgument(row, tokens[i]))
                        {
                            findings.Add(new(line, option, ParameterFileFindingStatus.MissingOrAmbiguousArgument, loc, []));
                            unsupported = true;
                            break;
                        }
                        var argument = tokens[i++];
                        if (option != ParameterFileOption.NestedFile)
                        {
                            findings.Add(new(line, option, ParameterFileFindingStatus.ArgumentWithheld, loc, []));
                            continue;
                        }
                        var literal = argument.Quoted ? row[(argument.Start + 1)..(argument.End - 1)] : row[argument.Start..argument.End];
                        var (status, candidates) = CompareReference(literal, unit, selection);
                        findings.Add(new(line, option, status, loc, candidates));
                    }
                }
            }
            byteOffset += encoding.GetByteCount(tail[..next]);
            start += next;
        }
        return unsupported ? (ParameterFileCoverage.Partial, "UNSUPPORTED_SYNTAX", findings) : (ParameterFileCoverage.CompleteSubset, null, findings);
    }

    private static bool AmbiguousArgument(ReadOnlySpan<char> row, Token token) =>
        token.Quoted ? token.End - token.Start == 2 : row[token.Start] == '-';

    private static bool TryTokens(ReadOnlySpan<char> row, out List<Token> tokens)
    {
        tokens = [];
        for (var i = 0; i < row.Length;)
        {
            if (row[i] is ' ' or '\t') { i++; continue; }
            if (row[i] == '#') return true;
            if (tokens.Count == 40) return false;
            var start = i;
            var quote = row[i] is '\'' or '"' ? row[i++] : '\0';
            while (i < row.Length && (quote == '\0' ? row[i] is not (' ' or '\t' or '#') : row[i] != quote))
            {
                if (row[i] == '~' || char.IsControl(row[i]) || quote == '\0' && row[i] is ('\'' or '"')) return false;
                i++;
            }
            if (quote != '\0')
            {
                if (i == row.Length) return false;
                i++;
                if (i < row.Length && row[i] is not (' ' or '\t' or '#')) return false;
            }
            tokens.Add(new(start, i, quote != '\0'));
        }
        return true;
    }

    private static (ParameterFileFindingStatus Status, List<string> Candidates) CompareReference(
        ReadOnlySpan<char> literal, string unit, HashSet<string> selection)
    {
        var path = literal.ToString().Replace('\\', '/');
        if (!Paths.SafeRelative(path) || path.Any(c => char.IsControl(c) || ":$%*?<>|".Contains(c))
            || !path.EndsWith(".pf", StringComparison.OrdinalIgnoreCase))
            return (ParameterFileFindingStatus.UnsupportedReference, []);
        var candidates = new List<string>(2);
        if (selection.Contains(path)) candidates.Add(path);
        var slash = unit.LastIndexOf('/');
        if (slash >= 0)
        {
            var relative = unit[..(slash + 1)] + path;
            if (selection.Contains(relative)) candidates.Add(relative);
        }
        candidates.Sort(StringComparer.Ordinal);
        return (candidates.Count switch
        {
            0 => ParameterFileFindingStatus.OutsideSelection,
            1 => ParameterFileFindingStatus.SelectedCandidate,
            _ => ParameterFileFindingStatus.AmbiguousCandidates
        }, candidates);
    }
}
