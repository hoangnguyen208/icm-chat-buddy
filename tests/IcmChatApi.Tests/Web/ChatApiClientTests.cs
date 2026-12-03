using System.Net;
using System.Text;
using System.Text.Json;
using IcmChatBuddy.Web.Chat;
using Microsoft.Extensions.Logging.Abstractions;

namespace IcmChatApi.Tests.Web;

public class ChatApiClientTests
{
    /// <summary>Returns a canned response and records the request.</summary>
    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return response;
        }
    }

    private static (ChatApiClient Client, StubHandler Handler) Create(HttpResponseMessage response)
    {
        var handler = new StubHandler(response);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test") };
        return (new ChatApiClient(http, NullLogger<ChatApiClient>.Instance), handler);
    }

    private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    private static async Task<List<ChatEvent>> CollectAsync(ChatApiClient client, string? conversationId = null, string? ip = null)
    {
        var events = new List<ChatEvent>();
        await foreach (var e in client.AskAsync("Why do uploads fail?", conversationId, ip, TestContext.Current.CancellationToken))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    public async Task Reads_retrieved_then_answer_and_sends_conversation_and_client_address()
    {
        var (client, handler) = Create(Sse(
            """
            event: retrieved
            data: {"incidents":[{"incidentId":"incident-07","title":"File Storage","relevance":0.62}]}

            event: progress
            data: {"ignored":true}

            event: answer
            data: {"answered":true,"diagnosis":"TLS mismatch.","recommendedActions":["Roll back."],"citations":[{"incidentId":"incident-07","title":"File Storage","reason":"Same symptoms.","relevance":0.62}],"confidence":"Medium","conversationId":"c1"}


            """.ReplaceLineEndings("\n")));

        var events = await CollectAsync(client, conversationId: "c0", ip: "203.0.113.5");

        Assert.Equal(2, events.Count); // the unknown "progress" event is ignored
        var retrieved = Assert.IsType<Retrieved>(events[0]);
        Assert.Equal(new RetrievedIncident("incident-07", "File Storage", 0.62), Assert.Single(retrieved.Incidents));
        var answer = Assert.IsType<Answer>(events[1]).Value;
        Assert.Equal(("TLS mismatch.", "Medium", "c1"), (answer.Diagnosis, answer.Confidence, answer.ConversationId));

        Assert.Equal("/api/chat/stream", handler.Request!.RequestUri!.AbsolutePath);
        Assert.Equal("203.0.113.5", handler.Request.Headers.GetValues("X-Forwarded-For").Single());
        var body = JsonDocument.Parse(handler.Body!).RootElement;
        Assert.Equal("c0", body.GetProperty("conversationId").GetString());
    }

    [Fact]
    public async Task Error_event_becomes_a_failure_message()
    {
        var (client, _) = Create(Sse(
            "event: retrieved\ndata: {\"incidents\":[]}\n\nevent: error\ndata: {\"status\":429,\"title\":\"The service is busy.\",\"detail\":\"Please retry after 10 seconds.\"}\n\n"));

        var events = await CollectAsync(client);

        Assert.Equal("The service is busy. Please retry after 10 seconds.", Assert.IsType<Failed>(events[^1]).Message);
    }

    [Fact]
    public async Task Rate_limited_before_the_stream_tells_the_user_when_to_retry()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
        var (client, _) = Create(response);

        var failed = Assert.IsType<Failed>(Assert.Single(await CollectAsync(client)));

        Assert.Equal("Too many questions in a short time. Try again in 12 seconds.", failed.Message);
    }

    [Fact]
    public async Task Without_a_known_client_address_no_forwarded_header_is_sent()
    {
        var (client, handler) = Create(Sse("event: retrieved\ndata: {\"incidents\":[]}\n\n"));

        await CollectAsync(client);

        Assert.False(handler.Request!.Headers.Contains("X-Forwarded-For"));
    }

    [Fact]
    public async Task Investigate_posts_to_the_workflow_and_returns_the_answer_with_its_problems()
    {
        var (client, handler) = Create(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"answered":true,"diagnosis":"a: x\n\nb: y","recommendedActions":[],"citations":[],"confidence":"Medium","conversationId":"c1","searches":["a","b"]}""",
                Encoding.UTF8, "application/json"),
        });

        var events = new List<ChatEvent>();
        await foreach (var e in client.AskAsync("Two things broke.", null, null, TestContext.Current.CancellationToken, investigate: true))
        {
            events.Add(e);
        }

        Assert.Equal("/api/chat/investigate", handler.Request!.RequestUri!.AbsolutePath);
        Assert.Equal(["a", "b"], Assert.IsType<Answer>(Assert.Single(events)).Value.Searches);
    }

    [Fact]
    public async Task Invalid_model_output_is_explained()
    {
        var (client, _) = Create(new HttpResponseMessage(HttpStatusCode.BadGateway));

        var failed = Assert.IsType<Failed>(Assert.Single(await CollectAsync(client)));

        Assert.Equal("The language model returned an invalid answer. Please try again.", failed.Message);
    }
}
