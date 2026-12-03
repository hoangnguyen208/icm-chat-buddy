using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace IcmChatBuddy.Evals;

/// <summary>
/// Asks the golden questions to an already running pre-M1 API (free-text {message, status} responses) and compares it
/// with the current answer eval. The baseline is started separately from its own git worktree (see evals/README.md).
/// </summary>
public static class BaselineEval
{
    private const string WarmUpQuestion = "Requests to one of our services are slow. Where should we start looking?";
    private const string RefusalText = "Not enough data in ICM history"; // defined by the baseline's own system prompt

    /// <summary>Asks the running baseline API, then scores. Pass rescore=true to score the saved responses again instead.</summary>
    public static async Task RunAsync(Uri? apiBase, IReadOnlyList<GoldenQuestion> questions, string label, CancellationToken ct)
    {
        var raw = apiBase is null ? LoadSaved(questions, label) : await AskAllAsync(apiBase, questions, ct);
        var titles = LoadTitles();

        var results = new List<AnswerResult>(raw.Count);
        var texts = new Dictionary<string, (string Message, IReadOnlyList<string> Invented)>();
        foreach (var (q, status, latencyMs, message) in raw)
        {
            var answered = status == 200 && !message.Contains(RefusalText, StringComparison.OrdinalIgnoreCase);
            var found = TextCitations.Extract(message, titles);
            results.Add(new AnswerResult(q, status, latencyMs, answered, message, [],
                answered ? found.Mentioned.Select(id => new CitedIncident(id, null, "mentioned in text")).ToList() : [], null));
            texts[q.Id] = (message, found.Invented);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{q.Id}: {status} {latencyMs / 1000:F1}s answered={answered} mentioned=[{string.Join(", ", found.Mentioned)}] invented=[{string.Join(", ", found.Invented)}]"));
        }

        var summary = AnswerMetrics.Summarize(results);
        var withInvented = results.Count(r => texts[r.Question.Id].Invented.Count > 0);
        var report = new
        {
            label,
            date = Reports.Today,
            note = "Free-text baseline: an incident counts as cited if its ID or title is mentioned anywhere in the response.",
            summary,
            responsesWithInventedIds = withInvented,
            questions = results.Select(r => new
            {
                r.Question.Id,
                r.Question.Category,
                r.Question.Question,
                expected = r.Question.Expected,
                r.StatusCode,
                latencyMs = Math.Round(r.LatencyMs),
                r.Answered,
                mentioned = r.Citations.Select(c => c.IncidentId),
                invented = texts[r.Question.Id].Invented,
                message = texts[r.Question.Id].Message,
            }),
        };

        await Reports.WriteAsync($"answers-{label}", report, Comparison(label, summary, withInvented, results.Count), ct);
    }

