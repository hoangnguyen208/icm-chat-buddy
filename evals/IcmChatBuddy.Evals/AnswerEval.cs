using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.Testing;
using StackExchange.Redis;

namespace IcmChatBuddy.Evals;

/// <summary>Asks every golden question through the real API over HTTP and scores the responses.</summary>
public static class AnswerEval
{
    private const string WarmUpQuestion = "Requests to one of our services are slow. Where should we start looking?";

    public static async Task RunAsync(SystemUnderTest system, IReadOnlyList<GoldenQuestion> questions, string label, CancellationToken ct)
    {
        using var http = system.App.CreateHttpClient("IcmChatApi", "https");
        http.Timeout = TimeSpan.FromMinutes(5); // CPU inference

        // The first LLM call loads the model into memory; keep that cold start out of the latency numbers.
        Console.WriteLine("Warm-up request (not measured)...");
        await AskAsync(http, new GoldenQuestion("warm-up", "warm-up", WarmUpQuestion, [], null), ct);

        // The API caches LLM responses in Redis; a cache hit would report fake latency. Start from an empty cache.
        await FlushCacheAsync(system, ct);

        var results = new List<AnswerResult>(questions.Count);
        foreach (var q in questions)
        {
            var result = await AskAsync(http, q, ct);
            results.Add(result);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{q.Id}: {result.StatusCode} {result.LatencyMs / 1000:F1}s answered={result.Answered} cited=[{string.Join(", ", result.Citations.Select(c => c.IncidentId))}]"));
        }

        var summary = AnswerMetrics.Summarize(results);
        var report = new
        {
            label,
            date = Reports.Today,
            embeddingModel = system.EmbeddingModel,
            summary,
            // Full responses, so answer quality can be judged later without generating them again.
            questions = results.Select(r => new
            {
                r.Question.Id,
                r.Question.Category,
                r.Question.Question,
                expected = r.Question.Expected,
                r.StatusCode,
                latencyMs = Math.Round(r.LatencyMs),
                r.Answered,
                r.Confidence,
                r.Diagnosis,
                r.RecommendedActions,
                citations = r.Citations.Select(c => new { c.IncidentId, relevance = Reports.Round(c.Relevance), c.Reason }),
            }),
        };

        await Reports.WriteAsync($"answers-{label}", report, Markdown(label, summary, results), ct);
    }

    internal static async Task FlushCacheAsync(SystemUnderTest system, CancellationToken ct)
    {
        var connectionString = await system.App.GetConnectionStringAsync("cache", ct)
                               ?? throw new InvalidOperationException("No cache connection string");
        var options = ConfigurationOptions.Parse(connectionString);
        options.AllowAdmin = true;
        await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
        foreach (var endpoint in redis.GetEndPoints())
        {
            await redis.GetServer(endpoint).FlushAllDatabasesAsync();
        }

        Console.WriteLine("Response cache flushed");
    }

    internal static async Task<AnswerResult> AskAsync(HttpClient http, GoldenQuestion q, CancellationToken ct, string path = "/api/chat")
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await http.PostAsJsonAsync(path, new { query = q.Question }, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        stopwatch.Stop();

        var status = (int)response.StatusCode;
        if (status != 200)
        {
            return new AnswerResult(q, status, stopwatch.Elapsed.TotalMilliseconds, false, "", [], [], null);
        }

        var json = JsonDocument.Parse(body).RootElement;
        return new AnswerResult(
            q,
            status,
            stopwatch.Elapsed.TotalMilliseconds,
            json.GetProperty("answered").GetBoolean(),
            json.GetProperty("diagnosis").GetString() ?? "",
            json.GetProperty("recommendedActions").EnumerateArray().Select(a => a.GetString() ?? "").ToList(),
            json.GetProperty("citations").EnumerateArray().Select(c => new CitedIncident(
                c.GetProperty("incidentId").GetString() ?? "",
                c.TryGetProperty("relevance", out var rel) && rel.ValueKind == JsonValueKind.Number ? rel.GetDouble() : null,
                c.GetProperty("reason").GetString() ?? "")).ToList(),
            json.GetProperty("confidence").GetString(),
            json.TryGetProperty("searches", out var searches) ? searches.EnumerateArray().Select(s => s.GetString() ?? "").ToList() : null);
    }

    private static string Markdown(string label, AnswerSummary s, IReadOnlyList<AnswerResult> results)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"# Answer eval: {label}");
        sb.AppendLine();
        sb.AppendLine(inv, $"{s.Answerable} answerable and {s.Negatives} near-miss/off-topic questions through `POST /api/chat`, one at a time, empty response cache, after one unmeasured warm-up request.");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine(inv, $"| Answered and cited the expected incident | {s.AnsweredCorrectly}/{s.Answerable} |");
        sb.AppendLine(inv, $"| Answered without citing the expected incident | {s.AnsweredWithoutExpected}/{s.Answerable} |");
        sb.AppendLine(inv, $"| Answerable but refused | {s.WronglyRefused}/{s.Answerable} |");
        sb.AppendLine(inv, $"| Near-miss/off-topic correctly refused | {s.NegativesRefused}/{s.Negatives} |");
        sb.AppendLine(inv, $"| Citation precision (answerable) | {s.CitationPrecision:P0} ({s.Citations - s.WrongCitations}/{s.Citations}) |");
        sb.AppendLine(inv, $"| Errors (of which 502 invalid model output) | {s.Errors} ({s.Errors502}) |");
        sb.AppendLine(inv, $"| Latency p50 / p95, all requests | {s.LatencyP50Ms / 1000:F1} s / {s.LatencyP95Ms / 1000:F1} s |");
        sb.AppendLine(inv, $"| Latency p50 / p95, answered (LLM called) | {s.LlmLatencyP50Ms / 1000:F1} s / {s.LlmLatencyP95Ms / 1000:F1} s |");
        sb.AppendLine(inv, $"| Confidence | {string.Join(", ", s.ConfidenceCounts.Select(kv => $"{kv.Key} {kv.Value}"))} |");
        sb.AppendLine();
        sb.AppendLine("## Per question");
        sb.AppendLine();
        sb.AppendLine("| Id | Expected | Status | Latency | Answered | Cited | Confidence |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            var expected = r.Question.Expected.Length > 0 ? string.Join(", ", r.Question.Expected) : "(refuse)";
            var cited = string.Join(", ", r.Citations.Select(c =>
                r.WrongCitations.Contains(c) ? $"**{c.IncidentId}**" : c.IncidentId)); // bold = wrong citation
            sb.AppendLine(inv, $"| {r.Question.Id} | {expected} | {r.StatusCode} | {r.LatencyMs / 1000:F1} s | {(r.Answered ? "yes" : "no")} | {cited} | {r.Confidence} |");
        }

        sb.AppendLine();
        sb.AppendLine("Bold citations are neither the expected incident nor listed as related (`also`) in the golden set.");
        return sb.ToString();
    }
}
