using System.ComponentModel.DataAnnotations;
using IcmChatApi.Answering;

namespace IcmChatApi.Models;

public sealed class ChatRequest
{
    // [ApiController] turns a failed validation into an automatic 400 ProblemDetails.
    [Required, StringLength(2000, MinimumLength = 3)]
    public string Query { get; set; } = string.Empty;
}

/// <summary>Public API contract for POST /api/chat. Answered = false means "not enough data in ICM history".</summary>
public sealed record ChatAnswer(
    bool Answered,
    string Diagnosis,
    IReadOnlyList<string> RecommendedActions,
    IReadOnlyList<ChatCitation> Citations,
    Confidence Confidence)
{
    // Internal diagnostics (e.g. dropped hallucinated citation IDs) stay in logs, not in the public contract.
    public static ChatAnswer From(ValidatedAnswer answer) => new(
        answer.Answered,
        answer.Diagnosis,
        answer.RecommendedActions,
        answer.Citations.Select(c => new ChatCitation(c.IncidentId, c.Title, c.Reason, c.Relevance)).ToList(),
        answer.Confidence);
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
