using IcmChatApi.Retrieval;

namespace IcmChatApi.Tests.Retrieval;

public class RelevanceTests
{
    [Theory]
    [InlineData(0.0, 1.0)]   // identical
    [InlineData(0.39, 0.61)] // the cache-stampede hit seen locally
    [InlineData(1.0, 0.0)]   // orthogonal
    [InlineData(2.0, -1.0)]  // opposite
    public void Sqlite_cosine_distance_becomes_similarity(double distance, double expected) =>
        Assert.Equal(expected, Relevance.FromScore(distance, VectorScoreKind.CosineDistance), precision: 10);

    [Theory]
    [InlineData(1.0)]   // identical
    [InlineData(0.61)]
    [InlineData(0.0)]   // orthogonal
    [InlineData(-1.0)]  // opposite
    public void Azure_search_score_converts_back_to_the_cosine_similarity_it_came_from(double similarity)
    {
        var azureScore = 1 / (1 + (1 - similarity)); // documented @search.score for the cosine metric

        Assert.Equal(similarity, Relevance.FromScore(azureScore, VectorScoreKind.AzureSearchCosine), precision: 10);
    }

    [Fact]
    public void Raw_azure_score_of_an_unrelated_chunk_would_pass_the_threshold_but_its_relevance_does_not()
    {
        const double minRelevance = 0.40; // IncidentRetriever's threshold
        var azureScore = 1 / (1 + (1 - 0.10)); // similarity 0.10: unrelated

        Assert.True(azureScore > minRelevance); // ~0.53: using the raw score would cite this chunk
        Assert.True(Relevance.FromScore(azureScore, VectorScoreKind.AzureSearchCosine) < minRelevance);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    public void Non_positive_azure_score_is_rejected(double score) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Relevance.FromScore(score, VectorScoreKind.AzureSearchCosine));
}