    private static async Task<List<(GoldenQuestion Q, int Status, double LatencyMs, string Message)>> AskAllAsync(
        Uri apiBase, IReadOnlyList<GoldenQuestion> questions, CancellationToken ct)
    {
        using var http = new HttpClient { BaseAddress = apiBase, Timeout = TimeSpan.FromMinutes(5) };
        Console.WriteLine("Warm-up request (not measured)...");
        (await http.PostAsJsonAsync("/api/chat", new { query = WarmUpQuestion }, ct)).Dispose();

        var raw = new List<(GoldenQuestion, int, double, string)>(questions.Count);
        foreach (var q in questions)
        {
            var stopwatch = Stopwatch.StartNew();
            using var response = await http.PostAsJsonAsync("/api/chat", new { query = q.Question }, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            stopwatch.Stop();

            var status = (int)response.StatusCode;
            var message = status == 200 ? JsonDocument.Parse(body).RootElement.GetProperty("message").GetString() ?? "" : "";
            raw.Add((q, status, stopwatch.Elapsed.TotalMilliseconds, message));
        }

        return raw;
    }

    /// <summary>Responses saved by an earlier run, so scoring rules can change without asking the slow baseline again.</summary>
    private static List<(GoldenQuestion Q, int Status, double LatencyMs, string Message)> LoadSaved(IReadOnlyList<GoldenQuestion> questions, string label)
    {
        var byId = questions.ToDictionary(q => q.Id);
        var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(Reports.ResultsDir, $"answers-{label}.json"))).RootElement;
        return saved.GetProperty("questions").EnumerateArray().Select(q => (
            byId[q.GetProperty("id").GetString()!],
            q.GetProperty("statusCode").GetInt32(),
            q.GetProperty("latencyMs").GetDouble(),
            q.GetProperty("message").GetString() ?? "")).ToList();
    }

    /// <summary>Side-by-side with the current answer eval (results/answers-local.json).</summary>
    private static string Comparison(string label, AnswerSummary before, int beforeInvented, int total)
    {
        var currentJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(Reports.ResultsDir, "answers-local.json"))).RootElement;
        var after = currentJson.GetProperty("summary").Deserialize<AnswerSummary>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var titles = LoadTitles();
        var afterInvented = currentJson.GetProperty("questions").EnumerateArray().Count(q =>
        {
            var text = q.GetProperty("diagnosis").GetString() + "\n" +
                       string.Join("\n", q.GetProperty("recommendedActions").EnumerateArray().Select(a => a.GetString())) + "\n" +
                       string.Join("\n", q.GetProperty("citations").EnumerateArray().Select(c => c.GetProperty("incidentId").GetString() + " " + c.GetProperty("reason").GetString()));
            return TextCitations.Extract(text, titles).Invented.Count > 0;
        });

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"# Before / after M1: `{label}` vs current");
        sb.AppendLine();
        sb.AppendLine(inv, $"Same {before.Answerable + before.Negatives} golden questions, same local models (llama3.2, all-minilm), one request at a time after one unmeasured warm-up.");
        sb.AppendLine("Before = git tag `pre-m1-baseline` (tool-calling agent, free-text answer). After = current (`answers-local.json`).");
        sb.AppendLine("The baseline is scored leniently: an incident counts as cited if its ID or exact title appears anywhere in the text.");
        sb.AppendLine();
        sb.AppendLine("| Metric | Before | After |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine(inv, $"| Answered and cited the expected incident | {before.AnsweredCorrectly}/{before.Answerable} | {after.AnsweredCorrectly}/{after.Answerable} |");
        sb.AppendLine(inv, $"| Answerable but refused | {before.WronglyRefused}/{before.Answerable} | {after.WronglyRefused}/{after.Answerable} |");
        sb.AppendLine(inv, $"| Near-miss/off-topic correctly refused | {before.NegativesRefused}/{before.Negatives} | {after.NegativesRefused}/{after.Negatives} |");
        sb.AppendLine(inv, $"| Responses containing invented incident IDs | {beforeInvented}/{total} | {afterInvented}/{after.Answerable + after.Negatives} |");
        sb.AppendLine(inv, $"| Citation precision (answerable) | {Precision(before)} | {Precision(after)} |");
        sb.AppendLine(inv, $"| Errors | {before.Errors} | {after.Errors} |");
        sb.AppendLine(inv, $"| Latency p50 / p95, all requests | {before.LatencyP50Ms / 1000:F1} s / {before.LatencyP95Ms / 1000:F1} s | {after.LatencyP50Ms / 1000:F1} s / {after.LatencyP95Ms / 1000:F1} s |");
        sb.AppendLine(inv, $"| Latency p50 / p95, answered | {before.LlmLatencyP50Ms / 1000:F1} s / {before.LlmLatencyP95Ms / 1000:F1} s | {after.LlmLatencyP50Ms / 1000:F1} s / {after.LlmLatencyP95Ms / 1000:F1} s |");
        sb.AppendLine();
        sb.AppendLine(inv, $"Per-question responses of the baseline, with mentioned and invented IDs: `answers-{label}.json`.");
        return sb.ToString();

        static string Precision(AnswerSummary s) => s.Citations == 0
            ? "-"
            : string.Create(CultureInfo.InvariantCulture, $"{s.CitationPrecision:P0} ({s.Citations - s.WrongCitations}/{s.Citations})");
    }

    private static Dictionary<string, string> LoadTitles()
    {
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json")))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                var d = JsonDocument.Parse(line).RootElement;
                titles[d.GetProperty("id").GetString()!] = d.GetProperty("title").GetString()!;
            }
        }

        return titles;
    }
}
