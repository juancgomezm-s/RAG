using Rag.Core;

internal static class DefinitionPresentationCases
{
    internal static void Run(Action<string, bool> check)
    {
        DocumentAnswerClaim C(string text) => new(text, "own-evidence", text);
        var claims = new List<DocumentAnswerClaim> { C("Luminara es una bebida de cacao."), C("Luminara contiene cacao."), C("Luminara incluye fibra de ensayo.") };
        string Format(string question, params string[] texts) => DocumentDefinitionPresentation.Format(question, texts.Select(C).ToArray());
        string Original(params string[] texts) => string.Join("\n\n", texts);
        var before = Wire.Encode(claims);
        check("definition-natural-paragraph-exact-predicates", DocumentDefinitionPresentation.Format("¿Qué es Luminara?", claims)
            == "Luminara es una bebida de cacao. Contiene cacao e incluye fibra de ensayo.");
        check("presentation-keeps-atomic-claims-quotes-identities", before == Wire.Encode(claims) && claims.Count == 3);
        check("article-and-case-grammatical-subject", Format("¿Qué es el engranaje?", "El engranaje es un mecanismo.", "El engranaje tiene dientes.")
            == "El engranaje es un mecanismo. Tiene dientes.");
        check("already-possessive-sentence-retained", Format("¿Qué es Luminara?", claims[0].Text, "Su presentación contiene veinte sobres.")
            == claims[0].Text + " Su presentación contiene veinte sobres.");
        check("explicit-presentation-subject-preserved", Format("¿Qué es Luminara?", claims[0].Text, "La presentación de Luminara contiene veinte sobres.")
            == claims[0].Text + " Su presentación contiene veinte sobres.");
        var extended = new List<DocumentAnswerClaim> { C("Luminara es una bebida."), C("Luminara es una bebida en forma de polvo."), C("Luminara está formulada con cacao.") };
        var sealedClaims = Wire.Encode(extended);
        check("exact-category-form-extension-not-repeated", DocumentDefinitionPresentation.Format("¿Qué es Luminara?", extended)
            == "Luminara es una bebida en forma de polvo. Está formulada con cacao.");
        check("category-extension-does-not-remove-atomic-support", Wire.Encode(extended) == sealedClaims && extended.Count == 3);
        check("nonidentical-category-not-inferred", Format("¿Qué es Luminara?", claims[0].Text, "Luminara es un alimento en forma de polvo.")
            == Original(claims[0].Text, "Luminara es un alimento en forma de polvo."));
        check("different-evidence-scopes-preserve-structure", DocumentDefinitionPresentation.Format("¿Qué es Luminara?", [claims[0], claims[1] with { Citation = "other-evidence" }])
            == Original(claims[0].Text, claims[1].Text));
        check("single-claim-unchanged", Format("¿Qué es Luminara?", claims[0].Text) == claims[0].Text);
        foreach (var question in new[] { "Compara Luminara y Nubelia", "¿Qué es Luminara y Nubelia?", "¿Qué es Luminara? Haz una lista", "Cómo preparar Luminara", "What is Luminara?", "Describe Luminara", "¿Qué es Luminara?\nEnumera los pasos" })
            check("unsupported-question-preserves-structure-" + question, Format(question, claims[0].Text, claims[1].Text) == Original(claims[0].Text, claims[1].Text));
        foreach (var detail in new[] { "Luminara no contiene cacao.", "Según el autor, Luminara contiene cacao.", "Luminara contiene cacao si se mezcla.", "Nubelia contiene cacao.", "Luminara nunca incluye fibra.", "Luminara contiene solo cacao.", "Luminara contiene cacao, excepto en otra versión.", "Luminara contiene cacao; Nubelia tiene fibra.", "Luminara contiene cacao. También tiene fibra.", "Luminara contiene: cacao y fibra.", "Luminara contiene ingredientes de Luminara.", "Luminara contiene \"cacao\".", "- Luminara contiene cacao.", "Luminara contiene cacao..." })
            check("unsupported-detail-preserves-exact-structure-" + detail, Format("¿Qué es Luminara?", claims[0].Text, detail) == Original(claims[0].Text, detail));
        check("possessive-does-not-bypass-next-subject", Format("¿Qué es Luminara?", claims[0].Text, "Su presentación contiene sobres.", "Nubelia contiene cacao.")
            == Original(claims[0].Text, "Su presentación contiene sobres.", "Nubelia contiene cacao."));
        check("negative-category-unchanged", Format("¿Qué es Luminara?", "Luminara no es una bebida.", claims[1].Text)
            == Original("Luminara no es una bebida.", claims[1].Text));
        check("subject-not-prefix-match", Format("¿Qué es Luminara?", claims[0].Text, "Luminarax contiene cacao.") == Original(claims[0].Text, "Luminarax contiene cacao."));
    }
}
