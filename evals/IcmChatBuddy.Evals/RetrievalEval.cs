using System.Globalization;
using System.Text;
using IcmChatApi.Incidents;
using IcmChatApi.Models;
using IcmChatApi.Retrieval;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.VectorData;

namespace IcmChatBuddy.Evals;

/// <summary>Runs every golden question through the production IncidentRetriever with no threshold.</summary>
public static class RetrievalEval
{
    public static async Task RunAsync(SystemUnderTest system, IReadOnlyList<GoldenQuestion> questions, IncidentCatalog catalog, string label, CancellationToken ct)
    {
        // Same registrations as the API's local mode.
        var host = Host.CreateApplicationBuilder();
        host.Logging.SetMinimumLevel(LogLevel.Warning);
        host.Configuration["ConnectionStrings:embeddings"] = system.EmbeddingsConnection;
        host.AddOllamaApiClient("embeddings").AddEmbeddingGenerator();
        host.Services.AddSqliteCollection<string, IcmChunk>(SystemUnderTest.CollectionName, system.VectorStoreConnection);
        using var services = host.Build();

        // No threshold and a long list: every threshold is evaluated offline from the same scores.
        var options = new RetrievalOptions { MinRelevance = 0, MaxIncidents = 10, ScoreKind = VectorScoreKind.CosineDistance };
        var production = new RetrievalOptions();
        var retriever = new IncidentRetriever(
            services.Services.GetRequiredService<VectorStoreCollection<string, IcmChunk>>(), catalog, NullLogger<IncidentRetriever>.Instance, options);

        var results = new List<QuestionResult>(questions.Count);
        foreach (var q in questions)
        {
            var found = await retriever.SearchAsync(q.Question, ct);
            results.Add(new QuestionResult(q, found.Select(r => new RankedIncident(r.IncidentId, r.Score ?? 0)).ToList()));
        }

        var thresholds = Enumerable.Range(0, 13).Select(i => Math.Round(0.30 + i * 0.025, 3)).ToList();
        var summary = RetrievalMetrics.Summarize(results, thresholds, production.MaxIncidents);

        var report = new
        {
            label,
            date = Reports.Today,
            embeddingModel = system.EmbeddingModel,
            chunkCandidates = options.ChunkCandidates,
            currentThreshold = production.MinRelevance,
            summary,
            questions = results.Select(r => new
            {
                r.Question.Id,
                r.Question.Category,
                expected = r.Question.Expected,
                rank = r.Rank,
                expectedRelevance = Reports.Round(r.ExpectedRelevance),
                top = r.Ranked.Take(3).Select(x => new { x.IncidentId, relevance = Reports.Round(x.Relevance) }),
            }),
        };

        await Reports.WriteAsync($"retrieval-{label}", report, Markdown(label, system.EmbeddingModel, production.MinRelevance, summary, results), ct);
    }

    private static string Markdown(string label, string model, double current, RetrievalSummary s, IReadOnlyList<QuestionResult> results)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"# Retrieval eval: {label}");
        sb.AppendLine();
        sb.AppendLine(inv, $"Embedding model `{model}`; {s.Answerable} answerable and {s.Negatives} near-miss/off-topic questions.");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine(inv, $"| Hit@1 | {s.HitAt1:P0} ({Count(s.HitAt1, s.Answerable)}/{s.Answerable}) |");
        sb.AppendLine(inv, $"| Hit@3 | {s.HitAt3:P0} ({Count(s.HitAt3, s.Answerable)}/{s.Answerable}) |");
        sb.AppendLine(inv, $"| Hit@5 | {s.HitAt5:P0} ({Count(s.HitAt5, s.Answerable)}/{s.Answerable}) |");
        sb.AppendLine(inv, $"| MRR | {s.Mrr:F3} |");
        sb.AppendLine();
        sb.AppendLine("## Threshold sweep");
        sb.AppendLine();
        sb.AppendLine(inv, $"Current threshold {current:F3}; recommended (best balanced accuracy, middle of ties) **{s.RecommendedThreshold:F3}**.");
        sb.AppendLine();
        sb.AppendLine("| Threshold | Answerable kept | Answerable refused | Negatives refused | Balanced accuracy |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var p in s.Sweep)
        {
            sb.AppendLine(inv, $"| {p.Threshold:F3} | {p.AnswerableKept}/{s.Answerable} | {p.AnswerableRefused}/{s.Answerable} | {p.NegativesRefused}/{s.Negatives} | {p.BalancedAccuracy:P0} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Per question");
        sb.AppendLine();
        sb.AppendLine("| Id | Expected | Rank | Expected relevance | Top 3 |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var r in results)
        {
            var expected = r.Question.Expected.Length > 0 ? string.Join(", ", r.Question.Expected) : "(refuse)";
            var top = string.Join(", ", r.Ranked.Take(3).Select(x => string.Create(inv, $"{x.IncidentId} {x.Relevance:F2}")));
            sb.AppendLine(inv, $"| {r.Question.Id} | {expected} | {r.Rank?.ToString(inv) ?? "-"} | {r.ExpectedRelevance?.ToString("F2", inv) ?? "-"} | {top} |");
        }

        return sb.ToString();

        static int Count(double rate, int total) => (int)Math.Round(rate * total);
    }
}
