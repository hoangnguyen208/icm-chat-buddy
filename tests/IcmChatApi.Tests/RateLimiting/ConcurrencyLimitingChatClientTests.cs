using System.Threading.RateLimiting;
using IcmChatApi.Answering;
using IcmChatApi.Controllers;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Telemetry;
using IcmChatApi.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace IcmChatApi.Tests.RateLimiting;

public class ConcurrencyLimitingChatClientTests
{
    /// <summary>Blocks every call until released; counts calls that reached the model.</summary>
    private sealed class SlowChatClient : IChatClient
    {
        public readonly TaskCompletionSource Release = new();
        public readonly SemaphoreSlim Entered = new(0);

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Entered.Release();
            await Release.Task;
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class BusyChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new ModelBusyException();

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    [Fact]
    public async Task Beyond_slots_and_queue_calls_fail_fast_and_queued_calls_complete()
    {
        var ct = TestContext.Current.CancellationToken;
        var slow = new SlowChatClient();
        using var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 1 });
        var client = new ConcurrencyLimitingChatClient(slow, limiter);

        var running = client.GetResponseAsync("first", cancellationToken: ct);
        await slow.Entered.WaitAsync(ct);                          // holds the only slot
        var queued = client.GetResponseAsync("second", cancellationToken: ct); // waits in the queue

        await Assert.ThrowsAsync<ModelBusyException>(() => client.GetResponseAsync("third", cancellationToken: ct));

        slow.Release.SetResult();
        await running;
        await queued;
        Assert.Equal(1, slow.Entered.CurrentCount); // the queued call reached the model too (the first entry was awaited above)
    }

    [Fact]
    public async Task Model_busy_is_a_429_problem_with_retry_after_and_is_counted()
    {
        var (metrics, factory) = TestMetrics.Create();
        using var answers = new MetricCollector<long>(factory, ChatMetrics.MeterName, ChatMetrics.AnswersInstrument);
        var assistant = new IcmAssistant(new BusyChatClient(),
            new FakeRetriever([new IcmSearchResult("incident-07", 0.6, "...", "File Storage")]), NullLogger<IcmAssistant>.Instance, metrics);
        var controller = new ChatController(assistant, NullLogger<ChatController>.Instance, new ChatRateLimitOptions { BusyRetryAfterSeconds = 7 }, new InMemoryConversationStore());
        var services = new ServiceCollection().AddLogging().AddMvcCore().Services.BuildServiceProvider();
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
        controller.ProblemDetailsFactory = services.GetRequiredService<ProblemDetailsFactory>();

        var result = await controller.Ask(new ChatRequest { Query = "Why could customers not upload files?" }, CancellationToken.None);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, objectResult.StatusCode);
        Assert.Equal("The service is busy.", Assert.IsType<ProblemDetails>(objectResult.Value).Title);
        Assert.Equal("7", controller.Response.Headers.RetryAfter.ToString());
        Assert.Equal("rejected_busy", Assert.Single(answers.GetMeasurementSnapshot()).Tags["outcome"]);
    }
}
