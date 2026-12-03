using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

namespace IcmChatBuddy.IntegrationTests;

/// <summary>
/// Starts the whole system (Redis, Ollama + models, SQLite vector store, ingestion, API) through the AppHost
/// and asks real questions. Needs Docker and takes minutes on CPU, so it only runs when RUN_INTEGRATION=1.
/// </summary>
public class EndToEndTests
{
    // Covers pulling the Ollama models on a fresh machine. The Ollama container image itself (~9 GB) can take longer:
    // pre-pull it once (docker pull ollama/ollama:<tag used by CommunityToolkit.Aspire.Hosting.Ollama>) before the first run.
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan IngestionTimeout = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task Answers_with_a_real_incident_citation_and_refuses_an_off_topic_question()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("RUN_INTEGRATION") == "1",
            "Set RUN_INTEGRATION=1 to run (needs Docker; starts Ollama).");

        var ct = TestContext.Current.CancellationToken;
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.IcmChatBuddy_AppHost>(ct);
        // The test polls while ingestion runs; that is not abuse, so lift the per-client limit.
        builder.CreateResourceBuilder<ProjectResource>("IcmChatApi")
            .WithEnvironment("RateLimiting__PerClientBurst", "1000")
            .WithEnvironment("RateLimiting__PerClientPerMinute", "1000");
        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);

        await app.ResourceNotifications
            .WaitForResourceAsync("IcmChatApi", KnownResourceStates.Running, ct)
            .WaitAsync(StartupTimeout, ct);

        using var http = app.CreateHttpClient("IcmChatApi", "https");
        http.Timeout = TimeSpan.FromMinutes(5); // CPU inference

        // Ingestion runs in the background; until it has written the chunks, retrieval finds nothing and the API refuses.
        var answer = await AskUntilAnsweredAsync(http,
            "What was the cause of product detail pages intermittently returning 500 errors and timeouts during a large sale event?", ct);

        Assert.True(answer.GetProperty("answered").GetBoolean());
        var cited = answer.GetProperty("citations").EnumerateArray().Select(c => c.GetProperty("incidentId").GetString()).ToList();
        Assert.Contains("incident-03", cited);

        var offTopic = await AskAsync(http, "How do I configure Kubernetes pod autoscaling for a GPU training workload?", ct);
        Assert.False(offTopic.GetProperty("answered").GetBoolean());
        Assert.Equal("Not enough data in ICM history", offTopic.GetProperty("diagnosis").GetString());
        Assert.Empty(offTopic.GetProperty("citations").EnumerateArray());
    }

    private static async Task<JsonElement> AskUntilAnsweredAsync(HttpClient http, string question, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + IngestionTimeout;
        while (true)
        {
            var answer = await AskAsync(http, question, ct);
            if (answer.GetProperty("answered").GetBoolean() || DateTime.UtcNow > deadline)
            {
                return answer;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private static async Task<JsonElement> AskAsync(HttpClient http, string question, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("/api/chat", new { query = question }, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
