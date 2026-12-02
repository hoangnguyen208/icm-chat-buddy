using IcmChatApi.Models;

namespace IcmChatApi.Retrieval;

/// <summary>Finds the historical incidents relevant to a query, ranked best-first.</summary>
public interface IIncidentRetriever
{
    Task<IReadOnlyList<IcmSearchResult>> SearchAsync(string query, CancellationToken ct);
}
