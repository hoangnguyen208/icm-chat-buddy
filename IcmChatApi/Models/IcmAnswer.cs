using System.ComponentModel;

namespace IcmChatApi.Models;

/// <summary>
/// The structured answer the model must produce (sent to it as a JSON schema by GetResponseAsync&lt;T&gt;).
/// Deliberately has no Confidence: that is computed in code from retrieval scores, not self-reported by the model.
/// </summary>
[Description("A diagnosis of the user's incident, grounded only in the provided historical ICM incidents.")]
public sealed record IcmAnswer(
    [property: Description("Brief explanation of the likely cause, based only on the provided incidents.")]
    string Diagnosis,

    [property: Description("Concrete actions that were taken in the provided incidents, one action per item.")]
    IReadOnlyList<string> RecommendedActions,

    [property: Description("The provided incidents that support the diagnosis. Cite only incidents that were provided.")]
    IReadOnlyList<Citation> Citations);

public sealed record Citation(
    [property: Description("Exact incident ID copied from the provided incidents, e.g. \"incident-03\".")]
    string IncidentId,

    [property: Description("One sentence on why this incident supports the diagnosis.")]
    string Reason);
