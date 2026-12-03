using IcmChatBuddy.Evals;

namespace IcmChatApi.Tests.Evals;

public class RetrievalMetricsTests
{
    private static QuestionResult Answerable(string expected, params (string Id, double Relevance)[] ranked) =>
        new(new GoldenQuestion("q-" + expected, "answerable", "?", [expected], null), ranked.Select(r => new RankedIncident(r.Id, r.Relevance)).ToList());

    private static QuestionResult Negative(params (string Id, double Relevance)[] ranked) =>
        new(new GoldenQuestion("n", "near_miss", "?", [], null), ranked.Select(r => new RankedIncident(r.Id, r.Relevance)).ToList());

    [Fact]
    public void Rank_is_one_based_position_of_the_expected_incident_and_null_when_missing()
    {
        Assert.Equal(2, Answerable("b", ("a", 0.6), ("b", 0.5)).Rank);
        Assert.Null(Answerable("z", ("a", 0.6)).Rank);
        Assert.Null(Answerable("z").Rank);
    }

    [Fact]
    public void Hit_rate_and_mrr()
    {
        var results = new[]
        {
            Answerable("a", ("a", 0.7)),                          // rank 1
            Answerable("b", ("x", 0.7), ("y", 0.6), ("b", 0.5)),  // rank 3
            Answerable("c", ("x", 0.7)),                          // missing
            Negative(("x", 0.2)),
        };

        var s = RetrievalMetrics.Summarize(results, [0.4], maxIncidents: 5);

        Assert.Equal(1 / 3.0, s.HitAt1, 10);
        Assert.Equal(2 / 3.0, s.HitAt3, 10);
        Assert.Equal((1 + 1 / 3.0 + 0) / 3, s.Mrr, 10);
    }

    [Fact]
    public void Sweep_counts_kept_answers_and_refusals_at_each_threshold()
    {
        var results = new[]
        {
            Answerable("a", ("a", 0.55)),
            Answerable("b", ("x", 0.60), ("b", 0.45)), // answer survives 0.40 but not 0.50; something still retrieved
            Negative(("x", 0.42)),
            Negative(("y", 0.30)),
        };

        var s = RetrievalMetrics.Summarize(results, [0.40, 0.50], maxIncidents: 5);

        Assert.Equal(new ThresholdPoint(0.40, 2, 0, 1, (2 / 2.0 + 1 / 2.0) / 2), s.Sweep[0]);
        Assert.Equal(new ThresholdPoint(0.50, 1, 0, 2, (1 / 2.0 + 2 / 2.0) / 2), s.Sweep[1]);
    }

    [Fact]
    public void Expected_incident_beyond_max_incidents_is_not_kept()
    {
        var ranked = Enumerable.Range(0, 5).Select(i => ($"x{i}", 0.9)).Append(("a", 0.8)).ToArray();

        var s = RetrievalMetrics.Summarize([Answerable("a", ranked), Negative()], [0.4], maxIncidents: 5);

        Assert.Equal(0, s.Sweep[0].AnswerableKept);
    }

    [Fact]
    public void Recommendation_is_the_middle_of_tied_best_thresholds()
    {
        var sweep = new[] { 0.30, 0.35, 0.40, 0.45, 0.50 }
            .Select((t, i) => new ThresholdPoint(t, 0, 0, 0, i is >= 1 and <= 3 ? 0.9 : 0.5))
            .ToList();

        Assert.Equal(0.40, RetrievalMetrics.Recommend(sweep));
    }
}
