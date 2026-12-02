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
