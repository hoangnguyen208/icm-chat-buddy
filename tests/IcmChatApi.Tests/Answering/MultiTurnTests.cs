using IcmChatApi.Answering;
using IcmChatApi.Controllers;
using IcmChatApi.Conversations;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Retrieval;
using IcmChatApi.Tests.TestDoubles;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace IcmChatApi.Tests.Answering;

public class MultiTurnTests
{
    private const string Previous = "Product pages throw 500s during a promotion.";
    private const string FollowUp = "How was it fixed?";
    private const string Combined = Previous + " " + FollowUp;

    private static readonly IcmSearchResult Incident03 = new("incident-03", 0.60, "cache stampede ...", "Cache Stampede on Product Detail Endpoint");
    private static readonly IcmSearchResult Incident12 = new("incident-12", 0.45, "thundering herd ...", "Thundering Herd on Service Startup");
    private static readonly IReadOnlyList<ConversationTurn> History = [new(Previous, "Cache stampede.", ["incident-03"])];

    private const string Cites03 =
        """{"diagnosis":"Request coalescing.","recommendedActions":["Add request coalescing."],"citations":[{"incidentId":"incident-03","reason":"Same incident."}]}""";

    private static (IcmAssistant Assistant, RecordingRetriever Retriever, FakeChatClient Chat) Create(FollowUpRetrieval strategy)
    {
        var retriever = new RecordingRetriever(new()
        {
            [FollowUp] = [],                          // no subject: finds nothing on its own
            [Combined] = [Incident03],
            [Previous] = [Incident03],
        });
        var chat = new FakeChatClient(Cites03);
        var assistant = new IcmAssistant(chat, retriever, NullLogger<IcmAssistant>.Instance, TestMetrics.Create().Metrics,
            new RetrievalOptions { FollowUp = strategy });
        return (assistant, retriever, chat);
    }

    [Theory]
    [InlineData(FollowUpRetrieval.CurrentOnly, new[] { FollowUp }, false)]
    [InlineData(FollowUpRetrieval.Combined, new[] { Combined }, true)]
    [InlineData(FollowUpRetrieval.Merge, new[] { FollowUp, Combined }, true)]
    public async Task Follow_up_is_searched_per_strategy(FollowUpRetrieval strategy, string[] expectedQueries, bool answered)
    {
        var (assistant, retriever, _) = Create(strategy);

        var result = await assistant.AskAsync(FollowUp, CancellationToken.None, history: History);

        Assert.Equal(expectedQueries.Order(), retriever.Queries.Order());
        Assert.Equal(answered, result.Answered);
    }

    [Fact]
    public async Task New_conversation_searches_the_question_only_whatever_the_strategy()
    {
        var (assistant, retriever, _) = Create(FollowUpRetrieval.Merge);

        await assistant.AskAsync(Previous, CancellationToken.None);

        Assert.Equal([Previous], retriever.Queries);
    }

    [Fact]
    public async Task Earlier_turns_are_sent_to_the_model_before_the_new_question()
    {
        var (assistant, _, chat) = Create(FollowUpRetrieval.Merge);

        await assistant.AskAsync(FollowUp, CancellationToken.None, history: History);

        var messages = Assert.Single(chat.ReceivedMessages);
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.User], messages.Select(m => m.Role));
        Assert.Equal(Previous, messages[1].Text);
        Assert.Equal("Cache stampede. (sources: incident-03)", messages[2].Text);
        Assert.Contains("Question: " + FollowUp, messages[3].Text);
    }

    [Fact]
    public void Merge_keeps_the_best_score_per_incident_highest_first_and_caps()
    {
        var merged = IcmAssistant.Merge(
            [Incident03 with { Score = 0.50 }, Incident12],
            [Incident03 with { Score = 0.62 }, new("incident-25", 0.40, "...", null)],
            maxIncidents: 2);

        Assert.Equal([("incident-03", 0.62), ("incident-12", 0.45)], merged.Select(r => (r.IncidentId, r.Score!.Value)));
    }

    [Fact]
    public async Task Controller_returns_a_conversation_id_and_uses_it_for_the_follow_up()
    {
        var (assistant, retriever, _) = Create(FollowUpRetrieval.Merge);
        var store = new InMemoryConversationStore();
        var controller = new ChatController(assistant, NullLogger<ChatController>.Instance, new ChatRateLimitOptions(), store);

        var first = Assert.IsType<ChatAnswer>(Assert.IsType<OkObjectResult>(
            (await controller.Ask(new ChatRequest { Query = Previous }, CancellationToken.None)).Result).Value);
        var second = Assert.IsType<ChatAnswer>(Assert.IsType<OkObjectResult>(
            (await controller.Ask(new ChatRequest { Query = FollowUp, ConversationId = first.ConversationId }, CancellationToken.None)).Result).Value);

        Assert.False(string.IsNullOrEmpty(first.ConversationId));
        Assert.Equal(first.ConversationId, second.ConversationId);
        Assert.True(second.Answered); // only possible with the first turn's context
        Assert.Contains(Combined, retriever.Queries);
        var turns = store.Conversations[first.ConversationId];
        Assert.Equal([Previous, FollowUp], turns.Select(t => t.Question));
        Assert.Equal(["incident-03"], turns[0].CitedIncidentIds);
    }
}
