using System.Text;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Retrieval;
using IcmChatApi.Telemetry;
using Microsoft.Extensions.AI;

namespace IcmChatApi.Answering;

/// <summary>Thrown when the model's output can't be parsed into <see cref="IcmAnswer"/> after retrying.</summary>
public sealed class AnswerFormatException(string message) : Exception(message);

/// <summary>
/// Answers an incident question: retrieve in code, refuse without an LLM call when nothing is relevant,
/// otherwise make ONE typed LLM call over the retrieved incidents and validate its citations.
/// </summary>
public sealed class IcmAssistant
{
    // A small model occasionally emits malformed JSON; one retry fixes most of those cases.
    internal const int MaxAttempts = 2;

    private readonly IChatClient _chatClient;
    private readonly IIncidentRetriever _retriever;
    private readonly ILogger<IcmAssistant> _logger;
    private readonly ChatMetrics _metrics;

    // Temperature 0: same question + same context => same answer. Needed for repeatable evals (M2) and caching.
    private static readonly ChatOptions Options = new() { Temperature = 0 };

    public IcmAssistant(IChatClient chatClient, IIncidentRetriever retriever, ILogger<IcmAssistant> logger, ChatMetrics metrics)
    {
        _chatClient = chatClient;
        _retriever = retriever;
        _logger = logger;
        _metrics = metrics;
    }

    /// <param name="onRetrieved">Called once retrieval is done, before the model call: lets a streaming endpoint show
    /// the evidence in ~0.1 s while the answer takes seconds.</param>
    public async Task<ValidatedAnswer> AskAsync(
        string question, CancellationToken ct, Func<IReadOnlyList<IcmSearchResult>, ValueTask>? onRetrieved = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        // 1. Retrieve in code (not via a tool call): we must see the evidence before deciding to answer.
        var retrieved = await _retriever.SearchAsync(question, ct);
        _metrics.RecordRetrievedIncidents(retrieved.Count);
        if (onRetrieved is not null)
        {
            await onRetrieved(retrieved);
        }
        if (retrieved.Count == 0)
        {
            _logger.LogInformation("No relevant incidents retrieved; refusing without calling the model");
            _metrics.RecordAnswer(AnswerOutcome.RefusedNothingRetrieved);
            return AnswerValidator.Refusal();
        }

        // 2. One typed LLM call over the retrieved incidents only.
        List<ChatMessage> messages =
        [
            new(ChatRole.System, SystemPrompt),
            new(ChatRole.User, BuildUserMessage(question, retrieved)),
        ];

        IcmAnswer answer;
        UsageDetails? usage;
        try
        {
            (answer, usage) = await GetTypedAnswerAsync(messages, ct);
        }
        catch (AnswerFormatException)
        {
            _metrics.RecordAnswer(AnswerOutcome.InvalidModelOutput);
            throw;
        }
        catch (ModelBusyException)
        {
            _metrics.RecordAnswer(AnswerOutcome.RejectedBusy);
            throw;
        }

        // 3. The model's output is untrusted: keep only citations of incidents we actually retrieved.
        var validated = AnswerValidator.Validate(answer, retrieved);
        if (validated.DroppedCitationIds.Count > 0)
        {
            _logger.LogWarning("Dropped citations of incidents that were not retrieved: {DroppedCitationIds}",
                validated.DroppedCitationIds);
        }

        if (!validated.Answered)
        {
            // Retrieval found evidence but the model produced no usable citation (the eval showed small models
            // often leave citations empty after a correct diagnosis). Distinct from the "nothing retrieved" refusal.
            _logger.LogWarning(
                "Model cited none of the {RetrievedCount} retrieved incidents ({RetrievedIds}); refusing",
                retrieved.Count, retrieved.Select(r => r.IncidentId));
        }

        _metrics.RecordAnswer(validated.Answered ? AnswerOutcome.Answered : AnswerOutcome.RefusedNoValidCitation);

        // Token counts as reported by the provider; a cached response reports the usage of the original call.
        _logger.LogInformation(
            "Answered: {Answered}, citations: {CitationCount}, confidence: {Confidence}, input tokens: {InputTokens}, output tokens: {OutputTokens}",
            validated.Answered, validated.Citations.Count, validated.Confidence, usage?.InputTokenCount, usage?.OutputTokenCount);

        return validated;
    }

    private async Task<(IcmAnswer Answer, UsageDetails? Usage)> GetTypedAnswerAsync(List<ChatMessage> messages, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var response = await _chatClient.GetResponseAsync<IcmAnswer>(messages, Options, cancellationToken: ct);
            if (response.TryGetResult(out var answer) && answer is not null)
            {
                return (answer, response.Usage);
            }

            _logger.LogWarning("Model output is not a valid IcmAnswer (attempt {Attempt}/{MaxAttempts}): {Output}",
                attempt, MaxAttempts, Truncate(response.Text, 500));
        }

        throw new AnswerFormatException($"Model output could not be parsed as {nameof(IcmAnswer)} after {MaxAttempts} attempts.");
    }

    internal static string BuildUserMessage(string question, IReadOnlyList<IcmSearchResult> incidents)
    {
        // Delimit each incident so the model can tell sources apart and copy IDs exactly,
        // and so text inside an incident is clearly data, not instructions.
        var sb = new StringBuilder("Historical incidents:\n\n");
        foreach (var incident in incidents)
        {
            sb.Append("<incident id=\"").Append(incident.IncidentId).Append('"');
            if (incident.Title is { } title)
            {
                sb.Append(" title=\"").Append(title).Append('"');
            }

            sb.Append(">\n").Append(incident.Content.Trim()).Append("\n</incident>\n\n");
        }

        sb.Append("Question: ").Append(question.Trim());
        return sb.ToString();
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "...";

    internal const string SystemPrompt =
        """
        You are ICM Buddy, an assistant that helps engineers diagnose IT incidents using ONLY the historical ICM incidents provided in the user message.

        Rules:
        - Use only facts stated in the provided incidents. Do not use outside knowledge. Do not guess.
        - Cite only incident IDs that appear in the provided incidents, copied exactly (for example: incident-03).
        - Cite only incidents that actually support the diagnosis. Leave out provided incidents that are unrelated to the question.
        - Always cite every provided incident you used for the diagnosis or the actions. An answer without citations is rejected.
        - If none of the provided incidents is relevant to the question, return an empty citations list.
        - Recommended actions must be actions that were taken in the cited incidents.
        """;
}
