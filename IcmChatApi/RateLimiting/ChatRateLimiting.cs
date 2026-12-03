using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace IcmChatApi.RateLimiting;

/// <summary>Limits for POST /api/chat. Bound from the "RateLimiting" configuration section.</summary>
public sealed record ChatRateLimitOptions
{
    /// <summary>Requests one client can send at once before it has to wait for refills.</summary>
    public int PerClientBurst { get; init; } = 5;

    /// <summary>Sustained requests per client per minute (token refill rate).</summary>
    public int PerClientPerMinute { get; init; } = 10;

    /// <summary>
    /// Model calls in flight across all clients (enforced by ConcurrencyLimitingChatClient around the LLM call).
    /// Measured on local CPU Ollama: with 2 in flight, 5 answers still completed ~6 s apart, i.e. one at a time, the
    /// second waiting unseen inside Ollama. 1 loses no throughput and makes our bounded queue the only queue.
    /// Raise it for a backend that really runs requests in parallel (e.g. Azure).
    /// </summary>
    public int MaxConcurrent { get; init; } = 1;

    /// <summary>Requests that may wait for a free slot; beyond that they are rejected instead of piling up.</summary>
    public int QueueLimit { get; init; } = 4;

    /// <summary>Retry-After when the model queue is full (no computed wait exists for that case).</summary>
    public int BusyRetryAfterSeconds { get; init; } = 10;
}

/// <summary>
/// Per-client token bucket on POST /api/chat (fairness: one client cannot use up the service), as 429 ProblemDetails
/// with Retry-After. The model's concurrency limit is NOT chained here: the middleware first tries a non-waiting
/// acquire and then a waiting one, and a token bucket keeps the token taken by the failed first try, so a request
/// that had to queue for the model was charged twice (measured: 3 of a 5-request burst admitted). The concurrency
/// limit wraps the model call instead (ConcurrencyLimitingChatClient), where cache hits and refusals skip it.
/// </summary>
public static class ChatRateLimiting
{
    public const string ChatPath = "/api/chat";

    public static IServiceCollection AddChatRateLimiting(this IServiceCollection services, ChatRateLimitOptions options)
    {
        services.AddRateLimiter(limiter =>
        {
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => IsChat(context)
                ? RateLimitPartition.GetTokenBucketLimiter(ClientKey(context), _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = options.PerClientBurst,
                    TokensPerPeriod = options.PerClientPerMinute,
                    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                    QueueLimit = 0, // over the per-client rate: reject now, with a computed Retry-After
                    AutoReplenishment = true,
                })
                : RateLimitPartition.GetNoLimiter("unlimited"));

            limiter.OnRejected = (context, ct) => RejectAsync(context, ct);
        });

        return services;
    }

    private static bool IsChat(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments(ChatPath, StringComparison.OrdinalIgnoreCase);

    // Client = remote IP. Behind a reverse proxy this needs ForwardedHeaders (or an authenticated user id) to mean anything.
    private static string ClientKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static async ValueTask RejectAsync(OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : 60;

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);

        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ChatRateLimiting))
            .LogWarning("Chat request rejected: client rate limit; retry after {RetryAfterSeconds}s", seconds);

        await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests.",
                Detail = $"Please retry after {seconds} seconds.",
            },
        });
    }
}
