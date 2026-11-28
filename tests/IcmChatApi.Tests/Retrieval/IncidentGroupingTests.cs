using IcmChatApi.Retrieval;

namespace IcmChatApi.Tests.Retrieval;

// Numbers are real: they come from the "upload or download files" trace,
// converted from cosine distance to relevance (relevance = 1 - distance).
public class IncidentGroupingTests
{
    private const double NoThreshold = double.MinValue;

    [Fact]
    public void Empty_input_returns_empty()
    {
        var result = IncidentGrouping.Group([], minRelevance: 0.4, maxIncidents: 5);

        Assert.Empty(result);
    }

    [Fact]
    public void Chunks_of_the_same_incident_become_one_incident_with_the_best_relevance()
    {
        ChunkHit[] hits =
        [
            new("incident-07", "## Summary ... body", 0.49),
            new("incident-07", "# File Storage Unavailability ...", 0.27),
        ];

        var result = IncidentGrouping.Group(hits, NoThreshold, maxIncidents: 5);

        var incident = Assert.Single(result);
        Assert.Equal("incident-07", incident.IncidentId);
        Assert.Equal(0.49, incident.Relevance);
    }

    [Fact]
    public void Content_joins_all_chunks_best_first()
    {
        ChunkHit[] hits =
        [
            new("incident-07", "heading chunk", 0.27),
            new("incident-07", "body chunk", 0.49),
        ];

        var result = IncidentGrouping.Group(hits, NoThreshold, maxIncidents: 5);

        Assert.Equal("body chunk\n\nheading chunk", Assert.Single(result).Content);
    }

    [Fact]
    public void Incidents_are_ordered_best_first()
    {
        ChunkHit[] hits =
        [
            new("incident-05", "c", 0.30),
            new("incident-07", "a", 0.49),
            new("incident-11", "b", 0.37),
        ];

        var result = IncidentGrouping.Group(hits, NoThreshold, maxIncidents: 5);

        Assert.Equal(["incident-07", "incident-11", "incident-05"], result.Select(r => r.IncidentId));
    }

    [Fact]
    public void Hits_below_the_threshold_are_dropped_and_equal_is_kept()
    {
        ChunkHit[] hits =
        [
            new("incident-07", "a", 0.49),
            new("incident-11", "b", 0.40), // exactly at threshold -> kept
            new("incident-05", "c", 0.30), // below -> dropped
        ];

        var result = IncidentGrouping.Group(hits, minRelevance: 0.40, maxIncidents: 5);

        Assert.Equal(["incident-07", "incident-11"], result.Select(r => r.IncidentId));
    }

    [Fact]
    public void A_weak_chunk_does_not_leak_into_a_strong_incident()
    {
        // The heading chunk of incident-07 is below the threshold, so only the body counts.
        ChunkHit[] hits =
        [
            new("incident-07", "body chunk", 0.49),
            new("incident-07", "heading chunk", 0.27),
        ];

        var result = IncidentGrouping.Group(hits, minRelevance: 0.40, maxIncidents: 5);

        Assert.Equal("body chunk", Assert.Single(result).Content);
    }

    [Fact]
    public void All_hits_below_threshold_returns_empty_so_the_caller_can_refuse()
    {
        ChunkHit[] hits = [new("incident-01", "a", 0.30), new("incident-19", "b", 0.28)];

        var result = IncidentGrouping.Group(hits, minRelevance: 0.40, maxIncidents: 5);

        Assert.Empty(result);
    }

    [Fact]
    public void Keeps_at_most_maxIncidents()
    {
        var hits = Enumerable.Range(1, 8)
            .Select(i => new ChunkHit($"incident-{i:00}", "x", 0.9 - i * 0.01));

        var result = IncidentGrouping.Group(hits, NoThreshold, maxIncidents: 5);

        Assert.Equal(5, result.Count);
        Assert.Equal("incident-01", result[0].IncidentId);
    }

    [Fact]
    public void Incident_ids_are_grouped_case_insensitively()
    {
        ChunkHit[] hits = [new("incident-03", "a", 0.55), new("Incident-03", "b", 0.40)];

        var result = IncidentGrouping.Group(hits, NoThreshold, maxIncidents: 5);

        Assert.Single(result);
    }

    [Fact]
    public void Input_is_enumerated_only_once()
    {
        var enumerations = 0;
        IEnumerable<ChunkHit> OneShot()
        {
            enumerations++;
            yield return new ChunkHit("incident-07", "a", 0.49);
        }

        IncidentGrouping.Group(OneShot(), NoThreshold, maxIncidents: 5);

        Assert.Equal(1, enumerations);
    }

    [Fact]
    public void Negative_maxIncidents_is_a_caller_bug()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IncidentGrouping.Group([], NoThreshold, maxIncidents: -1));
    }
}
