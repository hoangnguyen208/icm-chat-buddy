namespace IcmChatApi.Retrieval;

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
}
