using System.Net;
using System.Net.Http.Json;
using IcmChatApi.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace IcmChatApi.Tests.RateLimiting;

public class ChatRateLimitingTests
{
    private const string ClientHeader = "X-Test-Client"; // TestServer has no remote IP; this simulates one per client

    private static async Task<WebApplication> StartAsync(ChatRateLimitOptions options, RequestDelegate? chat = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        builder.Services.AddChatRateLimiting(options);

        var app = builder.Build();
        app.Use((context, next) =>
        {
            if (context.Request.Headers.TryGetValue(ClientHeader, out var ip))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
            }

            return next(context);
        });
        app.UseForwardedClientAddress();
        app.UseRateLimiter();
        app.MapPost("/api/chat", chat ?? (context => context.Response.WriteAsync("ok")));
        app.MapGet("/health", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string ip = "10.0.0.1")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat");
        request.Headers.Add(ClientHeader, ip);
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Client_over_its_burst_gets_429_problem_with_retry_after()
    {
        await using var app = await StartAsync(new ChatRateLimitOptions { PerClientBurst = 2, PerClientPerMinute = 2 });
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client)).StatusCode);
        using var rejected = await PostAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.True(rejected.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        var problem = await rejected.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        Assert.Equal("Too many requests.", problem!.Title);
    }

    private static Task<HttpResponseMessage> PostForwardedAsync(HttpClient client, string ip, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat");
        request.Headers.Add(ClientHeader, ip);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Users_behind_the_local_web_ui_get_their_own_buckets()
    {
        await using var app = await StartAsync(new ChatRateLimitOptions { PerClientBurst = 1, PerClientPerMinute = 1 });
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await PostForwardedAsync(client, "127.0.0.1", "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostForwardedAsync(client, "127.0.0.1", "203.0.113.2")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostForwardedAsync(client, "127.0.0.1", "203.0.113.1")).StatusCode);
    }

    [Fact]
    public async Task Forwarded_address_from_an_unknown_caller_is_ignored()
    {
        await using var app = await StartAsync(new ChatRateLimitOptions { PerClientBurst = 1, PerClientPerMinute = 1 });
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await PostForwardedAsync(client, "10.0.0.9", "203.0.113.1")).StatusCode);
        // Spoofing a different address does not buy a fresh bucket.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostForwardedAsync(client, "10.0.0.9", "203.0.113.2")).StatusCode);
    }

    [Fact]
    public async Task Each_client_has_its_own_bucket()
    {
        await using var app = await StartAsync(new ChatRateLimitOptions { PerClientBurst = 1, PerClientPerMinute = 1 });
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "10.0.0.1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(client, "10.0.0.1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "10.0.0.2")).StatusCode);
    }

    [Fact]
    public async Task Concurrent_slow_requests_are_charged_one_token_each()
    {
        // Regression: with the model's concurrency limiter chained into this middleware, a request that had to wait
        // was charged twice and only 3 of a 5-request burst got through (seen against the real system).
        var release = new TaskCompletionSource();
        await using var app = await StartAsync(
            new ChatRateLimitOptions { PerClientBurst = 5, PerClientPerMinute = 5 },
            async context =>
            {
                await release.Task; // slow model call
                await context.Response.WriteAsync("ok");
            });
        var client = app.GetTestClient();

        var requests = Enumerable.Range(0, 8).Select(_ => PostAsync(client)).ToList();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        release.SetResult();
        var statuses = (await Task.WhenAll(requests)).Select(r => r.StatusCode).ToList();

        Assert.Equal(5, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Other_endpoints_are_not_limited()
    {
        await using var app = await StartAsync(new ChatRateLimitOptions { PerClientBurst = 1, PerClientPerMinute = 1, MaxConcurrent = 1, QueueLimit = 0 });
        var client = app.GetTestClient();

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", TestContext.Current.CancellationToken)).StatusCode);
        }
    }
}
