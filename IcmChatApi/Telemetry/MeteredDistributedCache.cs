using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;

namespace IcmChatApi.Telemetry;

/// <summary>
/// Counts hits and misses of the LLM response cache. DistributedCachingChatClient has no hook for this,
/// but every lookup is a read of this cache: null = miss.
/// </summary>
public sealed class MeteredDistributedCache(IDistributedCache inner, ChatMetrics metrics) : IDistributedCache
{
    public byte[]? Get(string key) => Record(inner.Get(key));

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Record(await inner.GetAsync(key, token));

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        inner.SetAsync(key, value, options, token);

    public void Refresh(string key) => inner.Refresh(key);

    public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

    public void Remove(string key) => inner.Remove(key);

    public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);

    private byte[]? Record(byte[]? value)
    {
        metrics.RecordCacheLookup(hit: value is not null);
        return value;
    }
}

public static class MeteredDistributedCacheExtensions
{
    /// <summary>Same as UseDistributedCache(), with hit/miss counting on the underlying cache.</summary>
    public static ChatClientBuilder UseMeteredDistributedCache(this ChatClientBuilder builder) =>
        builder.Use((inner, services) => new DistributedCachingChatClient(
            inner,
            new MeteredDistributedCache(services.GetRequiredService<IDistributedCache>(), services.GetRequiredService<ChatMetrics>())));
}
