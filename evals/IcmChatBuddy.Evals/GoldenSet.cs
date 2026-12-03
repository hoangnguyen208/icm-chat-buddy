using System.Text.Json;

namespace IcmChatBuddy.Evals;

public sealed record GoldenQuestion(string Id, string Category, string Question, string[] Expected, string[]? Also)
{
    public bool ShouldAnswer => Category == "answerable";
}

public static class GoldenSet
{
    public static IReadOnlyList<GoldenQuestion> Load(string path)
    {
        using var stream = File.OpenRead(path);
        var doc = JsonSerializer.Deserialize<JsonElement>(stream);
        return doc.GetProperty("questions").Deserialize<GoldenQuestion[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }
}

/// <summary>Finds evals/ by walking up from the binary, so results land in the repo whatever the working directory.</summary>
public static class RepoPaths
{
    public static string EvalsDir { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "evals", "golden.json");
            if (File.Exists(candidate))
            {
                return Path.GetDirectoryName(candidate)!;
            }
        }

        throw new DirectoryNotFoundException("Could not find evals/golden.json above " + AppContext.BaseDirectory);
    }
}
