namespace IcmChatApi.Retrieval;

/// <summary>What the vector store's search score means. Each store reports cosine closeness on its own scale.</summary>
public enum VectorScoreKind
{
    /// <summary>SQLite (sqlite-vec) with CosineDistance: 1 - cosine similarity, lower is closer.</summary>
    CosineDistance,

    /// <summary>
    /// Azure AI Search with the cosine metric: @search.score = 1 / (1 + cosine distance), range 0.333-1, higher is closer.
    /// See https://learn.microsoft.com/azure/search/vector-search-ranking
    /// </summary>
    AzureSearchCosine,
}

/// <summary>
/// Converts a store-specific score to one scale, cosine similarity (higher = more relevant), so the relevance
/// threshold and confidence bands mean the same thing whichever store is used.
/// </summary>
public static class Relevance
{
    public static double FromScore(double score, VectorScoreKind kind) => kind switch
    {
        VectorScoreKind.CosineDistance => 1 - score,

        // score = 1 / (1 + (1 - similarity))  =>  similarity = 2 - 1 / score
        VectorScoreKind.AzureSearchCosine when score > 0 => 2 - 1 / score,
        VectorScoreKind.AzureSearchCosine => throw new ArgumentOutOfRangeException(
            nameof(score), score, "Azure AI Search cosine scores are always positive."),

        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
