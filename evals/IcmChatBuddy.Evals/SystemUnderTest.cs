using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Data.Sqlite;

namespace IcmChatBuddy.Evals;

/// <summary>The real local system started through the AppHost, ready once every incident is indexed.</summary>
public sealed class SystemUnderTest : IAsyncDisposable
{
    public const string CollectionName = "data-ice-chunks";

    private SystemUnderTest(DistributedApplication app, string vectorStore, string embeddings)
    {
        App = app;
        VectorStoreConnection = vectorStore;
        EmbeddingsConnection = embeddings;
    }

    public DistributedApplication App { get; }
    public string VectorStoreConnection { get; }
    public string EmbeddingsConnection { get; }

    public string EmbeddingModel =>
        EmbeddingsConnection.Split(';').Select(p => p.Split('=', 2))
            .FirstOrDefault(p => p.Length == 2 && p[0].Equals("Model", StringComparison.OrdinalIgnoreCase))?[1] ?? "unknown";

    /// <param name="apiEnvironment">Extra environment variables (configuration) for the API, e.g. a strategy to compare.</param>
    public static async Task<SystemUnderTest> StartAsync(
        int expectedDocuments, bool waitForApi, CancellationToken ct, IReadOnlyDictionary<string, string>? apiEnvironment = null)
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.IcmChatBuddy_AppHost>(ct);
        // One client asking 35 questions back to back is the point of an eval, not abuse: lift the per-client limit.
        builder.CreateResourceBuilder<ProjectResource>("IcmChatApi")
            .WithEnvironment("RateLimiting__PerClientBurst", "1000")
            .WithEnvironment("RateLimiting__PerClientPerMinute", "1000");
        foreach (var (name, value) in apiEnvironment ?? new Dictionary<string, string>())
        {
            builder.CreateResourceBuilder<ProjectResource>("IcmChatApi").WithEnvironment(name, value);
        }
        var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceAsync("ingestionService", KnownResourceStates.Running, ct);
        if (waitForApi)
        {
            await app.ResourceNotifications.WaitForResourceAsync("IcmChatApi", KnownResourceStates.Running, ct);
        }

        var vectorStore = await app.GetConnectionStringAsync("vector-store", ct) ?? throw new InvalidOperationException("No vector-store connection string");
        var embeddings = await app.GetConnectionStringAsync("embeddings", ct) ?? throw new InvalidOperationException("No embeddings connection string");
        await WaitForIngestionAsync(vectorStore, expectedDocuments, ct);
        return new SystemUnderTest(app, vectorStore, embeddings);
    }

    public ValueTask DisposeAsync() => App.DisposeAsync();

    private static async Task WaitForIngestionAsync(string connectionString, int expectedDocuments, CancellationToken ct)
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
}
