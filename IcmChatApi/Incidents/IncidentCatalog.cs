using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace IcmChatApi.Incidents;

/// <summary>
/// Read-only lookup of incident metadata (title, service) by incident ID,
/// loaded once from incidents.json, which is JSON Lines (one object per line).
/// </summary>
public sealed class IncidentCatalog
{
    // Case-insensitive so "Incident-03" (as the model sometimes writes it) still matches "incident-03".
    private readonly Dictionary<string, IncidentInfo> _incidents = new(StringComparer.OrdinalIgnoreCase);

    public IncidentCatalog(string filePath)
    {
        var lineNumber = 0;
        foreach (var line in File.ReadLines(filePath))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue; // e.g. trailing newline at end of file
            }

            IncidentInfo? incident;
            try
            {
                incident = JsonSerializer.Deserialize<IncidentInfo>(line);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{filePath}:{lineNumber}: invalid JSON. {ex.Message}", ex);
            }

            // Fail fast at startup rather than run with a silently incomplete catalog.
            if (incident is null || string.IsNullOrWhiteSpace(incident.Id))
            {
                throw new InvalidDataException($"{filePath}:{lineNumber}: incident has no 'id'.");
            }

            if (!_incidents.TryAdd(incident.Id, incident))
            {
                throw new InvalidDataException($"{filePath}:{lineNumber}: duplicate incident id '{incident.Id}'.");
            }
        }
    }

    public int Count => _incidents.Count;

    public bool TryGet(string incidentId, [NotNullWhen(true)] out IncidentInfo? info) =>
        _incidents.TryGetValue(incidentId, out info);
}
