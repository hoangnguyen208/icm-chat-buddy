using System.Diagnostics.Metrics;

namespace IcmChatApi.Telemetry;

/// <summary>How a chat request ended. Each refusal reason is separate: they have different fixes.</summary>
public enum AnswerOutcome
{
    Answered,
    /// <summary>No incident above the relevance threshold; the model was not called.</summary>
    RefusedNothingRetrieved,
    /// <summary>Incidents were retrieved but the model cited none of them (the eval's main failure mode).</summary>
    RefusedNoValidCitation,
    /// <summary>The model's output could not be parsed, even after a retry (HTTP 502).</summary>
    InvalidModelOutput,
    /// <summary>All model slots busy and the wait queue full (HTTP 429).</summary>
    RejectedBusy,
}

/// <summary>
/// App-level metrics that the libraries do not provide. Token usage and LLM latency come from
/// Microsoft.Extensions.AI's own meter ("Experimental.Microsoft.Extensions.AI"), registered in ServiceDefaults.
/// </summary>
public sealed class ChatMetrics
{
    public const string MeterName = "IcmChatBuddy.Chat";
    public const string AnswersInstrument = "icm.chat.answers";
    public const string CacheLookupsInstrument = "icm.chat.cache.lookups";
    public const string RetrievedIncidentsInstrument = "icm.chat.retrieved_incidents";

    private readonly Counter<long> _answers;
    private readonly Counter<long> _cacheLookups;
    private readonly Histogram<int> _retrievedIncidents;

    public ChatMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _answers = meter.CreateCounter<long>(AnswersInstrument, "{answer}", "Chat requests by outcome.");
        _cacheLookups = meter.CreateCounter<long>(CacheLookupsInstrument, "{lookup}", "LLM response cache lookups by result (hit/miss).");
        _retrievedIncidents = meter.CreateHistogram<int>(RetrievedIncidentsInstrument, "{incident}", "Incidents above the relevance threshold per request.");
    }

    public void RecordAnswer(AnswerOutcome outcome) =>
        _answers.Add(1, new KeyValuePair<string, object?>("outcome", TagValue(outcome)));

    public void RecordCacheLookup(bool hit) =>
        _cacheLookups.Add(1, new KeyValuePair<string, object?>("result", hit ? "hit" : "miss"));

    public void RecordRetrievedIncidents(int count) => _retrievedIncidents.Record(count);

    internal static string TagValue(AnswerOutcome outcome) => outcome switch
    {
        AnswerOutcome.Answered => "answered",
        AnswerOutcome.RefusedNothingRetrieved => "refused_nothing_retrieved",
        AnswerOutcome.RefusedNoValidCitation => "refused_no_valid_citation",
        AnswerOutcome.InvalidModelOutput => "invalid_model_output",
        AnswerOutcome.RejectedBusy => "rejected_busy",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };
}
