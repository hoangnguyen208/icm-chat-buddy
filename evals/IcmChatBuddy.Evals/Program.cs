// Retrieval evaluation over the golden set, against the real local system.
//   dotnet run --project evals/IcmChatBuddy.Evals -- [label]
// Starts the AppHost (Docker: Ollama, SQLite vector store, ingestion), waits for ingestion, then runs every golden
// question through the production IncidentRetriever with no threshold, and writes evals/results/retrieval-<label>.{json,md}.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using IcmChatApi.Incidents;
using IcmChatApi.Models;
using IcmChatApi.Retrieval;
using IcmChatBuddy.Evals;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.VectorData;

const string CollectionName = "data-ice-chunks";
var label = args.Length > 0 ? args[0] : "local";
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
var ct = cts.Token;

var questions = GoldenSet.Load(Path.Combine(RepoPaths.EvalsDir, "golden.json"));
var catalog = new IncidentCatalog(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json"));
Console.WriteLine($"Golden set: {questions.Count} questions; catalog: {catalog.Count} incidents");

// 1. Start the real system.
var appBuilder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.IcmChatBuddy_AppHost>(ct);
await using var app = await appBuilder.BuildAsync(ct);
await app.StartAsync(ct);
await app.ResourceNotifications.WaitForResourceAsync("ingestionService", KnownResourceStates.Running, ct);

var vectorStoreConnection = await app.GetConnectionStringAsync("vector-store", ct) ?? throw new InvalidOperationException("No vector-store connection string");
var embeddingsConnection = await app.GetConnectionStringAsync("embeddings", ct) ?? throw new InvalidOperationException("No embeddings connection string");
await WaitForIngestionAsync(vectorStoreConnection, catalog.Count, ct);

// 2. Same registrations as the API's local mode.
var host = Host.CreateApplicationBuilder();
host.Logging.SetMinimumLevel(LogLevel.Warning);
host.Configuration["ConnectionStrings:embeddings"] = embeddingsConnection;
host.AddOllamaApiClient("embeddings").AddEmbeddingGenerator();
host.Services.AddSqliteCollection<string, IcmChunk>(CollectionName, vectorStoreConnection);
using var services = host.Build();

// No threshold and a long list: every threshold is evaluated offline from the same scores.
var options = new RetrievalOptions { MinRelevance = 0, MaxIncidents = 10, ScoreKind = VectorScoreKind.CosineDistance };
var production = new RetrievalOptions();
var retriever = new IncidentRetriever(
    services.Services.GetRequiredService<VectorStoreCollection<string, IcmChunk>>(), catalog, NullLogger<IncidentRetriever>.Instance, options);

// 3. Retrieve.
var results = new List<QuestionResult>(questions.Count);
foreach (var q in questions)
{
    var found = await retriever.SearchAsync(q.Question, ct);
    results.Add(new QuestionResult(q, found.Select(r => new RankedIncident(r.IncidentId, r.Score ?? 0)).ToList()));
}

var thresholds = Enumerable.Range(0, 13).Select(i => Math.Round(0.30 + i * 0.025, 3)).ToList();
var summary = RetrievalMetrics.Summarize(results, thresholds, production.MaxIncidents);

// 4. Report.
var model = embeddingsConnection.Split(';').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0].Equals("Model", StringComparison.OrdinalIgnoreCase))?[1] ?? "unknown";
var resultsDir = Directory.CreateDirectory(Path.Combine(RepoPaths.EvalsDir, "results")).FullName;
var report = new
{
    label,
    date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    embeddingModel = model,
    chunkCandidates = options.ChunkCandidates,
    currentThreshold = production.MinRelevance,
    summary,
    questions = results.Select(r => new
    {
        r.Question.Id,
        r.Question.Category,
        expected = r.Question.Expected,
        rank = r.Rank,
        expectedRelevance = Round(r.ExpectedRelevance),
        top = r.Ranked.Take(3).Select(x => new { x.IncidentId, relevance = Round(x.Relevance) }),
    }),
};
await File.WriteAllTextAsync(Path.Combine(resultsDir, $"retrieval-{label}.json"),
    JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), ct);

var md = Markdown(label, model, production.MinRelevance, summary, results);
await File.WriteAllTextAsync(Path.Combine(resultsDir, $"retrieval-{label}.md"), md, ct);
Console.WriteLine(md);
return;

static double? Round(double? v) => v is { } x ? Math.Round(x, 3) : null;

static async Task WaitForIngestionAsync(string connectionString, int expectedDocuments, CancellationToken ct)
{
    // Done when every incident has chunks and the chunk count stopped changing (the last file may be mid-write).
    var previous = -1L;
    while (true)
    {
        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(DISTINCT documentid), COUNT(*) FROM \"{CollectionName}\"";
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            var (documents, chunks) = (reader.GetInt64(0), reader.GetInt64(1));
            if (documents >= expectedDocuments && chunks == previous)
            {
                Console.WriteLine($"Ingestion complete: {documents} documents, {chunks} chunks");
                return;
            }

            previous = chunks;
        }
        catch (SqliteException)
        {
            // Collection not created yet.
        }

        await Task.Delay(TimeSpan.FromSeconds(3), ct);
    }
}

static string Markdown(string label, string model, double current, RetrievalSummary s, IReadOnlyList<QuestionResult> results)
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
