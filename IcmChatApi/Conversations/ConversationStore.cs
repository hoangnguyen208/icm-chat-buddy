using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;

namespace IcmChatApi.Conversations;

/// <summary>One finished question/answer exchange, as later turns need it (not the full response).</summary>
public sealed record ConversationTurn(string Question, string Diagnosis, IReadOnlyList<string> CitedIncidentIds);

public interface IConversationStore
{
    Task<IReadOnlyList<ConversationTurn>> GetAsync(string conversationId, CancellationToken ct);

    Task AppendAsync(string conversationId, ConversationTurn turn, CancellationToken ct);
}

/// <summary>
/// Conversation history in the distributed cache (Redis), so any API instance can continue a conversation.
/// Keeps the last turns only and expires idle conversations: this is working memory, not an archive.
/// </summary>
public sealed class DistributedConversationStore(IDistributedCache cache) : IConversationStore
{
    public const int MaxTurns = 5;
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromMinutes(30);

    private static readonly DistributedCacheEntryOptions EntryOptions = new() { SlidingExpiration = IdleExpiry };

    public async Task<IReadOnlyList<ConversationTurn>> GetAsync(string conversationId, CancellationToken ct)
    {
        var bytes = await cache.GetAsync(Key(conversationId), ct);
        return bytes is null ? [] : JsonSerializer.Deserialize<List<ConversationTurn>>(bytes) ?? [];
    }

    public async Task AppendAsync(string conversationId, ConversationTurn turn, CancellationToken ct)
    {
        // Read-modify-write is not atomic: two concurrent requests in one conversation can lose a turn.
        // Acceptable for one person chatting; a Redis list (RPUSH + LTRIM) would fix it if needed.
        var turns = (await GetAsync(conversationId, ct)).Append(turn).TakeLast(MaxTurns).ToList();
        await cache.SetAsync(Key(conversationId), JsonSerializer.SerializeToUtf8Bytes(turns), EntryOptions, ct);
    }

    private static string Key(string conversationId) => "conversation:" + conversationId;
}
