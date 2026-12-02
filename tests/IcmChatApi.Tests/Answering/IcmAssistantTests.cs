using IcmChatApi.Answering;
using IcmChatApi.Models;
using IcmChatApi.Retrieval;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using ChatResponse = Microsoft.Extensions.AI.ChatResponse;

namespace IcmChatApi.Tests.Answering;

public class IcmAssistantTests
{
    private static readonly IcmSearchResult Incident07 =
        new("incident-07", 0.49, "## Summary\nCustomers could not upload or download files...", "File Storage Unavailability After Metadata Service Upgrade");

    private const string ValidJson =
        """{"diagnosis":"TLS mismatch after the metadata service upgrade.","recommendedActions":["Roll back the deployment."],"citations":[{"incidentId":"incident-07","reason":"Same symptoms."}]}""";

    private static IcmAssistant CreateAssistant(FakeChatClient chat, params IcmSearchResult[] retrieved) =>
        new(chat, new FakeRetriever(retrieved), NullLogger<IcmAssistant>.Instance);

    [Fact]
    public async Task Nothing_retrieved_refuses_without_calling_the_model()
    {
        var chat = new FakeChatClient(ValidJson);

        var result = await CreateAssistant(chat).AskAsync("How do I autoscale GPU pods?", CancellationToken.None);

        Assert.False(result.Answered);
        Assert.Equal(AnswerValidator.NotEnoughData, result.Diagnosis);
        Assert.Equal(0, chat.Calls);
    }

    [Fact]
    public async Task Valid_typed_answer_is_validated_against_retrieval()
    {
        var chat = new FakeChatClient(ValidJson);

        var result = await CreateAssistant(chat, Incident07).AskAsync("Why could customers not upload files?", CancellationToken.None);

        Assert.True(result.Answered);
        var citation = Assert.Single(result.Citations);
        Assert.Equal("File Storage Unavailability After Metadata Service Upgrade", citation.Title);
        Assert.Equal(Confidence.Medium, result.Confidence);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task Makes_one_call_without_tools_with_a_json_schema_and_temperature_zero()
    {
        var chat = new FakeChatClient(ValidJson);

        await CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None);

        var options = Assert.Single(chat.ReceivedOptions);
        Assert.Null(options?.Tools);
        Assert.Equal(0f, options?.Temperature);
        var format = Assert.IsType<ChatResponseFormatJson>(options?.ResponseFormat);
        Assert.NotNull(format.Schema);
    }

    [Fact]
    public async Task Hallucinated_citation_is_dropped_and_answer_becomes_a_refusal()
    {
        var chat = new FakeChatClient(
            """{"diagnosis":"d","recommendedActions":[],"citations":[{"incidentId":"#1234","reason":"made up"}]}""");

        var result = await CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None);

        Assert.False(result.Answered);
        Assert.Equal(["#1234"], result.DroppedCitationIds);
    }

    [Fact]
    public async Task Malformed_json_is_retried_once()
    {
        var chat = new FakeChatClient("not json at all", ValidJson);

        var result = await CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None);

        Assert.True(result.Answered);
        Assert.Equal(2, chat.Calls);
    }

    [Fact]
    public async Task Malformed_json_twice_throws_AnswerFormatException()
    {
        var chat = new FakeChatClient("nope", "still nope");

        await Assert.ThrowsAsync<AnswerFormatException>(() =>
            CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None));
        Assert.Equal(IcmAssistant.MaxAttempts, chat.Calls);
    }

    [Fact]
    public async Task Cancellation_is_passed_to_retrieval()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var assistant = new IcmAssistant(new FakeChatClient(ValidJson), new CancelAwareRetriever(), NullLogger<IcmAssistant>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => assistant.AskAsync("q", cts.Token));
    }

    [Fact]
    public void User_message_delimits_each_incident_with_its_id_and_title_then_the_question()
    {
        var message = IcmAssistant.BuildUserMessage("Why could customers not upload files?", [Incident07]);

        Assert.Contains("<incident id=\"incident-07\" title=\"File Storage Unavailability After Metadata Service Upgrade\">", message);
        Assert.Contains("Customers could not upload or download files", message);
        Assert.EndsWith("Question: Why could customers not upload files?", message);
    }

    private sealed class FakeRetriever(IReadOnlyList<IcmSearchResult> results) : IIncidentRetriever
    {
        public Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct) => Task.FromResult(results);
    }

    private sealed class CancelAwareRetriever : IIncidentRetriever
    {
        public Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<IcmSearchResult>>([]);
        }
    }

    /// <summary>Returns the given texts in order, one per call, and records the options it received.</summary>
    private sealed class FakeChatClient(params string[] responses) : IChatClient
    {
        public int Calls { get; private set; }
        public List<ChatOptions?> ReceivedOptions { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ReceivedOptions.Add(options);
            var text = responses[Math.Min(Calls, responses.Length - 1)];
            Calls++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
