using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace IcmChatBuddy.Web.Chat;

/// <summary>Calls POST /api/chat/stream and turns the server-sent events (and pre-stream errors) into ChatEvents.</summary>
public sealed class ChatApiClient(HttpClient http, ILogger<ChatApiClient> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <param name="clientIp">The browser's address, forwarded so each user gets their own rate-limit bucket.</param>
    /// <param name="investigate">
    /// Several problems in one report: POST /api/chat/investigate (one answer per problem, slower, not streamed).
    /// </param>
    public async IAsyncEnumerable<ChatEvent> AskAsync(
        string query, string? conversationId, string? clientIp, [EnumeratorCancellation] CancellationToken ct,
        bool investigate = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, investigate ? "/api/chat/investigate" : "/api/chat/stream")
        {
            Content = JsonContent.Create(new { query, conversationId }),
        };
        if (clientIp is not null)
        {
            request.Headers.Add("X-Forwarded-For", clientIp);
        }

        // ResponseHeadersRead: read events as they arrive instead of buffering the whole response.
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            yield return new Failed(await DescribeAsync(response, ct));
            yield break;
        }

        if (investigate)
        {
            yield return new Answer(await response.Content.ReadFromJsonAsync<ChatAnswer>(Json, ct)
                                    ?? throw new JsonException("Empty answer."));
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(ct))
        {
            ChatEvent? e = item.EventType switch
            {
                "retrieved" => new Retrieved(Deserialize<RetrievedPayload>(item.Data).Incidents),
                "answer" => new Answer(Deserialize<ChatAnswer>(item.Data)),
                "error" => new Failed(Deserialize<ErrorPayload>(item.Data) is var error ? $"{error.Title} {error.Detail}" : ""),
                _ => null, // unknown event types are ignored: the API may add some later
            };

            if (e is not null)
            {
                yield return e;
            }
        }
    }

    private async Task<string> DescribeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var wait = response.Headers.RetryAfter?.Delta is { } delta ? $" Try again in {Math.Ceiling(delta.TotalSeconds)} seconds." : "";
            return "Too many questions in a short time." + wait;
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return "Please ask a question of 3 to 2000 characters.";
        }

        if (response.StatusCode == HttpStatusCode.BadGateway)
        {
            return "The language model returned an invalid answer. Please try again.";
        }

        logger.LogWarning("Chat API returned {StatusCode}: {Body}", (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        return "The assistant is unavailable right now. Please try again.";
    }

    private static T Deserialize<T>(string data) =>
        JsonSerializer.Deserialize<T>(data, Json) ?? throw new JsonException($"Empty {typeof(T).Name} event.");

    private sealed record RetrievedPayload(IReadOnlyList<RetrievedIncident> Incidents);

    private sealed record ErrorPayload(int Status, string Title, string Detail);
}
