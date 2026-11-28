using System.Collections;

namespace IcmChatApi.Retrieval;

/// <summary>One vector-search hit (a chunk). Relevance: higher = more relevant.</summary>
public sealed record ChunkHit(string IncidentId, string Content, double Relevance);

/// <summary>One incident after grouping its chunks.</summary>
public sealed record RetrievedIncident(string IncidentId, double Relevance, string Content);

public static class IncidentGrouping
{
    /// <summary>
    /// Turns chunk hits into a ranked list of incidents:
    /// drop hits below <paramref name="minRelevance"/>, group by incident ID (case-insensitive),
    /// an incident's relevance = its best chunk's relevance, its content = its chunks joined
    /// best-first with a blank line ("\n\n"), order incidents best-first, keep at most
    /// <paramref name="maxIncidents"/>.
    /// </summary>
    public static IReadOnlyList<RetrievedIncident> Group(
        IEnumerable<ChunkHit> hits, double minRelevance, int maxIncidents)
    {
        ArgumentNullException.ThrowIfNull(hits);
        ArgumentOutOfRangeException.ThrowIfNegative(maxIncidents);

        // Enumerate the input exactly once: it may be a one-shot or lazily evaluated sequence.
        var kept = new List<ChunkHit>();
        foreach (var hit in hits)
        {
            if (hit.Relevance >= minRelevance)
            {
                kept.Add(hit);
            }
        }

        if (kept.Count == 0 || maxIncidents == 0)
        {
            return [];
        }

        // One stable sort, best-first. Afterwards the first chunk seen for an incident is its best chunk,
        // and incidents are first seen in best-first order, so no per-group sort and no second sort are needed.
        // Stable = ties keep input order, so results are deterministic (matters for evals and caching).
        var sorted = kept.OrderByDescending(h => h.Relevance).ToArray();

        var slotById = new Dictionary<string, int>(maxIncidents, StringComparer.OrdinalIgnoreCase);
        var best = new ChunkHit[maxIncidents];             // best chunk per incident, in rank order
        var extraContent = new List<string>?[maxIncidents]; // allocated only for incidents with 2+ chunks
        var count = 0;

        foreach (var hit in sorted)
        {
            if (slotById.TryGetValue(hit.IncidentId, out var slot))
            {
                (extraContent[slot] ??= [best[slot].Content]).Add(hit.Content);
            }
            else if (count < maxIncidents)
            {
                slotById.Add(hit.IncidentId, count);
                best[count++] = hit;
            }
            // else: a new incident beyond maxIncidents -> ignored.
        }

        var result = new RetrievedIncident[count];
        for (var i = 0; i < count; i++)
        {
            var content = extraContent[i] is { } parts ? string.Join("\n\n", parts) : best[i].Content;
            result[i] = new RetrievedIncident(best[i].IncidentId, best[i].Relevance, content);
        }

        return result;
    }
}
