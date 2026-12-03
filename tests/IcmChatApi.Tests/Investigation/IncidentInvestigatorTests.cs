using IcmChatApi.Answering;
using IcmChatApi.Controllers;
using IcmChatApi.Investigation;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Telemetry;
using IcmChatApi.Tests.TestDoubles;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace IcmChatApi.Tests.Investigation;

public class IncidentInvestigatorTests
{
    private const string Question = "Since the deploy checkout is very slow and emails reach users hours late.";
    private const string Slow = "orders checkout very slow after deploy";
    private const string Emails = "emails delayed by hours after deploy";

    private static readonly IcmSearchResult Orders = new("incident-01", 0.62, "tax API ...", "API Latency Spike in Orders Service");
    private static readonly IcmSearchResult Email = new("incident-04", 0.55, "email queue ...", "Delayed Email Notifications");

    private static string Split(params string[] symptoms) => System.Text.Json.JsonSerializer.Serialize(new { symptoms });

    // Cites both incidents; validation keeps only the one in each problem's own evidence.
    private const string CitesBoth =
        """{"diagnosis":"Found it.","recommendedActions":["Fix it."],"citations":[{"incidentId":"incident-01","reason":"Slow checkout."},{"incidentId":"incident-04","reason":"Late emails."}]}""";

    private sealed record Setup(IncidentInvestigator Investigator, RecordingRetriever Retriever, FakeChatClient Chat, MetricCollector<long> Answers);

    private static Setup Create(Dictionary<string, IcmSearchResult[]> results, params string[] modelResponses)
    {
        var chat = new FakeChatClient(modelResponses);
        var retriever = new RecordingRetriever(results);
        var (metrics, factory) = TestMetrics.Create();
        var answers = new MetricCollector<long>(factory, ChatMetrics.MeterName, ChatMetrics.AnswersInstrument);
        var assistant = new IcmAssistant(chat, retriever, NullLogger<IcmAssistant>.Instance, metrics);
        var investigator = new IncidentInvestigator(new SymptomSplitter(chat, NullLogger<SymptomSplitter>.Instance),
            assistant, retriever, metrics, new IcmChatApi.Retrieval.RetrievalOptions(), NullLogger<IncidentInvestigator>.Instance);
        return new Setup(investigator, retriever, chat, answers);
    }

    [Fact]
    public async Task Each_problem_gets_its_own_search_and_answer_and_the_answer_cites_both()
    {
        var s = Create(new() { [Slow] = [Orders], [Emails] = [Email] }, Split(Slow, Emails), CitesBoth);

        var result = await s.Investigator.InvestigateAsync(Question, [], TestContext.Current.CancellationToken);

        Assert.Equal(new[] { Question, Slow, Emails }.Order(), s.Retriever.Queries.Order()); // whole question once + each problem
        Assert.Equal(3, s.Chat.Calls); // split + one answer per problem
        Assert.Equal([Slow, Emails], result.Searches);
        Assert.True(result.Answer.Answered);
        Assert.Equal(["incident-01", "incident-04"], result.Answer.Citations.Select(c => c.IncidentId).Order());
        Assert.Equal($"{Slow}: Found it.\n\n{Emails}: Found it.", result.Answer.Diagnosis);
        Assert.Equal("answered", Assert.Single(s.Answers.GetMeasurementSnapshot()).Tags["outcome"]); // one outcome per request
    }

    [Fact]
    public async Task A_problem_without_evidence_says_so_while_the_other_is_answered()
    {
        var s = Create(new() { [Slow] = [Orders] }, Split(Slow, Emails), CitesBoth);

        var result = await s.Investigator.InvestigateAsync(Question, [], TestContext.Current.CancellationToken);

        Assert.Equal(2, s.Chat.Calls); // no model call for the problem without evidence
        Assert.True(result.Answer.Answered);
        Assert.Equal(["incident-01"], result.Answer.Citations.Select(c => c.IncidentId));
        Assert.Contains($"{Emails}: {AnswerValidator.NotEnoughData}", result.Answer.Diagnosis);
    }

    [Fact]
    public async Task No_evidence_for_any_problem_is_a_refusal_without_answer_calls()
    {
        var s = Create([], Split(Slow, Emails), CitesBoth);

        var result = await s.Investigator.InvestigateAsync(Question, [], TestContext.Current.CancellationToken);

        Assert.False(result.Answer.Answered);
        Assert.Equal(1, s.Chat.Calls); // the split only
        Assert.Equal("refused_nothing_retrieved", Assert.Single(s.Answers.GetMeasurementSnapshot()).Tags["outcome"]);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("unusable")]
    public async Task One_problem_or_an_unusable_split_takes_the_pipeline_path(string split)
    {
        var s = Create(new() { [Question] = [Orders] }, split == "single" ? Split(Slow) : "not json at all", CitesBoth);

        var result = await s.Investigator.InvestigateAsync(Question, [], TestContext.Current.CancellationToken);

        Assert.Equal([Question], s.Retriever.Queries);
        Assert.Equal([Question], result.Searches);
        Assert.Equal(["incident-01"], result.Answer.Citations.Select(c => c.IncidentId));
    }

    [Fact]
    public async Task Model_busy_inside_the_workflow_surfaces_as_model_busy()
    {
        var retriever = new RecordingRetriever(new() { [Question] = [Orders] });
        var busy = new BusyChatClient();
        var metrics = TestMetrics.Create().Metrics;
        var assistant = new IcmAssistant(busy, retriever, NullLogger<IcmAssistant>.Instance, metrics);
        var investigator = new IncidentInvestigator(new SymptomSplitter(busy, NullLogger<SymptomSplitter>.Instance),
            assistant, retriever, metrics, new IcmChatApi.Retrieval.RetrievalOptions(), NullLogger<IncidentInvestigator>.Instance);

        await Assert.ThrowsAsync<ModelBusyException>(() =>
            investigator.InvestigateAsync(Question, [], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Endpoint_returns_the_problems_and_remembers_the_turn()
    {
        var s = Create(new() { [Slow] = [Orders], [Emails] = [Email] }, Split(Slow, Emails), CitesBoth);
        var store = new InMemoryConversationStore();
        var controller = new ChatController(null!, NullLogger<ChatController>.Instance, new ChatRateLimitOptions(), store);

        var result = await controller.Investigate(new ChatRequest { Query = Question }, s.Investigator, TestContext.Current.CancellationToken);

        var answer = Assert.IsType<ChatAnswer>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal([Slow, Emails], answer.Searches);
        Assert.Equal([Question], store.Conversations[answer.ConversationId].Select(t => t.Question));
    }

    [Fact]
    public async Task Every_model_call_has_an_output_cap()
    {
        // Regression: a runaway generation (4,226 tokens, ~5 min) held the only model slot during the M4 eval.
        var s = Create(new() { [Slow] = [Orders], [Emails] = [Email] }, Split(Slow, Emails), CitesBoth);

        await s.Investigator.InvestigateAsync(Question, [], TestContext.Current.CancellationToken);

        Assert.Equal(3, s.Chat.ReceivedOptions.Count);
        Assert.All(s.Chat.ReceivedOptions, o => Assert.True(o?.MaxOutputTokens is > 0 and <= IcmAssistant.MaxOutputTokens));
    }

    [Fact]
    public void Split_is_cleaned_trimmed_deduplicated_and_capped()
    {
        Assert.Equal(["a b", "c d", "e f"], SymptomSplitter.Clean([" a b ", "A B", "", "x", "c d", "e f", "g h"]));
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
}
