using IcmChatApi.Answering;
using IcmChatApi.Models;

namespace IcmChatApi.Tests.Answering;

public class AnswerValidatorTests
{
    // What retrieval returned for the "upload or download files" question (relevance = 1 - distance).
    private static readonly IcmSearchResult[] Retrieved =
    [
        new("incident-07", 0.49, "## Summary ...", "File Storage Unavailability After Metadata Service Upgrade"),
        new("incident-11", 0.42, "# Configuration Drift ...", "Configuration Drift Causing Inconsistent Behavior Across Regions"),
    ];

    private static IcmAnswer Answer(params Citation[] citations) =>
        new("TLS mismatch after the metadata service upgrade.", ["Roll back the deployment."], citations);

    [Fact]
    public void Valid_citation_is_kept_with_title_and_relevance_from_retrieval()
    {
        var result = AnswerValidator.Validate(Answer(new Citation("incident-07", "Same symptoms.")), Retrieved);

        Assert.True(result.Answered);
        var citation = Assert.Single(result.Citations);
        Assert.Equal("incident-07", citation.IncidentId);
        Assert.Equal("File Storage Unavailability After Metadata Service Upgrade", citation.Title);
        Assert.Equal("Same symptoms.", citation.Reason);
        Assert.Equal(0.49, citation.Relevance);
    }

    [Fact]
    public void Citation_of_an_incident_that_was_not_retrieved_is_dropped_and_reported()
    {
        var result = AnswerValidator.Validate(
            Answer(new Citation("incident-07", "a"), new Citation("#1234", "made up")), Retrieved);

        Assert.Equal(["incident-07"], result.Citations.Select(c => c.IncidentId));
        Assert.Equal(["#1234"], result.DroppedCitationIds);
    }

    [Theory]
    [InlineData("Incident-07")]
    [InlineData(" incident-07 ")]
    [InlineData("INCIDENT-07")]
    public void Ids_are_matched_trimmed_and_case_insensitively_and_normalized(string written)
    {
        var result = AnswerValidator.Validate(Answer(new Citation(written, "a")), Retrieved);

        Assert.Equal("incident-07", Assert.Single(result.Citations).IncidentId);
    }

    [Fact]
    public void Repeated_citation_of_the_same_incident_is_kept_once()
    {
        var result = AnswerValidator.Validate(
            Answer(new Citation("incident-07", "first"), new Citation("Incident-07", "second")), Retrieved);

        Assert.Equal("first", Assert.Single(result.Citations).Reason);
    }

    [Fact]
    public void No_valid_citation_left_is_a_refusal_that_still_reports_dropped_ids()
    {
        var result = AnswerValidator.Validate(Answer(new Citation("incident-99", "a")), Retrieved);

        Assert.False(result.Answered);
        Assert.Equal(AnswerValidator.NotEnoughData, result.Diagnosis);
        Assert.Empty(result.Citations);
        Assert.Empty(result.RecommendedActions);
        Assert.Equal(Confidence.None, result.Confidence);
        Assert.Equal(["incident-99"], result.DroppedCitationIds);
    }

    [Fact]
    public void No_citations_at_all_is_a_refusal()
    {
        var result = AnswerValidator.Validate(Answer(), Retrieved);

        Assert.False(result.Answered);
    }

    [Fact]
    public void Nothing_retrieved_is_a_refusal_even_if_the_model_answered()
    {
        var result = AnswerValidator.Validate(Answer(new Citation("incident-07", "a")), []);

        Assert.False(result.Answered);
        Assert.Equal(AnswerValidator.NotEnoughData, result.Diagnosis);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_diagnosis_is_a_refusal(string diagnosis)
    {
        var answer = new IcmAnswer(diagnosis, ["x"], [new Citation("incident-07", "a")]);

        Assert.False(AnswerValidator.Validate(answer, Retrieved).Answered);
    }

    [Fact]
    public void Recommended_actions_are_trimmed_and_blank_ones_removed()
    {
        var answer = new IcmAnswer("d", ["  Roll back.  ", "", "   ", "Add TLS checks."], [new Citation("incident-07", "a")]);

        var result = AnswerValidator.Validate(answer, Retrieved);

        Assert.Equal(["Roll back.", "Add TLS checks."], result.RecommendedActions);
    }

    [Theory]
    [InlineData(0.58, Confidence.High)]   // cache-stampede question
    [InlineData(0.55, Confidence.High)]   // boundary
    [InlineData(0.49, Confidence.Medium)] // file-upload question
    [InlineData(0.45, Confidence.Medium)] // boundary
    [InlineData(0.41, Confidence.Low)]
    public void Confidence_comes_from_the_best_cited_relevance(double relevance, Confidence expected)
    {
        IcmSearchResult[] retrieved = [new("incident-07", relevance, "c", "t"), new("incident-11", 0.40, "c", "t")];

        var result = AnswerValidator.Validate(
            Answer(new Citation("incident-11", "weaker"), new Citation("incident-07", "best")), retrieved);

        Assert.Equal(expected, result.Confidence);
    }

    [Fact]
    public void Confidence_ignores_retrieved_incidents_that_were_not_cited()
    {
        // incident-07 is strong but not cited; only incident-11 (0.42) supports the answer.
        var result = AnswerValidator.Validate(Answer(new Citation("incident-11", "a")), Retrieved);

        Assert.Equal(Confidence.Low, result.Confidence);
    }

    [Fact]
    public void Missing_score_gives_low_confidence_not_a_made_up_one()
    {
        IcmSearchResult[] retrieved = [new("incident-07", null, "c", "t")];

        var result = AnswerValidator.Validate(Answer(new Citation("incident-07", "a")), retrieved);

        Assert.True(result.Answered);
        Assert.Equal(Confidence.Low, result.Confidence);
        Assert.Null(Assert.Single(result.Citations).Relevance);
    }
}
