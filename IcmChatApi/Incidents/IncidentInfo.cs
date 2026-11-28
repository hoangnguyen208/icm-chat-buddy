using System.Text.Json.Serialization;

namespace IcmChatApi.Incidents;

public record IncidentInfo(
    [property: JsonPropertyName("id")] string Id, 
    [property: JsonPropertyName("title")] string Title, 
    [property: JsonPropertyName("service")] string Service
);
