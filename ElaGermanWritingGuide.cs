using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Ela.Desktop;

/// <summary>Compact, always-on application of ELA's learned German grammar notes.</summary>
internal static class ElaGermanWritingGuide
{
    public const string GuideFileName = "ELA-Grammatikleitfaden.md";
    public const string DefaultRules = """
        - Hauptsatz: finites Verb an Position 2; Nebensatz: Verb am Ende. Ja-Nein-Frage und Imperativ beginnen mit dem Verb, W-Fragen mit dem Fragewort.
        - Stimme Subjekt und Verb sowie Numerus, Artikel, Pronomen, Fall und Adjektivendung ab („die langfristigen Durchschnittswerte“); beachte Verbvalenz und Satzklammer.
        - Erhalte Aussage, Person und Richtung: Aus „Ich helfe dir morgen“ darf nie „Du hilfst mir morgen“ werden. Bewahre Zeitangaben, formuliere idiomatisch und setze Kommas, Satzzeichen und Großschreibung korrekt.
        """;

    public static string ComposeSystemInstructions(string baseInstructions, string? vaultPath = null) =>
        baseInstructions + BuildPromptContext(vaultPath);

    public static string BuildPromptContext(string? vaultPath = null)
    {
        var root = vaultPath ?? ObsidianMemoryStore.VaultPath;
        var guidePath = Path.Combine(root, "Lernwissen", GuideFileName);
        var rules = DefaultRules;
        try
        {
            if (File.Exists(guidePath))
            {
                var note = File.ReadAllText(guidePath);
                var section = Regex.Match(note,
                    @"(?ms)^##\s+Regeln für jede deutsche Antwort\s*\r?\n(?<body>.*?)(?=^#{1,2}\s|\z)",
                    RegexOptions.CultureInvariant);
                var learnedRules = section.Success
                    ? string.Join(Environment.NewLine, section.Groups["body"].Value.Split('\n')
                        .Select(line => line.Trim().TrimEnd('\r'))
                        .Where(line => line.StartsWith("- ", StringComparison.Ordinal)))
                    : string.Empty;
                if (learnedRules.Length is > 0 and <= 1800) rules = learnedRules;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return "\n\nGELERNTE DEUTSCHE GRAMMATIK (still anwenden):\n" + rules;
    }
}
