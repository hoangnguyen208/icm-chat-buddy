using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IcmChatApi.Answering;
using IcmChatApi.Controllers;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IcmChatApi.Tests.Controllers;

public class ChatStreamTests
{
    private static readonly IcmSearchResult Incident07 =
        new("incident-07", 0.49, "## Summary ...", "File Storage Unavailability After Metadata Service Upgrade");

    private const string ValidJson =
        """{"diagnosis":"TLS mismatch.","recommendedActions":["Roll back."],"citations":[{"incidentId":"incident-07","reason":"Same symptoms."}]}""";

    private sealed class ThrowingChatClient(Exception exception) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw exception;

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    /// <summary>Runs the streaming action and returns the server-sent events as (event, data) pairs.</summary>
    private static async Task<List<(string Event, JsonElement Data)>> StreamAsync(IChatClient chat, params IcmSearchResult[] retrieved)
    {
        var assistant = new IcmAssistant(chat, new FakeRetriever(retrieved), NullLogger<IcmAssistant>.Instance, TestMetrics.Create().Metrics);
        var controller = new ChatController(assistant, NullLogger<ChatController>.Instance, new ChatRateLimitOptions { BusyRetryAfterSeconds = 7 }, new InMemoryConversationStore());
        var result = controller.AskStream(new ChatRequest { Query = "Why could customers not upload files?" }, CancellationToken.None);

        // Same JSON options as Program.cs.
        var services = new ServiceCollection().AddLogging()
            .ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        http.Response.Body = body;

        await result.ExecuteAsync(http);

        Assert.Equal("text/event-stream", http.Response.ContentType);
        return Encoding.UTF8.GetString(body.ToArray())
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n'))
            .Select(lines => (
                lines.Single(l => l.StartsWith("event: ", StringComparison.Ordinal))["event: ".Length..],
                JsonDocument.Parse(lines.Single(l => l.StartsWith("data: ", StringComparison.Ordinal))["data: ".Length..]).RootElement))
            .ToList();
    }

    [Fact]
    public async Task Streams_retrieved_evidence_then_the_validated_answer()
    {
        var events = await StreamAsync(new FakeChatClient(ValidJson), Incident07);

        Assert.Equal(["retrieved", "answer"], events.Select(e => e.Event));
        var incident = Assert.Single(events[0].Data.GetProperty("incidents").EnumerateArray());
        Assert.Equal("incident-07", incident.GetProperty("incidentId").GetString());
        Assert.Equal("File Storage Unavailability After Metadata Service Upgrade", incident.GetProperty("title").GetString());
        Assert.Equal(0.49, incident.GetProperty("relevance").GetDouble());

        var answer = events[1].Data;
        Assert.True(answer.GetProperty("answered").GetBoolean());
        Assert.Equal("Medium", answer.GetProperty("confidence").GetString()); // enum as text, like POST /api/chat
        Assert.Equal("incident-07", Assert.Single(answer.GetProperty("citations").EnumerateArray()).GetProperty("incidentId").GetString());
    }

    [Fact]
    public async Task Nothing_retrieved_streams_an_empty_retrieval_and_a_refusal()
    {
        var events = await StreamAsync(new FakeChatClient(ValidJson));

        Assert.Equal(["retrieved", "answer"], events.Select(e => e.Event));
        Assert.Empty(events[0].Data.GetProperty("incidents").EnumerateArray());
        Assert.False(events[1].Data.GetProperty("answered").GetBoolean());
        Assert.Equal(AnswerValidator.NotEnoughData, events[1].Data.GetProperty("diagnosis").GetString());
    }

    [Theory]
    [InlineData("format", 502, "The language model returned an invalid answer.")]
    [InlineData("busy", 429, "The service is busy.")]
    [InlineData("other", 500, "An unexpected error occurred.")]
    public async Task Failure_after_retrieval_is_an_error_event_without_exception_details(string kind, int status, string title)
    {
        IChatClient chat = kind switch
        {
            "format" => new FakeChatClient("not json"),
            "busy" => new ThrowingChatClient(new ModelBusyException()),
            _ => new ThrowingChatClient(new InvalidOperationException("secret internal detail")),
        };

        var events = await StreamAsync(chat, Incident07);

        Assert.Equal(["retrieved", "error"], events.Select(e => e.Event));
        var error = events[1].Data;
        Assert.Equal(status, error.GetProperty("status").GetInt32());
        Assert.Equal(title, error.GetProperty("title").GetString());
        Assert.DoesNotContain("secret", error.GetRawText());
    }
}
