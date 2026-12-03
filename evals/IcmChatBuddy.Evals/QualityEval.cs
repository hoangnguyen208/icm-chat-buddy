using System.Globalization;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IcmChatBuddy.Evals;

/// <summary>
/// LLM-judged answer quality (1-5) for the answers saved by the answer eval: groundedness in the cited incidents,
/// relevance to the question, completeness against the expected incident's root cause and mitigation.
/// The judge is the local llama3.2: a small model, so scores are directional, not authoritative.
/// </summary>
public static class QualityEval
{
    private static readonly string[] MetricNames =
    [
        GroundednessEvaluator.GroundednessMetricName,
        RelevanceEvaluator.RelevanceMetricName,
        CompletenessEvaluator.CompletenessMetricName,
    ];

    public static async Task RunAsync(SystemUnderTest system, string label, CancellationToken ct)
    {
        var answersPath = Path.Combine(Reports.ResultsDir, $"answers-{label}.json");
        var answers = JsonDocument.Parse(await File.ReadAllTextAsync(answersPath, ct)).RootElement.GetProperty("questions")
            .EnumerateArray()
            .Where(q => q.GetProperty("answered").GetBoolean() && q.GetProperty("category").GetString() == "answerable")
            .ToList();
        var incidents = LoadIncidentTexts();
        Console.WriteLine($"Scoring {answers.Count} answered questions from {Path.GetFileName(answersPath)}");

        // Judge = the app's local chat model.
        var host = Host.CreateApplicationBuilder();
        host.Logging.SetMinimumLevel(LogLevel.Warning);
        host.Configuration["ConnectionStrings:chat"] = await system.App.GetConnectionStringAsync("chat", ct);
        host.AddOllamaApiClient("chat").AddChatClient();
        using var services = host.Build();
        var judge = services.Services.GetRequiredService<IChatClient>();

        // Judge responses are cached on disk (keyed by prompt), so regenerating the report is cheap.
        var store = Path.Combine(Reports.ResultsDir, "aieval-store");
        var execution = $"{label}-{DateTime.UtcNow:yyyyMMddHHmm}";
        var reporting = DiskBasedReportingConfiguration.Create(
            store,
            [new GroundednessEvaluator(), new RelevanceEvaluator(), new CompletenessEvaluator()],
            new ChatConfiguration(judge),
            enableResponseCaching: true,
            executionName: execution);

        var scored = new List<(string Id, IReadOnlyDictionary<string, double?> Scores, IReadOnlyDictionary<string, string?> Reasons)>();
        foreach (var answer in answers)
        {
            var id = answer.GetProperty("id").GetString()!;
            var question = answer.GetProperty("question").GetString()!;
            var expected = answer.GetProperty("expected").EnumerateArray().Select(e => e.GetString()!).ToList();
            var cited = answer.GetProperty("citations").EnumerateArray().Select(c => c.GetProperty("incidentId").GetString()!).ToList();

            // Grounding = what the answer claims to be based on: the full text of the incidents it cites.
            var grounding = string.Join("\n\n", cited.Where(incidents.ContainsKey).Select(c => incidents[c].Full));
            // Ground truth = what a complete answer must cover: the expected incident's root cause and mitigation.
            var groundTruth = string.Join("\n\n", expected.Select(e => incidents[e].RootCauseAndMitigation));

            await using var run = await reporting.CreateScenarioRunAsync($"{id}", cancellationToken: ct);
            var result = await run.EvaluateAsync(
                [new ChatMessage(ChatRole.User, question)],
                new ChatResponse(new ChatMessage(ChatRole.Assistant, AsText(answer))),
                [new GroundednessEvaluatorContext(grounding), new CompletenessEvaluatorContext(groundTruth)],
                ct);

            var reasons = MetricNames.ToDictionary(m => m, m => result.Get<NumericMetric>(m).Reason);
            // A score only counts if the judge explained it. Small judges echo the prompt template
            // ("Score", "Explanation") and still emit a number; such numbers carry no judgment.
            var scores = MetricNames.ToDictionary(m => m, m => IsReasoned(reasons[m]) ? result.Get<NumericMetric>(m).Value : null);
            scored.Add((id, scores, reasons));
            Console.WriteLine($"{id}: " + string.Join(", ", MetricNames.Select(m => $"{m} {scores[m]?.ToString(CultureInfo.InvariantCulture) ?? "-"}")));
        }

        var summary = MetricNames.Select(m =>
        {
            var values = scored.Select(s => s.Scores[m]).OfType<double>().ToList();
            return new
            {
                metric = m,
                scored = values.Count,
                unscored = scored.Count - values.Count, // unparseable, or a number without an explanation
                mean = values.Count > 0 ? Math.Round(values.Average(), 2) : (double?)null,
                atLeast4 = values.Count(v => v >= 4),
                atMost2 = values.Count(v => v <= 2),
            };
        }).ToList();

        var report = new
        {
            label,
            date = Reports.Today,
            judge = "llama3.2 (local; directional only)",
            usableJudgments = Math.Round(summary.Sum(s => s.scored) / (double)(MetricNames.Length * Math.Max(scored.Count, 1)), 3),
            execution,
            summary,
            questions = scored.Select(s => new { id = s.Id, scores = s.Scores, reasons = s.Reasons }),
        };

        var md = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        var usable = summary.Sum(s => s.scored) / (double)(MetricNames.Length * Math.Max(scored.Count, 1));
        md.AppendLine(inv, $"# Answer quality: {label}");
        md.AppendLine();
        md.AppendLine(inv, $"{scored.Count} answered questions from `answers-{label}.json`, scored 1-5 by Microsoft.Extensions.AI.Evaluation.Quality.");
        md.AppendLine("**Judge: local llama3.2 (3B). A small judge: read these as directional, not authoritative.**");
        md.AppendLine();
        if (usable < 0.8)
        {
            md.AppendLine(inv, $"> **Judge unusable: only {usable:P0} of judgments had a parseable score with an explanation. Do not quote these numbers; use a stronger judge.**");
            md.AppendLine();
        }

        md.AppendLine("| Metric | Judged against | Mean | Scored 4-5 | Scored 1-2 | Unscored |");
        md.AppendLine("|---|---|---|---|---|---|");
        foreach (var s in summary)
        {
            var against = s.metric == GroundednessEvaluator.GroundednessMetricName ? "full text of the cited incidents"
                : s.metric == CompletenessEvaluator.CompletenessMetricName ? "expected incident's root cause and mitigation"
                : "the question";
            md.AppendLine(inv, $"| {s.metric} | {against} | {s.mean?.ToString("F2", inv) ?? "-"} | {s.atLeast4}/{s.scored} | {s.atMost2}/{s.scored} | {s.unscored} |");
        }

        md.AppendLine();
        md.AppendLine("## Per question");
        md.AppendLine();
        md.AppendLine("| Id | " + string.Join(" | ", MetricNames) + " |");
        md.AppendLine("|---|" + string.Concat(MetricNames.Select(_ => "---|")));
        foreach (var s in scored)
        {
            md.AppendLine("| " + s.Id + " | " + string.Join(" | ", MetricNames.Select(m => s.Scores[m]?.ToString(inv) ?? "-")) + " |");
        }

        md.AppendLine();
        md.AppendLine(inv, $"Judge reasons per score: `quality-{label}.json`. HTML report: `dotnet aieval report -p evals/results/aieval-store -o evals/results/quality-report.html`.");

        await Reports.WriteAsync($"quality-{label}", report, md.ToString(), ct);
    }

