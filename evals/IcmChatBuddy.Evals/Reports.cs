using System.Globalization;
using System.Text.Json;

namespace IcmChatBuddy.Evals;

/// <summary>Writes results/&lt;name&gt;.json (machine-readable) and .md (for people and the README).</summary>
public static class Reports
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string ResultsDir => Directory.CreateDirectory(Path.Combine(RepoPaths.EvalsDir, "results")).FullName;

    public static double? Round(double? value) => value is { } v ? Math.Round(v, 3) : null;

    public static async Task WriteAsync(string name, object report, string markdown, CancellationToken ct)
    {
        await File.WriteAllTextAsync(Path.Combine(ResultsDir, name + ".json"), JsonSerializer.Serialize(report, Json), ct);
        await File.WriteAllTextAsync(Path.Combine(ResultsDir, name + ".md"), markdown, ct);
        Console.WriteLine(markdown);
    }
}
