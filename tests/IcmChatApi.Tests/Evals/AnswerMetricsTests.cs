using IcmChatBuddy.Evals;

namespace IcmChatApi.Tests.Evals;

public class AnswerMetricsTests
{
    private static AnswerResult Result(string category, string[] expected, int status, double ms, bool answered, string[]? also = null, params string[] cited) =>
        new(new GoldenQuestion("q", category, "?", expected, also), status, ms, answered, "", [],
            cited.Select(id => new CitedIncident(id, 0.5, "r")).ToList(), answered ? "High" : "None");

    [Fact]
    public void Classifies_answers_refusals_and_errors()
    {
        var results = new[]
        {
            Result("answerable", ["incident-01"], 200, 1000, true, null, "incident-01"),               // correct
            Result("answerable", ["incident-02"], 200, 1000, true, null, "incident-09"),               // answered, wrong incident
            Result("answerable", ["incident-03"], 200, 100, false),                                     // wrongly refused
            Result("answerable", ["incident-04"], 502, 2000, false),                                   // error
            Result("near_miss", [], 200, 100, false),                                                  // correctly refused
            Result("off_topic", [], 200, 1000, true, null, "incident-05"),                             // should have refused
        };

        var s = AnswerMetrics.Summarize(results);

        Assert.Equal((4, 2), (s.Answerable, s.Negatives));
        Assert.Equal((1, 1, 1), (s.AnsweredCorrectly, s.AnsweredWithoutExpected, s.WronglyRefused));
        Assert.Equal((1, 1), (s.NegativesRefused, s.NegativesAnswered));
        Assert.Equal((1, 1), (s.Errors, s.Errors502));
    }

    [Fact]
    public void Citation_precision_counts_also_related_incidents_as_correct()
    {
        var results = new[]
        {
            Result("answerable", ["incident-12"], 200, 1000, true, ["incident-03"], "incident-12", "incident-03", "incident-25"),
            Result("near_miss", [], 200, 100, false),
        };

        var s = AnswerMetrics.Summarize(results);

        Assert.Equal((3, 1), (s.Citations, s.WrongCitations)); // only incident-25 is wrong
        Assert.Equal(2 / 3.0, s.CitationPrecision, 10);
    }

    [Fact]
    public void Llm_latency_excludes_refusals_and_errors()
    {
        var results = new[]
        {
            Result("answerable", ["incident-01"], 200, 10_000, true, null, "incident-01"),
            Result("answerable", ["incident-02"], 200, 20_000, true, null, "incident-02"),
            Result("near_miss", [], 200, 300, false),
            Result("answerable", ["incident-03"], 502, 90_000, false),
        };

        var s = AnswerMetrics.Summarize(results);

        Assert.Equal(10_000, s.LlmLatencyP50Ms);
        Assert.Equal(20_000, s.LlmLatencyP95Ms);
        Assert.Equal(10_000, s.LatencyP50Ms); // 300, 10000, 20000 -> nearest rank 2
    }

    [Theory]
    [InlineData(50, 5)]
    [InlineData(95, 10)]
    [InlineData(10, 1)]
    [InlineData(100, 10)]
    public void Percentile_is_nearest_rank(int percentile, double expected) =>
        Assert.Equal(expected, AnswerMetrics.Percentile(Enumerable.Range(1, 10).Select(i => (double)i).ToArray(), percentile));

    [Fact]
    public void Percentile_of_nothing_is_zero() => Assert.Equal(0, AnswerMetrics.Percentile([], 95));
}
