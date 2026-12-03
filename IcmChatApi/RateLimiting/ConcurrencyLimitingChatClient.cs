using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;

namespace IcmChatApi.RateLimiting;

/// <summary>Every model slot is taken and the wait queue is full.</summary>
public sealed class ModelBusyException() : Exception("All model slots are busy and the wait queue is full.");

/// <summary>
/// Limits concurrent calls to the model, with a short FIFO queue. Sits after the response cache in the pipeline,
/// so cache hits (and refusals, which never call the model) do not take a slot.
/// </summary>
public sealed class ConcurrencyLimitingChatClient(IChatClient inner, ConcurrencyLimiter limiter) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var lease = await limiter.AcquireAsync(1, cancellationToken);
        if (!lease.IsAcquired)
        {
            throw new ModelBusyException();
        }

        return await base.GetResponseAsync(messages, options, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var lease = await limiter.AcquireAsync(1, cancellationToken);
        if (!lease.IsAcquired)
        {
            throw new ModelBusyException();
        }

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
        }
    }
}

public static class ConcurrencyLimitingChatClientExtensions
{
    public static ChatClientBuilder UseConcurrencyLimit(this ChatClientBuilder builder, ChatRateLimitOptions options) =>
        builder.Use(inner => new ConcurrencyLimitingChatClient(inner, new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = options.MaxConcurrent,
            QueueLimit = options.QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        })));
}
