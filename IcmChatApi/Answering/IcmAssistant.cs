using System.Text;
using IcmChatApi.Conversations;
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
    private readonly RetrievalOptions _options;

    /// <summary>
    /// Output cap. Measured (M4 eval, 43 generations): p50 146 tokens, largest normal answer 338; one runaway
    /// generation ran to 4,226 tokens (~5 min on CPU) while holding the only model slot. 800 leaves 2x headroom;
    /// a truncated runaway is invalid JSON, so it is retried once and then reported as a 502.
    /// </summary>
    internal const int MaxOutputTokens = 800;

    // Temperature 0: same question + same context => same answer. Needed for repeatable evals (M2) and caching.
    private static readonly ChatOptions Options = new() { Temperature = 0, MaxOutputTokens = MaxOutputTokens };

    public IcmAssistant(
        IChatClient chatClient, IIncidentRetriever retriever, ILogger<IcmAssistant> logger, ChatMetrics metrics,
        RetrievalOptions? retrievalOptions = null)
    {
        _chatClient = chatClient;
        _retriever = retriever;
        _logger = logger;
        _metrics = metrics;
        _options = retrievalOptions ?? new RetrievalOptions();
    }

    /// <param name="onRetrieved">Called once retrieval is done, before the model call: lets a streaming endpoint show
    /// the evidence in ~0.1 s while the answer takes seconds.</param>
    /// <param name="history">Earlier turns of the same conversation, oldest first (empty for a new conversation).</param>
    public async Task<ValidatedAnswer> AskAsync(
        string question, CancellationToken ct, Func<IReadOnlyList<IcmSearchResult>, ValueTask>? onRetrieved = null,
        IReadOnlyList<ConversationTurn>? history = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        // 1. Retrieve in code (not via a tool call): we must see the evidence before deciding to answer.
        history ??= [];
        var retrieved = await RetrieveAsync(question, history, ct);
        return await AnswerFromEvidenceAsync(question, retrieved, history, ct, onRetrieved);
    }

    /// <summary>
    /// Steps 2-3 on evidence retrieved by the caller (e.g. the investigation workflow): refuse without a model call
    /// when there is none, otherwise one typed call whose citations are validated against exactly this evidence.
    /// </summary>
    public async Task<ValidatedAnswer> AnswerFromEvidenceAsync(
        string question, IReadOnlyList<IcmSearchResult> retrieved, IReadOnlyList<ConversationTurn> history,
        CancellationToken ct, Func<IReadOnlyList<IcmSearchResult>, ValueTask>? onRetrieved = null,
        bool recordOutcome = true)
    {
        // recordOutcome = false: the caller answers one request in several parts and records a single outcome itself.
        if (recordOutcome)
        {
            _metrics.RecordRetrievedIncidents(retrieved.Count);
        }

        if (onRetrieved is not null)
        {
            await onRetrieved(retrieved);
        }
        if (retrieved.Count == 0)
        {
            _logger.LogInformation("No relevant incidents retrieved; refusing without calling the model");
            if (recordOutcome)
            {
                _metrics.RecordAnswer(AnswerOutcome.RefusedNothingRetrieved);
            }

            return AnswerValidator.Refusal();
        }

        // 2. One typed LLM call over the retrieved incidents only.
        List<ChatMessage> messages = [new(ChatRole.System, SystemPrompt)];
        foreach (var turn in history)
        {
            // Earlier turns give the model the subject of a follow-up; their incidents are not re-sent as evidence.
            messages.Add(new ChatMessage(ChatRole.User, turn.Question));
            messages.Add(new ChatMessage(ChatRole.Assistant,
                turn.CitedIncidentIds.Count > 0 ? $"{turn.Diagnosis} (sources: {string.Join(", ", turn.CitedIncidentIds)})" : turn.Diagnosis));
        }

        messages.Add(new ChatMessage(ChatRole.User, BuildUserMessage(question, retrieved)));

        IcmAnswer answer;
        UsageDetails? usage;
        try
        {
            (answer, usage) = await GetTypedAnswerAsync(messages, ct);
        }
        catch (AnswerFormatException)
        {
            if (recordOutcome)
            {
                _metrics.RecordAnswer(AnswerOutcome.InvalidModelOutput);
            }

            throw;
        }
        catch (ModelBusyException)
        {
            if (recordOutcome)
            {
                _metrics.RecordAnswer(AnswerOutcome.RejectedBusy);
            }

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

        if (recordOutcome)
        {
            _metrics.RecordAnswer(validated.Answered ? AnswerOutcome.Answered : AnswerOutcome.RefusedNoValidCitation);
        }

        // Token counts as reported by the provider; a cached response reports the usage of the original call.
        _logger.LogInformation(
            "Answered: {Answered}, citations: {CitationCount}, confidence: {Confidence}, input tokens: {InputTokens}, output tokens: {OutputTokens}",
            validated.Answered, validated.Citations.Count, validated.Confidence, usage?.InputTokenCount, usage?.OutputTokenCount);

        return validated;
    }

    private async Task<IReadOnlyList<IcmSearchResult>> RetrieveAsync(
        string question, IReadOnlyList<ConversationTurn> history, CancellationToken ct)
    {
        if (history.Count == 0 || _options.FollowUp == FollowUpRetrieval.CurrentOnly)
        {
            return await _retriever.SearchAsync(question, ct);
        }

        // A follow-up like "how was it fixed?" has no subject of its own: search it together with the previous question.
        var withPrevious = history[^1].Question + " " + question;
        if (_options.FollowUp == FollowUpRetrieval.Combined)
        {
            return await _retriever.SearchAsync(withPrevious, ct);
        }

        // Merge: the new question alone still competes, so a change of topic is not pulled back to the old one.
        var current = _retriever.SearchAsync(question, ct);
        var combined = _retriever.SearchAsync(withPrevious, ct);
        return Merge(await current, await combined, _options.MaxIncidents);
    }

    /// <summary>Best relevance per incident across both searches, highest first, capped.</summary>
    internal static IReadOnlyList<IcmSearchResult> Merge(
        IReadOnlyList<IcmSearchResult> first, IReadOnlyList<IcmSearchResult> second, int maxIncidents) =>
        first.Concat(second)
            .GroupBy(r => r.IncidentId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(r => r.Score ?? double.MinValue)!)
            .OrderByDescending(r => r.Score ?? double.MinValue)
            .Take(maxIncidents)
            .ToList();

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
        - Earlier messages are the conversation so far: use them to understand the question, but cite only incidents provided in the latest message.
        - Always cite every provided incident you used for the diagnosis or the actions. An answer without citations is rejected.
        - If none of the provided incidents is relevant to the question, return an empty citations list.
        - Recommended actions must be actions that were taken in the cited incidents.
        """;
}
