namespace IcmChatApi.Models;

public record IcmSearchResult(string IncidentId, double? Score, string Content, string? Title);