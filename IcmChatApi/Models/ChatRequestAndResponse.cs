using System.ComponentModel.DataAnnotations;
using IcmChatApi.Answering;

namespace IcmChatApi.Models;

public sealed class ChatRequest
{
    // [ApiController] turns a failed validation into an automatic 400 ProblemDetails.
    [Required, StringLength(2000, MinimumLength = 3)]
    public string Query { get; set; } = string.Empty;

    /// <summary>Continue a conversation: the conversationId of an earlier answer. Omit to start a new one.</summary>
    [RegularExpression("^[A-Za-z0-9-]{1,64}$")]
    public string? ConversationId { get; set; }
}

/// <summary>
/// Public API contract for POST /api/chat. Answered = false means "not enough data in ICM history".
/// Send ConversationId with the next question to ask a follow-up.
/// </summary>
public sealed record ChatAnswer(
    bool Answered,
    string Diagnosis,
    IReadOnlyList<string> RecommendedActions,
    IReadOnlyList<ChatCitation> Citations,
    Confidence Confidence,
    string ConversationId)
{
    // Internal diagnostics (e.g. dropped hallucinated citation IDs) stay in logs, not in the public contract.
    public static ChatAnswer From(ValidatedAnswer answer, string conversationId) => new(
        answer.Answered,
        answer.Diagnosis,
        answer.RecommendedActions,
        answer.Citations.Select(c => new ChatCitation(c.IncidentId, c.Title, c.Reason, c.Relevance)).ToList(),
        answer.Confidence,
        conversationId);
}

public sealed record ChatCitation(string IncidentId, string? Title, string Reason, double? Relevance);

/// <summary>
/// Server-sent event payloads of POST /api/chat/stream, in order: "retrieved", then "answer" or "error".
/// The answer is the same validated ChatAnswer as POST /api/chat: nothing unvalidated is ever streamed.
/// </summary>
public sealed record RetrievedEvent(IReadOnlyList<RetrievedIncident> Incidents);

public sealed record RetrievedIncident(string IncidentId, string? Title, double? Relevance);

/// <summary>A failure after the stream started (HTTP 200 already sent): same fields as ProblemDetails.</summary>
public sealed record StreamError(int Status, string Title, string Detail);
