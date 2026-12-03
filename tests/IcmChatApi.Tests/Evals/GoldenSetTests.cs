using System.Text.Json;
using IcmChatApi.Incidents;

namespace IcmChatApi.Tests.Evals;

/// <summary>
/// Guards the evaluation dataset (evals/golden.json): if it is malformed or drifts from the incident catalog,
/// eval numbers silently become meaningless. Cheap, so it runs with every build.
/// </summary>
public class GoldenSetTests
{
    private static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "Data");
    private static readonly IncidentCatalog Catalog = new(Path.Combine(DataDir, "incidents.json"));
    private static readonly IReadOnlyList<GoldenQuestion> Questions = Load();

    private sealed record GoldenQuestion(string Id, string Category, string Question, string[] Expected, string[]? Also);
    private sealed record GoldenSet(int Version, GoldenQuestion[] Questions);

    private static IReadOnlyList<GoldenQuestion> Load()
    {
        var json = File.ReadAllText(Path.Combine(DataDir, "golden.json"));
        var set = JsonSerializer.Deserialize<GoldenSet>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return set!.Questions;
    }

    [Fact]
    public void Ids_are_unique_and_categories_are_known()
    {
        Assert.Equal(Questions.Count, Questions.Select(q => q.Id).Distinct().Count());
        Assert.All(Questions, q => Assert.Contains(q.Category, new[] { "answerable", "near_miss", "off_topic" }));
        Assert.All(Questions, q => Assert.False(string.IsNullOrWhiteSpace(q.Question), q.Id));
    }

    [Fact]
    public void Answerable_questions_reference_real_incidents_and_others_reference_none()
    {
        foreach (var q in Questions)
        {
            if (q.Category == "answerable")
            {
                Assert.NotEmpty(q.Expected);
            }
            else
            {
                Assert.Empty(q.Expected);
            }

            foreach (var id in q.Expected.Concat(q.Also ?? []))
            {
                Assert.True(Catalog.TryGet(id, out _), $"{q.Id} references unknown incident {id}");
            }
        }
    }

    [Fact]
    public void Every_incident_has_an_answerable_question()
    {
        var covered = Questions.Where(q => q.Category == "answerable").SelectMany(q => q.Expected).ToHashSet();
        var missing = Enumerable.Range(1, Catalog.Count).Select(i => $"incident-{i:00}").Where(id => !covered.Contains(id));

        Assert.Empty(missing);
    }

    [Fact]
    public void Questions_do_not_copy_incident_titles()
    {
        // Copied wording makes vector search look better than it is for real users.
        foreach (var q in Questions.Where(q => q.Category == "answerable"))
        {
            Assert.True(Catalog.TryGet(q.Expected[0], out var info));
            Assert.DoesNotContain(info.Title, q.Question, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Multi_problem_reports_each_expect_two_different_real_incidents()
    {
        var json = File.ReadAllText(Path.Combine(DataDir, "golden-multiproblem.json"));
        var reports = JsonSerializer.Deserialize<GoldenSet>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Questions;

        Assert.NotEmpty(reports);
        Assert.Equal(reports.Length, reports.Select(q => q.Id).Distinct().Count());
        Assert.All(reports, q =>
        {
            Assert.Equal("answerable", q.Category);
            Assert.Equal(2, q.Expected.Distinct().Count());
            Assert.All(q.Expected, id => Assert.True(Catalog.TryGet(id, out _), $"{q.Id}: unknown {id}"));
        });
    }
}
