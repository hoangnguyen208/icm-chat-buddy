using IcmChatApi.Answering;
using IcmChatApi.Controllers;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IcmChatApi.Tests.Controllers;

public class ChatControllerTests
{
    private static readonly IcmSearchResult Incident07 =
        new("incident-07", 0.49, "## Summary ...", "File Storage Unavailability After Metadata Service Upgrade");

    private const string ValidJson =
        """{"diagnosis":"TLS mismatch.","recommendedActions":["Roll back."],"citations":[{"incidentId":"incident-07","reason":"Same symptoms."},{"incidentId":"#1234","reason":"made up"}]}""";

    private static ChatController CreateController(
        FakeChatClient chat, IcmSearchResult[] retrieved, ILogger<ChatController>? logger = null)
    {
        var assistant = new IcmAssistant(chat, new FakeRetriever(retrieved), NullLogger<IcmAssistant>.Instance, TestMetrics.Create().Metrics);
        var controller = new ChatController(assistant, logger ?? NullLogger<ChatController>.Instance, new ChatRateLimitOptions(), new InMemoryConversationStore());

        // Problem() needs a ProblemDetailsFactory from DI, as it has in the real app.
        var services = new ServiceCollection().AddLogging().AddMvcCore().Services.BuildServiceProvider();
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
        controller.ProblemDetailsFactory = services.GetRequiredService<ProblemDetailsFactory>();
        return controller;
    }

    private static ChatRequest Request(string query = "Why could customers not upload files?") => new() { Query = query };

    [Fact]
    public async Task Answer_is_mapped_to_the_public_contract()
    {
        var controller = CreateController(new FakeChatClient(ValidJson), [Incident07]);

        var result = await controller.Ask(Request(), CancellationToken.None);

        var answer = Assert.IsType<ChatAnswer>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.True(answer.Answered);
        Assert.Equal(Confidence.Medium, answer.Confidence);
        var citation = Assert.Single(answer.Citations); // "#1234" was dropped by validation
        Assert.Equal(new ChatCitation("incident-07", "File Storage Unavailability After Metadata Service Upgrade", "Same symptoms.", 0.49), citation);
    }

    [Fact]
    public async Task Refusal_is_a_200_with_answered_false()
    {
        var controller = CreateController(new FakeChatClient(ValidJson), retrieved: []);

        var result = await controller.Ask(Request("How do I autoscale GPU pods?"), CancellationToken.None);

        var answer = Assert.IsType<ChatAnswer>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.False(answer.Answered);
        Assert.Equal(AnswerValidator.NotEnoughData, answer.Diagnosis);
        Assert.Equal(Confidence.None, answer.Confidence);
    }

    [Fact]
    public async Task Invalid_model_output_is_a_502_problem_without_exception_details_and_is_logged()
    {
        var logger = new CapturingLogger<ChatController>();
        var controller = CreateController(new FakeChatClient("not json", "still not json"), [Incident07], logger);

        var result = await controller.Ask(Request(), CancellationToken.None);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status502BadGateway, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal("Please try again.", problem.Detail);
        Assert.DoesNotContain(nameof(IcmAnswer), problem.Detail + problem.Title); // exception message not leaked

        var entry = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.IsType<AnswerFormatException>(entry.Exception);
    }

    [Fact]
    public async Task Client_disconnect_returns_499()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var assistant = new IcmAssistant(new FakeChatClient(ValidJson), new CancelAwareRetriever(), NullLogger<IcmAssistant>.Instance, TestMetrics.Create().Metrics);
        var controller = new ChatController(assistant, NullLogger<ChatController>.Instance, new ChatRateLimitOptions(), new InMemoryConversationStore());

        var result = await controller.Ask(Request(), cts.Token);

        Assert.Equal(499, Assert.IsType<StatusCodeResult>(result.Result).StatusCode);
    }
}
