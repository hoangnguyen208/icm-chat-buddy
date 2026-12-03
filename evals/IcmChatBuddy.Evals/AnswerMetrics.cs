namespace IcmChatBuddy.Evals;

public sealed record CitedIncident(string IncidentId, double? Relevance, string Reason);

/// <summary>The API's response to one golden question. Non-200 responses have Answered = false and no content.</summary>
public sealed record AnswerResult(
    GoldenQuestion Question,
    int StatusCode,
    double LatencyMs,
    bool Answered,
    string Diagnosis,
    IReadOnlyList<string> RecommendedActions,
    IReadOnlyList<CitedIncident> Citations,
    string? Confidence,
    IReadOnlyList<string>? Searches = null)
{
    public bool Ok => StatusCode == 200;

    public bool CitesExpected => Citations.Any(c => Question.Expected.Contains(c.IncidentId, StringComparer.OrdinalIgnoreCase));

    /// <summary>Every expected incident is cited (the bar for a report with several problems).</summary>
    public bool CitesAllExpected => Question.Expected.All(e => Citations.Any(c => string.Equals(c.IncidentId, e, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Citations of incidents that are neither expected nor listed as also related.</summary>
    public IEnumerable<CitedIncident> WrongCitations => Citations.Where(c =>
        !Question.Expected.Contains(c.IncidentId, StringComparer.OrdinalIgnoreCase) &&
        !(Question.Also ?? []).Contains(c.IncidentId, StringComparer.OrdinalIgnoreCase));
}

/// <param name="AnsweredCorrectly">Answerable, answered, and the expected incident is cited.</param>
/// <param name="AnsweredWithoutExpected">Answerable and answered, but the expected incident is not cited.</param>
/// <param name="WronglyRefused">Answerable but refused.</param>
/// <param name="NegativesRefused">Near-miss/off-topic and refused.</param>
/// <param name="Errors">Non-200 responses; 502 means the model returned an invalid answer twice.</param>
/// <param name="CitationPrecision">Share of citations (on answerable questions) that are expected or also-related.</param>
/// <param name="LlmLatencyP50Ms">Latency of answered requests only: refusals skip the LLM and would hide its cost.</param>
public sealed record AnswerSummary(
    int Answerable, int Negatives,
    int AnsweredCorrectly, int AnsweredWithoutExpected, int WronglyRefused,
    int NegativesRefused, int NegativesAnswered,
    int Errors, int Errors502,
    int Citations, int WrongCitations, double CitationPrecision,
    double LatencyP50Ms, double LatencyP95Ms, double LlmLatencyP50Ms, double LlmLatencyP95Ms,
    IReadOnlyDictionary<string, int> ConfidenceCounts);

public static class AnswerMetrics
{
    public static AnswerSummary Summarize(IReadOnlyList<AnswerResult> results)
    {
        var answerable = results.Where(r => r.Question.ShouldAnswer).ToList();
        var negatives = results.Where(r => !r.Question.ShouldAnswer).ToList();
        var okAnswerable = answerable.Where(r => r.Ok).ToList();
        var okNegatives = negatives.Where(r => r.Ok).ToList();

        var citations = okAnswerable.Where(r => r.Answered).SelectMany(r => r.Citations).Count();
        var wrong = okAnswerable.Where(r => r.Answered).SelectMany(r => r.WrongCitations).Count();

        var latencies = results.Where(r => r.Ok).Select(r => r.LatencyMs).ToList();
        var llmLatencies = results.Where(r => r.Ok && r.Answered).Select(r => r.LatencyMs).ToList();

        return new AnswerSummary(
            answerable.Count, negatives.Count,
            AnsweredCorrectly: okAnswerable.Count(r => r.Answered && r.CitesExpected),
            AnsweredWithoutExpected: okAnswerable.Count(r => r.Answered && !r.CitesExpected),
            WronglyRefused: okAnswerable.Count(r => !r.Answered),
            NegativesRefused: okNegatives.Count(r => !r.Answered),
            NegativesAnswered: okNegatives.Count(r => r.Answered),
            Errors: results.Count(r => !r.Ok),
            Errors502: results.Count(r => r.StatusCode == 502),
            Citations: citations,
            WrongCitations: wrong,
            CitationPrecision: citations == 0 ? 0 : (citations - wrong) / (double)citations,
            LatencyP50Ms: Percentile(latencies, 50),
            LatencyP95Ms: Percentile(latencies, 95),
            LlmLatencyP50Ms: Percentile(llmLatencies, 50),
            LlmLatencyP95Ms: Percentile(llmLatencies, 95),
            ConfidenceCounts: results.Where(r => r.Ok).GroupBy(r => r.Confidence ?? "?").OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count()));
    }

    /// <summary>Nearest-rank percentile: always an observed value, no interpolation. 0 for no data.</summary>
    public static double Percentile(IReadOnlyCollection<double> values, int percentile)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToArray();
        var rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank, 1, sorted.Length) - 1];
    }
}
