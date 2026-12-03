namespace IcmChatApi.Retrieval;

/// <summary>Retrieval for a question asked after earlier turns of the same conversation.</summary>
public enum FollowUpRetrieval
{
    /// <summary>Search the new question only ("how was it fixed?" has no subject).</summary>
    CurrentOnly,

    /// <summary>Search the previous question and the new one as one text (the old topic can leak into a new one).</summary>
    Combined,

    /// <summary>Search both, keep the best relevance per incident: the new question alone still competes.</summary>
    Merge,
}

/// <summary>Retrieval tuning. Bound from the "Retrieval" configuration section; the store decides ScoreKind.</summary>
public sealed record RetrievalOptions
{
    /// <summary>
    /// Incidents below this cosine similarity are not cited; with none left the assistant refuses.
    /// Calibrated per embedding model with the golden set. all-minilm (evals/results/retrieval-local.md): correct
    /// incidents scored >= 0.45, the best near-miss/off-topic match 0.37; 0.425 is the middle of the separating range.
    /// Re-calibrate for another model (Azure: set Retrieval:MinRelevance).
    /// </summary>
    public double MinRelevance { get; init; } = 0.425;

    public int MaxIncidents { get; init; } = 5;

    /// <summary>Chunks fetched per query; more than MaxIncidents because one incident can own several chunks.</summary>
    public int ChunkCandidates { get; init; } = 15;

    public VectorScoreKind ScoreKind { get; init; } = VectorScoreKind.CosineDistance;

    /// <summary>How a follow-up question is searched; chosen by measurement (evals/results/multiturn-*.md).</summary>
    public FollowUpRetrieval FollowUp { get; init; } = FollowUpRetrieval.Merge;
}
