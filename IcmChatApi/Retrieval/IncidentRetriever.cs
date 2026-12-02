using IcmChatApi.Incidents;
using IcmChatApi.Models;
using Microsoft.Extensions.VectorData;

namespace IcmChatApi.Retrieval;

/// <summary>
/// Vector search over incident chunks, returned as a ranked list of relevant incidents
/// (grouped, thresholded, titled). Stateless, so it can be a singleton.
/// </summary>
public sealed class IncidentRetriever : IIncidentRetriever
{
    // Provisional: relevant incidents seen so far had relevance 0.49-0.56, irrelevant ones < 0.38.
    // To be calibrated in M2 against the golden dataset.
    private const double MinRelevance = 0.40;
    private const int MaxIncidents = 5;

    // Fetch more chunks than incidents we return: one incident can own several chunks.
    private const int ChunkCandidates = 15;

    private readonly VectorStoreCollection<string, IcmChunk> _icmCollection;
    private readonly IncidentCatalog _incidentCatalog;
    private readonly ILogger<IncidentRetriever> _logger;

    public IncidentRetriever(
        VectorStoreCollection<string, IcmChunk> icmCollection,
        IncidentCatalog incidentCatalog,
        ILogger<IncidentRetriever> logger)
    {
        _icmCollection = icmCollection;
        _incidentCatalog = incidentCatalog;
        _logger = logger;
    }

    public async Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct)
    {
        // 1. Collect all chunk hits first: grouping needs to see every chunk of an incident at once.
        var hits = new List<ChunkHit>(ChunkCandidates);
        await foreach (var res in _icmCollection.SearchAsync(query, top: ChunkCandidates, cancellationToken: ct))
        {
            if (res.Score is not { } distance)
            {
                _logger.LogWarning("Vector search returned no score for chunk {ChunkKey}; skipping it", res.Record.Key);
                continue;
            }

            var incidentId = Path.GetFileNameWithoutExtension(res.Record.DocumentId);

            // Local store uses cosine distance (lower = closer); convert to relevance (higher = better).
            // Azure (cosine similarity) is handled in chunk D.
            hits.Add(new ChunkHit(incidentId, res.Record.Content, Relevance: 1 - distance));
        }

        // 2. Group once: threshold, merge chunks per incident, rank, cap.
        var incidents = IncidentGrouping.Group(hits, MinRelevance, MaxIncidents);

        // 3. Attach titles per incident (not per chunk).
        var results = new IcmSearchResult[incidents.Count];
        for (var i = 0; i < incidents.Count; i++)
        {
            var incident = incidents[i];
            if (!_incidentCatalog.TryGet(incident.IncidentId, out var info))
            {
                _logger.LogWarning("Incident {IncidentId} is indexed but missing from the catalog", incident.IncidentId);
            }

            results[i] = new IcmSearchResult(incident.IncidentId, incident.Relevance, incident.Content, info?.Title);
        }

        _logger.LogInformation(
            "Retrieved {IncidentCount} incidents from {ChunkCount} chunks (min relevance {MinRelevance})",
            results.Length, hits.Count, MinRelevance);

        return results;
    }
}
