using IcmChatApi.Models;

namespace IcmChatApi.Answering;

public enum Confidence { None, Low, Medium, High }

/// <summary>A citation that was checked against what retrieval actually returned.</summary>
public sealed record ValidatedCitation(string IncidentId, string? Title, string Reason, double? Relevance);

/// <summary>The final, code-checked answer. Answered = false means a refusal.</summary>
public sealed record ValidatedAnswer(
    bool Answered,
    string Diagnosis,
    IReadOnlyList<string> RecommendedActions,
    IReadOnlyList<ValidatedCitation> Citations,
    Confidence Confidence,
    IReadOnlyList<string> DroppedCitationIds);

public static class AnswerValidator
{
    public const string NotEnoughData = "Not enough data in ICM history";

    // Provisional confidence bands on the best cited relevance (1 - cosine distance). Calibrated in M2.
    public const double HighConfidenceMin = 0.55;
    public const double MediumConfidenceMin = 0.45;

    /// <summary>The refusal answer: not answered, no citations, Confidence.None.</summary>
    public static ValidatedAnswer Refusal(IReadOnlyList<string>? droppedCitationIds = null) =>
        new(false, NotEnoughData, [], [], Confidence.None, droppedCitationIds ?? []);

    /// <summary>
    /// Checks the model's answer against the incidents that were actually retrieved.
    /// Rules (see AnswerValidatorTests):
    /// - a citation is kept only if its IncidentId (trimmed, case-insensitive) is one of the retrieved incidents;
    ///   the kept citation uses the retrieved incident's canonical ID, title and relevance;
    /// - repeated citations of the same incident are kept once (the first);
    /// - IDs of citations that were not retrieved are reported in DroppedCitationIds (as the model wrote them);
    /// - nothing retrieved, a blank diagnosis, or no valid citation left => Refusal (keeping DroppedCitationIds);
    /// - recommended actions are trimmed and blank ones removed;
    /// - Confidence comes from the best relevance among kept citations:
    ///   >= HighConfidenceMin => High, >= MediumConfidenceMin => Medium, otherwise (or no score) => Low.
    /// </summary>
    public static ValidatedAnswer Validate(IcmAnswer answer, IReadOnlyList<IcmSearchResult> retrieved)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(retrieved);

        // The model's output is untrusted input: deserialized JSON can hold nulls despite the non-nullable types.
        if (retrieved.Count == 0 || string.IsNullOrWhiteSpace(answer.Diagnosis))
        {
            return Refusal();
        }

        var retrievedById = new Dictionary<string, IcmSearchResult>(retrieved.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var incident in retrieved)
        {
            retrievedById.TryAdd(incident.IncidentId, incident);
        }

        var citations = new List<ValidatedCitation>();
        var citedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dropped = new List<string>();
        double? bestRelevance = null;

        foreach (var citation in answer.Citations ?? [])
        {
            if (citation?.IncidentId is not { } writtenId)
            {
                continue;
            }

            if (!retrievedById.TryGetValue(writtenId.Trim(), out var incident))
            {
                dropped.Add(writtenId); // as the model wrote it, for logging and evals
                continue;
            }

            if (!citedIds.Add(incident.IncidentId))
            {
                continue; // same incident cited again: keep the first
            }

            // ID, title and relevance come from our retrieval data, never from the model's text.
            citations.Add(new ValidatedCitation(incident.IncidentId, incident.Title, citation.Reason?.Trim() ?? "", incident.Score));

            if (incident.Score is { } score && (bestRelevance is null || score > bestRelevance))
            {
                bestRelevance = score;
            }
        }

        if (citations.Count == 0)
        {
            return Refusal(dropped);
        }

        var actions = new List<string>();
        foreach (var action in answer.RecommendedActions ?? [])
        {
            if (!string.IsNullOrWhiteSpace(action))
            {
                actions.Add(action.Trim());
            }
        }

        return new ValidatedAnswer(true, answer.Diagnosis.Trim(), actions, citations, ConfidenceFor(bestRelevance), dropped);
    }

    private static Confidence ConfidenceFor(double? bestRelevance) => bestRelevance switch
    {
        >= HighConfidenceMin => Confidence.High,
        >= MediumConfidenceMin => Confidence.Medium,
        _ => Confidence.Low, // includes "no score": never invent a high confidence
    };
}
