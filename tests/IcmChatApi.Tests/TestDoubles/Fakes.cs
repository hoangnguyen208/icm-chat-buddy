using IcmChatApi.Conversations;
using IcmChatApi.Models;
using IcmChatApi.Retrieval;
using IcmChatApi.Telemetry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace IcmChatApi.Tests.TestDoubles;

/// <summary>Returns fixed retrieval results.</summary>
internal sealed class FakeRetriever(IReadOnlyList<IcmSearchResult> results) : IIncidentRetriever
{
    public Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct) => Task.FromResult(results);
}

/// <summary>Answers each query with the results registered for it (exact text); records every query.</summary>
internal sealed class RecordingRetriever(Dictionary<string, IcmSearchResult[]> resultsByQuery) : IIncidentRetriever
{
    public List<string> Queries { get; } = [];

    public Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct)
    {
        lock (Queries)
        {
            Queries.Add(query);
        }

        return Task.FromResult<IReadOnlyList<IcmSearchResult>>(resultsByQuery.TryGetValue(query, out var r) ? r : []);
    }
}

/// <summary>Honors cancellation, like the real vector search does.</summary>
internal sealed class CancelAwareRetriever : IIncidentRetriever
{
    public Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<IcmSearchResult>>([]);
    }
}

/// <summary>Returns the given texts in order (the last one repeats), one per call, and records the options it received.</summary>
internal sealed class FakeChatClient(params string[] responses) : IChatClient
{
    public int Calls { get; private set; }
    public List<ChatOptions?> ReceivedOptions { get; } = [];
    public List<List<ChatMessage>> ReceivedMessages { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ReceivedOptions.Add(options);
        ReceivedMessages.Add(messages.ToList());
        var text = responses[Math.Min(Calls, responses.Length - 1)];
        Calls++;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

/// <summary>Captures log entries so tests can assert what was logged.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception), exception));
}

/// <summary>Real ChatMetrics on a private meter factory; pair with MetricCollector to assert what was recorded.</summary>
internal static class TestMetrics
{
    public static (ChatMetrics Metrics, IMeterFactory Factory) Create()
    {
        var factory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
        return (new ChatMetrics(factory), factory);
    }
}

/// <summary>Conversation history in memory.</summary>
internal sealed class InMemoryConversationStore : IConversationStore
{
    public Dictionary<string, List<ConversationTurn>> Conversations { get; } = [];

    public Task<IReadOnlyList<ConversationTurn>> GetAsync(string conversationId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ConversationTurn>>(Conversations.TryGetValue(conversationId, out var turns) ? turns.ToList() : []);

    public Task AppendAsync(string conversationId, ConversationTurn turn, CancellationToken ct)
    {
        (Conversations.TryGetValue(conversationId, out var turns) ? turns : Conversations[conversationId] = []).Add(turn);
        return Task.CompletedTask;
    }
}
