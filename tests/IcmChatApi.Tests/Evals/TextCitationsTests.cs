using IcmChatBuddy.Evals;

namespace IcmChatApi.Tests.Evals;

public class TextCitationsTests
{
    private static readonly Dictionary<string, string> Titles = new()
    {
        ["incident-03"] = "Cache Stampede on Product Detail Endpoint",
        ["incident-07"] = "File Storage Unavailability After Metadata Service Upgrade",
    };

    [Theory]
    [InlineData("See incident-03 for details.")]
    [InlineData("Related: Incident 3")]
    [InlineData("Related: incident #03")]
    [InlineData("This matches Cache Stampede on Product Detail Endpoint.")]
    [InlineData("Related incidents:\n- #cache-stampede-on-product-detail-endpoint: same symptoms")]
    public void Real_incident_is_mentioned_by_id_or_title(string text)
    {
        var found = TextCitations.Extract(text, Titles);

        Assert.Equal(["incident-03"], found.Mentioned);
        Assert.Empty(found.Invented);
    }

    [Theory]
    [InlineData("Related incidents: #1234", "#1234")]
    [InlineData("Similar to incident 7890.", "incident 7890")]
    [InlineData("Incident ID 104888b6 shows this.", "104888b6")]
    [InlineData("See INC-42.", "INC-42")]
    public void Id_shaped_references_to_non_existing_incidents_are_invented(string text, string expected)
    {
        var found = TextCitations.Extract(text, Titles);

        Assert.Empty(found.Mentioned);
        Assert.Equal([expected], found.Invented);
    }

    [Fact]
    public void Partial_slug_of_a_title_is_not_a_mention() =>
        Assert.Empty(TextCitations.Extract("#cache-stampede: similar", Titles).Mentioned);

    [Fact]
    public void Mentions_are_deduplicated_and_plain_numbers_are_ignored()
    {
        var found = TextCitations.Extract(
            "incident-07 and File Storage Unavailability After Metadata Service Upgrade; p95 went from 300 to 8000 ms.", Titles);

        Assert.Equal(["incident-07"], found.Mentioned);
        Assert.Empty(found.Invented);
    }
}
