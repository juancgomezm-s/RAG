using Rag.Core;
using System.Text.Json.Nodes;

static class AnchorCases
{
    internal static void Run(string root, Action<string, bool> check)
    {
        Directory.CreateDirectory(root);
        var html = "<h2 id='Tema'>Mismo título</h2><p>Primera sección.</p><h2 id='Tema_2'>Mismo título</h2><p>Segunda sección.</p><h2 id='25%25'>Porcentaje</h2><p>Porcentaje literal.</p>";
        var raw = Wire.Encode(new { parse = new { title = "Anclas sintéticas", revid = 201, text = html,
            sections = new[] { new { anchor = "Tema", linkAnchor = "Tema" }, new { anchor = "Tema_2", linkAnchor = "Tema_2" }, new { anchor = "25%25", linkAnchor = "25%2525" } } } });
        File.WriteAllText(Path.Combine(root, "raw.json"), raw);
        var package = new WikipediaCapturePackage(WikipediaOffline.Schema, "es-ES", [new("raw.json", Wire.Hash(raw), 201,
            DateTimeOffset.Parse("2026-12-04T00:00:00Z"), "Autores ficticios del ensayo", "CC-BY-SA-4.0", ["Tema_2", "25%25"])]);
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(package));
        var prepared = WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "prepared"));
        var text = File.ReadAllText(Path.Combine(root, "prepared", "documents", prepared.Sections[0].Path));
        check("duplicate-heading-text-uses-exact-DOM-id", text.Contains("Segunda sección") && !text.Contains("Primera sección") && !text.Contains("Porcentaje literal"));
        var percent = prepared.Sections[1];
        check("literal-percent-linkAnchor-preserved-once", percent.Anchor == "25%25" && percent.LinkAnchor == "25%2525"
            && WikipediaOffline.RevisionUrl(201, percent.Anchor, percent.LinkAnchor) == "https://es.wikipedia.org/w/index.php?oldid=201#25%2525");
        // An API section entry alone cannot disambiguate duplicate actual DOM IDs.
        var changedNode = JsonNode.Parse(raw)!;
        changedNode["parse"]!["text"] = html.Replace("id='Tema'", "id='Tema_2'");
        var changed = changedNode.ToJsonString(Wire.Json);
        File.WriteAllText(Path.Combine(root, "raw.json"), changed);
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(package with { Articles = [package.Articles[0] with { Sha256 = Wire.Hash(changed) }] }));
        try { WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "duplicate-dom")); check("duplicate-DOM-id-rejected", false); }
        catch (InvalidOperationException) { check("duplicate-DOM-id-rejected", true); }
        changed = raw.Replace("25%2525", "Otra_sección");
        File.WriteAllText(Path.Combine(root, "raw.json"), changed);
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(package with { Articles = [package.Articles[0] with { Sha256 = Wire.Hash(changed) }] }));
        try { WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "wrong-fragment")); check("linkAnchor-for-another-section-rejected", false); }
        catch (InvalidOperationException) { check("linkAnchor-for-another-section-rejected", true); }
    }
}
