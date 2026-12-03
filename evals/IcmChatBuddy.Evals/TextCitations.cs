using System.Text.RegularExpressions;

namespace IcmChatBuddy.Evals;

/// <summary>
/// Finds incident references in free text, for versions of the API that answer in prose (the pre-M1 baseline).
/// Lenient on purpose: an incident counts as mentioned if its ID or its title appears anywhere, ignoring case and
/// punctuation (so a slug like "#stuck-batch-job-due-to-clock-skew" counts as the title).
/// </summary>
public static partial class TextCitations
{
    public sealed record Found(IReadOnlyList<string> Mentioned, IReadOnlyList<string> Invented);

    public static Found Extract(string text, IReadOnlyDictionary<string, string> titlesById)
    {
        var mentioned = new List<string>();
        var invented = new List<string>();

        void AddMentioned(string id)
        {
            if (!mentioned.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                mentioned.Add(id);
            }
        }

        // "incident-03", "Incident 3", "incident #03": real if the number is a catalog incident, otherwise invented.
        foreach (Match m in IncidentNumber().Matches(text))
        {
            var id = $"incident-{int.Parse(m.Groups[1].Value):00}";
            if (titlesById.ContainsKey(id))
            {
                AddMentioned(id);
            }
            else
            {
                invented.Add(m.Value);
            }
        }

        var slugText = "-" + Slug(text) + "-";
        foreach (var (id, title) in titlesById)
        {
            if (slugText.Contains("-" + Slug(title) + "-", StringComparison.Ordinal))
            {
                AddMentioned(id);
            }
        }

        // ID-shaped strings that cannot be catalog incidents: "#1234", "INC-42", hex IDs like "104888b6".
        var withoutIncidentNumbers = IncidentNumber().Replace(text, " ");
        invented.AddRange(InventedShapes().Matches(withoutIncidentNumbers).Select(m => m.Value));

        return new Found(mentioned, invented.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>Lower case, every run of non-alphanumerics collapsed to one '-'.</summary>
    private static string Slug(string s) => NonAlphanumeric().Replace(s.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlphanumeric();

    [GeneratedRegex(@"\bincident[\s-]*#?\s*(\d{1,6})\b", RegexOptions.IgnoreCase)]
    private static partial Regex IncidentNumber();

    [GeneratedRegex(@"#\d{2,}\b|\bINC[-_ ]?\d+\b|\b(?=[0-9a-f]*\d)(?=[0-9a-f]*[a-f])[0-9a-f]{8,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex InventedShapes();
}
