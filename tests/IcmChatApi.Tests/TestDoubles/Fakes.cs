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
