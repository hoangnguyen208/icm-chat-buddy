using IcmChatApi.Conversations;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace IcmChatApi.Tests.Conversations;

public class DistributedConversationStoreTests
{
    private static DistributedConversationStore Create() =>
        new(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));

    [Fact]
    public async Task Unknown_conversation_has_no_history()
    {
        Assert.Empty(await Create().GetAsync("nope", CancellationToken.None));
    }

    [Fact]
    public async Task Turns_round_trip_in_order_and_only_the_last_ones_are_kept()
    {
        var store = Create();
        for (var i = 1; i <= DistributedConversationStore.MaxTurns + 2; i++)
        {
            await store.AppendAsync("c1", new ConversationTurn($"q{i}", $"d{i}", [$"incident-0{i}"]), CancellationToken.None);
        }

        var turns = await store.GetAsync("c1", CancellationToken.None);

        Assert.Equal(Enumerable.Range(3, DistributedConversationStore.MaxTurns).Select(i => $"q{i}"), turns.Select(t => t.Question));
        Assert.Equal(["incident-07"], turns[^1].CitedIncidentIds);
        Assert.Empty(await store.GetAsync("c2", CancellationToken.None)); // conversations are separate
    }
}
