using IcmChatApi.Answering;
using IcmChatApi.Models;
using IcmChatApi.Retrieval;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using IcmChatApi.Tests.TestDoubles;

namespace IcmChatApi.Tests.Answering;

public class IcmAssistantTests
{
    private static readonly IcmSearchResult Incident07 =
        new("incident-07", 0.49, "## Summary\nCustomers could not upload or download files...", "File Storage Unavailability After Metadata Service Upgrade");

    private const string ValidJson =
        """{"diagnosis":"TLS mismatch after the metadata service upgrade.","recommendedActions":["Roll back the deployment."],"citations":[{"incidentId":"incident-07","reason":"Same symptoms."}]}""";

    private static IcmAssistant CreateAssistant(FakeChatClient chat, params IcmSearchResult[] retrieved) =>
        new(chat, new FakeRetriever(retrieved), NullLogger<IcmAssistant>.Instance, TestMetrics.Create().Metrics);

    [Fact]
    public async Task Nothing_retrieved_refuses_without_calling_the_model()
    {
        var chat = new FakeChatClient(ValidJson);

        var result = await CreateAssistant(chat).AskAsync("How do I autoscale GPU pods?", CancellationToken.None);

        Assert.False(result.Answered);
        Assert.Equal(AnswerValidator.NotEnoughData, result.Diagnosis);
        Assert.Equal(0, chat.Calls);
    }

    [Fact]
    public async Task Valid_typed_answer_is_validated_against_retrieval()
    {
        var chat = new FakeChatClient(ValidJson);

        var result = await CreateAssistant(chat, Incident07).AskAsync("Why could customers not upload files?", CancellationToken.None);

        Assert.True(result.Answered);
        var citation = Assert.Single(result.Citations);
        Assert.Equal("File Storage Unavailability After Metadata Service Upgrade", citation.Title);
        Assert.Equal(Confidence.Medium, result.Confidence);
        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task Makes_one_call_without_tools_with_a_json_schema_and_temperature_zero()
    {
        var chat = new FakeChatClient(ValidJson);

        await CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None);

        var options = Assert.Single(chat.ReceivedOptions);
        Assert.Null(options?.Tools);
        Assert.Equal(0f, options?.Temperature);
        var format = Assert.IsType<ChatResponseFormatJson>(options?.ResponseFormat);
        Assert.NotNull(format.Schema);
    }

    [Fact]
    public async Task Hallucinated_citation_is_dropped_and_answer_becomes_a_refusal()
    {
        var chat = new FakeChatClient(
            """{"diagnosis":"d","recommendedActions":[],"citations":[{"incidentId":"#1234","reason":"made up"}]}""");

        var result = await CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None);

        Assert.False(result.Answered);
        Assert.Equal(["#1234"], result.DroppedCitationIds);
    }

    [Fact]
    public async Task Malformed_json_is_retried_once()
    {
        var chat = new FakeChatClient("not json at all", ValidJson);

        var result = await CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None);

        Assert.True(result.Answered);
        Assert.Equal(2, chat.Calls);
    }

    [Fact]
    public async Task Malformed_json_twice_throws_AnswerFormatException()
    {
        var chat = new FakeChatClient("nope", "still nope");

        await Assert.ThrowsAsync<AnswerFormatException>(() =>
            CreateAssistant(chat, Incident07).AskAsync("q", CancellationToken.None));
        Assert.Equal(IcmAssistant.MaxAttempts, chat.Calls);
    }

    [Fact]
    public async Task Cancellation_is_passed_to_retrieval()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var assistant = new IcmAssistant(new FakeChatClient(ValidJson), new CancelAwareRetriever(), NullLogger<IcmAssistant>.Instance, TestMetrics.Create().Metrics);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => assistant.AskAsync("q", cts.Token));
    }

    [Fact]
    public void User_message_delimits_each_incident_with_its_id_and_title_then_the_question()
    {
        var message = IcmAssistant.BuildUserMessage("Why could customers not upload files?", [Incident07]);

        Assert.Contains("<incident id=\"incident-07\" title=\"File Storage Unavailability After Metadata Service Upgrade\">", message);
        Assert.Contains("Customers could not upload or download files", message);
        Assert.EndsWith("Question: Why could customers not upload files?", message);
    }

    [Fact]
    public async Task Correct_diagnosis_without_citations_is_refused_and_logged_as_a_model_problem()
    {
        // Seen in the answer eval: llama3.2 diagnosed correctly from the incident but left citations empty.
        var chat = new FakeChatClient("""{"diagnosis":"TLS mismatch.","recommendedActions":["Roll back."],"citations":[]}""");
        var logger = new CapturingLogger<IcmAssistant>();

        var result = await new IcmAssistant(chat, new FakeRetriever([Incident07]), logger, TestMetrics.Create().Metrics)
            .AskAsync("Why could customers not upload files?", CancellationToken.None);

        Assert.False(result.Answered);
        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("cited none of the 1 retrieved incidents", warning.Message);
        Assert.Contains("incident-07", warning.Message);
    }

    [Fact]
    public void System_prompt_requires_citations()
    {
        // Measured: without this rule 9/25 answerable questions were refused (evals/results/answers-local-no-cite-rule.md).
        Assert.Contains("Always cite every provided incident you used", IcmAssistant.SystemPrompt);
    }
}
