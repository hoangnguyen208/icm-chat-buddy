// Evaluations over the golden set (evals/golden.json), against the real local system.
//   dotnet run --project evals/IcmChatBuddy.Evals -- retrieval [label]   retrieval only, no LLM (~2 min)
//   dotnet run --project evals/IcmChatBuddy.Evals -- answers [label]     full answers over HTTP (~10 min on CPU)
// Starts the AppHost (Docker), waits until every incident is indexed, and writes evals/results/<mode>-<label>.{json,md}.

using IcmChatApi.Incidents;
using IcmChatBuddy.Evals;

if (args.Length == 0 || args[0] is not ("retrieval" or "answers"))
{
    Console.Error.WriteLine("Usage: IcmChatBuddy.Evals <retrieval|answers> [label]");
    return 1;
}

var mode = args[0];
var label = args.Length > 1 ? args[1] : "local";
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(45));
var ct = cts.Token;

var questions = GoldenSet.Load(Path.Combine(RepoPaths.EvalsDir, "golden.json"));
var catalog = new IncidentCatalog(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json"));
Console.WriteLine($"Golden set: {questions.Count} questions; catalog: {catalog.Count} incidents");

await using var system = await SystemUnderTest.StartAsync(catalog.Count, waitForApi: mode == "answers", ct);

if (mode == "retrieval")
{
    await RetrievalEval.RunAsync(system, questions, catalog, label, ct);
}
else
{
    await AnswerEval.RunAsync(system, questions, label, ct);
}

return 0;
