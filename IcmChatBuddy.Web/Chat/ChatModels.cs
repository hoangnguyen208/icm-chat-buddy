namespace IcmChatBuddy.Web.Chat;

// The UI's own copy of the API contract (POST /api/chat/stream): the UI depends on the wire format, not on API code.

public sealed record RetrievedIncident(string IncidentId, string? Title, double? Relevance);

public sealed record ChatCitation(string IncidentId, string? Title, string Reason, double? Relevance);

public sealed record ChatAnswer(
    bool Answered,
    string Diagnosis,
    IReadOnlyList<string> RecommendedActions,
    IReadOnlyList<ChatCitation> Citations,
    string Confidence,
    string ConversationId,
    IReadOnlyList<string>? Searches = null); // investigation only: the problems the report was split into

/// <summary>What the stream delivered so far, in order: Retrieved, then Answer or Failed.</summary>
public abstract record ChatEvent;

public sealed record Retrieved(IReadOnlyList<RetrievedIncident> Incidents) : ChatEvent;

public sealed record Answer(ChatAnswer Value) : ChatEvent;

/// <summary>Anything the user should see instead of an answer: validation, rate limit, busy model, model failure.</summary>
public sealed record Failed(string Message) : ChatEvent;
