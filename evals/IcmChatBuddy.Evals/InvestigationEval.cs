using System.Globalization;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.Testing;

namespace IcmChatBuddy.Evals;

/// <summary>
/// POST /api/chat (pipeline) vs POST /api/chat/investigate (workflow):
/// 1. two-problem reports (golden-multiproblem.json) through both endpoints, several rounds with an empty cache each,
///    because CPU inference is not fully deterministic even at temperature 0;
/// 2. the standard golden set through the workflow once, as a regression check against the pipeline's answers eval.
/// </summary>
public static class InvestigationEval
{
    private const int Rounds = 3;
    private static readonly (string Name, string Path)[] Endpoints = [("pipeline", "/api/chat"), ("workflow", "/api/chat/investigate")];

    public static async Task RunAsync(SystemUnderTest system, IReadOnlyList<GoldenQuestion> golden, CancellationToken ct)
    {
        var multi = GoldenSet.Load(Path.Combine(RepoPaths.EvalsDir, "golden-multiproblem.json"));
        using var http = system.App.CreateHttpClient("IcmChatApi", "https");
        http.Timeout = TimeSpan.FromMinutes(5);

        Console.WriteLine("Warm-up request (not measured)...");
        await AnswerEval.AskAsync(http, new GoldenQuestion("warm-up", "warm-up", "Requests to one of our services are slow.", [], null), ct);

        var multiResults = Endpoints.ToDictionary(e => e.Name, _ => new List<(int Round, AnswerResult Result)>());
        for (var round = 1; round <= Rounds; round++)
        {
            await AnswerEval.FlushCacheAsync(system, ct);
            foreach (var q in multi)
            {
                foreach (var (name, path) in Endpoints)
                {
                    var r = await AnswerEval.AskAsync(http, q, ct, path);
                    multiResults[name].Add((round, r));
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"round {round} {q.Id} {name}: {r.StatusCode} {r.LatencyMs / 1000:F1}s answered={r.Answered} cited=[{string.Join(", ", r.Citations.Select(c => c.IncidentId))}] problems={r.Searches?.Count}"));
                }
            }
        }

        Console.WriteLine("Standard golden set through the workflow...");
        await AnswerEval.FlushCacheAsync(system, ct);
        var goldenResults = new List<AnswerResult>();
        foreach (var q in golden)
        {
            var r = await AnswerEval.AskAsync(http, q, ct, "/api/chat/investigate");
            goldenResults.Add(r);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{q.Id}: {r.StatusCode} {r.LatencyMs / 1000:F1}s answered={r.Answered} cited=[{string.Join(", ", r.Citations.Select(c => c.IncidentId))}] problems={r.Searches?.Count}"));
        }

        var goldenSummary = AnswerMetrics.Summarize(goldenResults);
        var pipelineGolden = await LoadPipelineSummaryAsync(ct);
        var report = new
        {
            date = Reports.Today,
            rounds = Rounds,
            multiProblem = multiResults.ToDictionary(kv => kv.Key, kv => Score(kv.Value.Select(x => x.Result).ToList())),
            multiProblemResponses = multiResults.ToDictionary(kv => kv.Key, kv => kv.Value.Select(x => new
            {
                x.Round, x.Result.Question.Id, x.Result.StatusCode, latencyMs = Math.Round(x.Result.LatencyMs), x.Result.Answered,
                cited = x.Result.Citations.Select(c => c.IncidentId), x.Result.Searches, x.Result.Diagnosis,
            })),
            goldenWorkflow = goldenSummary,
            goldenWorkflowProblems = goldenResults.Select(r => new { r.Question.Id, problems = r.Searches?.Count }),
        };

        await Reports.WriteAsync("investigate-local", report, Markdown(multi, multiResults, goldenSummary, goldenResults, pipelineGolden), ct);
    }

    private sealed record MultiScore(int Answers, int CitedBoth, int CitedAtLeastOne, int Refused, int Errors, int WrongCitations,
        int SplitIntoTwoOrMore, double LatencyP50Ms, double LatencyP95Ms);

    private static MultiScore Score(IReadOnlyList<AnswerResult> results) => new(
        results.Count,
        results.Count(r => r.Ok && r.Answered && r.CitesAllExpected),
        results.Count(r => r.Ok && r.Answered && r.CitesExpected),
        results.Count(r => r.Ok && !r.Answered),
        results.Count(r => !r.Ok),
        results.Where(r => r.Ok && r.Answered).SelectMany(r => r.WrongCitations).Count(),
        results.Count(r => r.Searches is { Count: >= 2 }),
        AnswerMetrics.Percentile(results.Select(r => r.LatencyMs).ToList(), 50),
        AnswerMetrics.Percentile(results.Select(r => r.LatencyMs).ToList(), 95));

    /// <summary>The pipeline's numbers on the same golden set, from the M3 answers eval (answers-m3.json), if present.</summary>
    private static async Task<AnswerSummary?> LoadPipelineSummaryAsync(CancellationToken ct)
    {
        var path = Path.Combine(RepoPaths.EvalsDir, "results", "answers-m3.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        return doc.RootElement.GetProperty("summary").Deserialize<AnswerSummary>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static string Markdown(
        IReadOnlyList<GoldenQuestion> multi, Dictionary<string, List<(int Round, AnswerResult Result)>> multiResults,
        AnswerSummary golden, IReadOnlyList<AnswerResult> goldenResults, AnswerSummary? pipeline)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# Investigation eval: pipeline vs workflow");
        sb.AppendLine();
        sb.AppendLine(inv, $"## Two-problem reports ({multi.Count} reports x {Rounds} rounds, empty cache per round)");
        sb.AppendLine();
        sb.AppendLine("| Endpoint | Cited both incidents | Cited at least one | Refused | Errors | Wrong citations | Split into 2+ problems | Latency p50 / p95 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (name, results) in multiResults)
        {
            var s = Score(results.Select(x => x.Result).ToList());
            sb.AppendLine(inv, $"| {name} | {s.CitedBoth}/{s.Answers} | {s.CitedAtLeastOne}/{s.Answers} | {s.Refused} | {s.Errors} | {s.WrongCitations} | {(name == "pipeline" ? "n/a" : $"{s.SplitIntoTwoOrMore}/{s.Answers}")} | {s.LatencyP50Ms / 1000:F1} s / {s.LatencyP95Ms / 1000:F1} s |");
        }

        sb.AppendLine();
        sb.AppendLine("| Report | Expected | " + string.Join(" | ", multiResults.Keys.SelectMany(k => Enumerable.Range(1, Rounds).Select(r => $"{k} r{r}"))) + " |");
        sb.AppendLine("|---|---|" + string.Concat(Enumerable.Repeat("---|", multiResults.Count * Rounds)));
        foreach (var q in multi)
        {
            var cells = multiResults.Values.SelectMany(results => results.Where(x => x.Result.Question.Id == q.Id).OrderBy(x => x.Round).Select(x =>
                !x.Result.Ok ? $"error {x.Result.StatusCode}"
                : !x.Result.Answered ? "refused"
                : (x.Result.CitesAllExpected ? "✅ " : x.Result.CitesExpected ? "½ " : "❌ ") + string.Join(", ", x.Result.Citations.Select(c => c.IncidentId.Replace("incident-", "")))));
            sb.AppendLine("| " + q.Id + " | " + string.Join(", ", q.Expected.Select(e => e.Replace("incident-", ""))) + " | " + string.Join(" | ", cells) + " |");
        }

        sb.AppendLine();
        sb.AppendLine("✅ both expected incidents cited, ½ one of them, numbers are incident numbers.");
        sb.AppendLine();
        sb.AppendLine("## Regression check: standard golden set (one problem per question)");
        sb.AppendLine();
        sb.AppendLine("| Metric | Pipeline (answers-m3) | Workflow |");
        sb.AppendLine("|---|---|---|");
        string P(Func<AnswerSummary, string> f) => pipeline is null ? "n/a" : f(pipeline);
        sb.AppendLine(inv, $"| Answered and cited the expected incident | {P(p => $"{p.AnsweredCorrectly}/{p.Answerable}")} | {golden.AnsweredCorrectly}/{golden.Answerable} |");
        sb.AppendLine(inv, $"| Answerable but refused | {P(p => $"{p.WronglyRefused}/{p.Answerable}")} | {golden.WronglyRefused}/{golden.Answerable} |");
        sb.AppendLine(inv, $"| Near-miss/off-topic correctly refused | {P(p => $"{p.NegativesRefused}/{p.Negatives}")} | {golden.NegativesRefused}/{golden.Negatives} |");
        sb.AppendLine(inv, $"| Citation precision | {P(p => p.CitationPrecision.ToString("P0", inv))} | {golden.CitationPrecision.ToString("P0", inv)} |");
        sb.AppendLine(inv, $"| Errors | {P(p => p.Errors.ToString(inv))} | {golden.Errors} |");
        sb.AppendLine(inv, $"| Latency p50 / p95 | {P(p => $"{p.LatencyP50Ms / 1000:F1} s / {p.LatencyP95Ms / 1000:F1} s")} | {golden.LatencyP50Ms / 1000:F1} s / {golden.LatencyP95Ms / 1000:F1} s |");
        sb.AppendLine(inv, $"| Questions the workflow split into 2+ problems | - | {goldenResults.Count(r => r.Searches is { Count: >= 2 })}/{goldenResults.Count} |");
        return sb.ToString();
    }
}
