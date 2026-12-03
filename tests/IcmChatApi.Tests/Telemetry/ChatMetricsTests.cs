using IcmChatApi.Answering;
using IcmChatApi.Models;
using IcmChatApi.Telemetry;
using IcmChatApi.Tests.TestDoubles;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IcmChatApi.Tests.Telemetry;

public class ChatMetricsTests
{
    private static readonly IcmSearchResult Incident07 = new("incident-07", 0.6, "## Summary ...", "File Storage Unavailability");

    private const string Cited =
        """{"diagnosis":"TLS mismatch.","recommendedActions":["Roll back."],"citations":[{"incidentId":"incident-07","reason":"Same."}]}""";

    private const string NotCited = """{"diagnosis":"TLS mismatch.","recommendedActions":["Roll back."],"citations":[]}""";

    [Theory]
    [InlineData(Cited, true, "answered")]
    [InlineData(NotCited, true, "refused_no_valid_citation")]
    [InlineData(Cited, false, "refused_nothing_retrieved")]
    public async Task Each_request_records_exactly_one_outcome(string modelOutput, bool retrieves, string expectedOutcome)
    {
        var (metrics, factory) = TestMetrics.Create();
        using var answers = new MetricCollector<long>(factory, ChatMetrics.MeterName, ChatMetrics.AnswersInstrument);
        var assistant = new IcmAssistant(new FakeChatClient(modelOutput), new FakeRetriever(retrieves ? [Incident07] : []),
            NullLogger<IcmAssistant>.Instance, metrics);

        await assistant.AskAsync("Why could customers not upload files?", CancellationToken.None);

        var measurement = Assert.Single(answers.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(expectedOutcome, measurement.Tags["outcome"]);
    }

    [Fact]
    public async Task Invalid_model_output_is_recorded_and_still_thrown()
    {
        var (metrics, factory) = TestMetrics.Create();
        using var answers = new MetricCollector<long>(factory, ChatMetrics.MeterName, ChatMetrics.AnswersInstrument);
        var assistant = new IcmAssistant(new FakeChatClient("not json"), new FakeRetriever([Incident07]),
            NullLogger<IcmAssistant>.Instance, metrics);

        await Assert.ThrowsAsync<AnswerFormatException>(() => assistant.AskAsync("Why?", CancellationToken.None));

        Assert.Equal("invalid_model_output", Assert.Single(answers.GetMeasurementSnapshot()).Tags["outcome"]);
    }

    [Fact]
    public async Task Cache_lookups_are_counted_as_miss_then_hit()
    {
        var (metrics, factory) = TestMetrics.Create();
        using var lookups = new MetricCollector<long>(factory, ChatMetrics.MeterName, ChatMetrics.CacheLookupsInstrument);
        var cache = new MeteredDistributedCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), metrics);

        Assert.Null(await cache.GetAsync("k"));
        await cache.SetAsync("k", [1], new DistributedCacheEntryOptions());
        Assert.NotNull(await cache.GetAsync("k"));

        Assert.Equal(["miss", "hit"], lookups.GetMeasurementSnapshot().Select(m => m.Tags["result"]));
    }

    [Fact]
    public void Every_outcome_has_a_tag_value() =>
        Assert.All(Enum.GetValues<AnswerOutcome>(), o => Assert.False(string.IsNullOrEmpty(ChatMetrics.TagValue(o))));
}
