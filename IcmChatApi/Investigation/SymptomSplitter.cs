using System.Text.Json;
using IcmChatApi.RateLimiting;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace IcmChatApi.Investigation;

/// <summary>The model's structured output: one search phrase per distinct problem in the report.</summary>
public sealed record SymptomList(IReadOnlyList<string> Symptoms);

/// <summary>
/// Splits a report with several problems ("checkout is slow AND emails are late") into one search phrase per
/// problem. An agent with typed output, not tools: the spike showed llama3.2 calls tools but never splits a question
/// on its own (4 of 4 runs), while structured output is something it does reliably.
/// </summary>
public sealed class SymptomSplitter
{
    public const int MaxSymptoms = 3;

    internal const string Instructions =
        """
        You split an IT incident report into its distinct problems, to search a database of past incidents.
        A problem is one thing that is broken. Several symptoms of the same broken thing are ONE problem.
        Ignore anything the report says works normally. Never invent problems. At most 3.
        Each phrase must be a full sentence that stands alone: affected service or feature, symptom, and the recent change.

        Examples:
        Report: Since the deploy, checkout is slow and emails arrive hours late; push notifications are fine.
        Symptoms: ["Checkout is very slow since the deploy", "Emails arrive hours late since the deploy"]

        Report: Users cannot sign in and get 401 errors after we rotated a certificate.
        Symptoms: ["Users cannot sign in and get 401 errors after a certificate rotation"]

        Report: Search results are stale but the rest of the site works.
        Symptoms: ["Search results are stale"]
        """;

    /// <summary>A list of at most 3 short phrases; the cap stops a runaway generation (see IcmAssistant.MaxOutputTokens).</summary>
    internal const int MaxOutputTokens = 300;

    // Temperature 0: same report => same split (repeatable evals, cacheable).
    private static readonly ChatClientAgentRunOptions RunOptions = new(new ChatOptions { Temperature = 0, MaxOutputTokens = MaxOutputTokens });

    private readonly ChatClientAgent _agent;
    private readonly ILogger<SymptomSplitter> _logger;

    public SymptomSplitter(IChatClient chatClient, ILogger<SymptomSplitter> logger)
    {
        _agent = new ChatClientAgent(chatClient, Instructions, name: "symptom-splitter");
        _logger = logger;
    }

    /// <summary>Distinct symptoms, at most <see cref="MaxSymptoms"/>; empty when the model's output is unusable.</summary>
    public async Task<IReadOnlyList<string>> SplitAsync(string question, string? previousQuestion, CancellationToken ct)
    {
        var report = previousQuestion is null ? question : $"Earlier question: {previousQuestion}\nNew question: {question}";
        try
        {
            var response = await _agent.RunAsync<SymptomList>(report, options: RunOptions, cancellationToken: ct);
            return Clean(response.Result?.Symptoms);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException && ex is not ModelBusyException)
        {
            // An unusable split is not an error for the user: the caller falls back to searching the question as is.
            _logger.LogWarning(ex, "Symptom split failed; searching the question as is");
            return [];
        }
    }

    internal static IReadOnlyList<string> Clean(IReadOnlyList<string>? symptoms) =>
        (symptoms ?? [])
            .Select(s => s?.Trim() ?? "")
            .Where(s => s.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxSymptoms)
            .ToList();
}