    internal static bool IsReasoned(string? reason) => reason is { } r && r.Trim().Length >= 25;

    private static string AsText(JsonElement answer)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Diagnosis: " + answer.GetProperty("diagnosis").GetString());
        sb.AppendLine("Recommended actions:");
        foreach (var action in answer.GetProperty("recommendedActions").EnumerateArray())
        {
            sb.AppendLine("- " + action.GetString());
        }

        sb.AppendLine("Sources:");
        foreach (var c in answer.GetProperty("citations").EnumerateArray())
        {
            sb.Append("- ").Append(c.GetProperty("incidentId").GetString()).Append(": ").AppendLine(c.GetProperty("reason").GetString());
        }

        return sb.ToString();
    }

    private sealed record IncidentText(string Full, string RootCauseAndMitigation);

    private static Dictionary<string, IncidentText> LoadIncidentTexts()
    {
        var result = new Dictionary<string, IncidentText>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json")))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var d = JsonDocument.Parse(line).RootElement;
            string P(string name) => d.GetProperty(name).GetString() ?? "";
            var rootCause = $"Root cause: {P("root_cause")}\nMitigation: {P("mitigation")}";
            result[P("id")] = new IncidentText($"{P("id")}: {P("title")}\nSummary: {P("summary")}\n{rootCause}", rootCause);
        }

        return result;
    }
}
