namespace IcmChatBuddy.Evals;

/// <summary>An incident as retrieved for a question, with no relevance threshold applied.</summary>
public sealed record RankedIncident(string IncidentId, double Relevance);

/// <summary>What retrieval returned for one golden question.</summary>
public sealed record QuestionResult(GoldenQuestion Question, IReadOnlyList<RankedIncident> Ranked)
{
    /// <summary>1-based rank of the first expected incident, or null if it was not retrieved.</summary>
    public int? Rank
    {
        get
        {
            for (var i = 0; i < Ranked.Count; i++)
            {
                if (Question.Expected.Contains(Ranked[i].IncidentId, StringComparer.OrdinalIgnoreCase))
                {
                    return i + 1;
                }
            }

            return null;
        }
    }

    public double? ExpectedRelevance => Rank is { } r ? Ranked[r - 1].Relevance : null;
    public double TopRelevance => Ranked.Count > 0 ? Ranked[0].Relevance : 0;
}

/// <param name="AnswerableKept">Answerable questions whose expected incident is in the top MaxIncidents and above the threshold.</param>
/// <param name="AnswerableRefused">Answerable questions with nothing above the threshold: the user would get a refusal.</param>
/// <param name="NegativesRefused">Near-miss and off-topic questions with nothing above the threshold.</param>
public sealed record ThresholdPoint(double Threshold, int AnswerableKept, int AnswerableRefused, int NegativesRefused, double BalancedAccuracy);

public sealed record RetrievalSummary(
    int Answerable, int Negatives, double HitAt1, double HitAt3, double HitAt5, double Mrr,
    IReadOnlyList<ThresholdPoint> Sweep, double RecommendedThreshold);

/// <summary>Pure metric computations over retrieval results; no I/O, so they are unit-testable.</summary>
public static class RetrievalMetrics
{
    public static RetrievalSummary Summarize(IReadOnlyList<QuestionResult> results, IReadOnlyList<double> thresholds, int maxIncidents)
    {
        var answerable = results.Where(r => r.Question.ShouldAnswer).ToList();
        var negatives = results.Where(r => !r.Question.ShouldAnswer).ToList();
        if (answerable.Count == 0 || negatives.Count == 0)
        {
            throw new ArgumentException("Need both answerable and negative questions.", nameof(results));
        }

        double HitAt(int k) => answerable.Count(r => r.Rank <= k) / (double)answerable.Count;
        var mrr = answerable.Average(r => r.Rank is { } rank ? 1.0 / rank : 0);

        var sweep = thresholds.Select(t =>
        {
            var kept = answerable.Count(r => r.Rank <= maxIncidents && r.ExpectedRelevance >= t);
            var answerableRefused = answerable.Count(r => r.TopRelevance < t);
            var negativesRefused = negatives.Count(r => r.TopRelevance < t);
            var balanced = (kept / (double)answerable.Count + negativesRefused / (double)negatives.Count) / 2;
            return new ThresholdPoint(t, kept, answerableRefused, negativesRefused, balanced);
        }).ToList();

        return new RetrievalSummary(answerable.Count, negatives.Count, HitAt(1), HitAt(3), HitAt(5), mrr, sweep, Recommend(sweep));
    }

    /// <summary>
    /// Highest balanced accuracy; among ties the middle one, so the choice is not on the edge of the good range
    /// (an edge value flips with the smallest change in scores).
    /// </summary>
    public static double Recommend(IReadOnlyList<ThresholdPoint> sweep)
    {
        var best = sweep.Max(p => p.BalancedAccuracy);
        var ties = sweep.Where(p => Math.Abs(p.BalancedAccuracy - best) < 1e-9).ToList();
        return ties[ties.Count / 2].Threshold;
    }
}
