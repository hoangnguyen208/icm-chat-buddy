// Evaluations over the golden set (evals/golden.json), against the real local system.
//   dotnet run --project evals/IcmChatBuddy.Evals -- retrieval [label]   retrieval only, no LLM (~2 min)
//   dotnet run --project evals/IcmChatBuddy.Evals -- answers [label]     full answers over HTTP (~10 min on CPU)
//   dotnet run --project evals/IcmChatBuddy.Evals -- quality [label]     LLM-judged quality of answers-<label>.json
//   dotnet run --project evals/IcmChatBuddy.Evals -- multiturn              follow-up retrieval strategies compared (golden-multiturn.json)
//   dotnet run --project evals/IcmChatBuddy.Evals -- investigate            pipeline vs investigation workflow (golden-multiproblem.json + golden.json)
//   dotnet run --project evals/IcmChatBuddy.Evals -- baseline <url|rescore> [label]  running pre-M1 API (or its saved responses) vs answers-local.json
// Starts the AppHost (Docker), waits until every incident is indexed, and writes evals/results/<mode>-<label>.{json,md}.

using IcmChatApi.Incidents;
using IcmChatBuddy.Evals;

if (args.Length == 0 || args[0] is not ("retrieval" or "answers" or "quality" or "baseline" or "multiturn" or "investigate"))
{
    Console.Error.WriteLine("Usage: IcmChatBuddy.Evals <retrieval|answers|quality> [label] | baseline <url|rescore> [label] | multiturn | investigate");
    return 1;
}

var mode = args[0];
var label = args.Length > 1 && mode != "baseline" ? args[1] : "local";
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(90));
var ct = cts.Token;

var questions = GoldenSet.Load(Path.Combine(RepoPaths.EvalsDir, "golden.json"));
var catalog = new IncidentCatalog(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json"));
Console.WriteLine($"Golden set: {questions.Count} questions; catalog: {catalog.Count} incidents");

if (mode == "baseline")
{
    // The baseline runs from its own worktree; this tool only sends it requests.
    // "rescore" instead of a URL scores the saved responses again (scoring rules changed; no need to re-ask).
    var apiBase = args.Length > 1 && args[1] != "rescore" ? new Uri(args[1]) : null;
    await BaselineEval.RunAsync(apiBase, questions, args.Length > 2 ? args[2] : "baseline", ct);
    return 0;
}

if (mode == "multiturn")
{
    // Starts its own system per strategy.
    await MultiTurnEval.RunAsync(catalog.Count, ct);
    return 0;
}

await using var system = await SystemUnderTest.StartAsync(catalog.Count, waitForApi: mode is "answers" or "investigate", ct);

if (mode == "investigate")
{
    await InvestigationEval.RunAsync(system, questions, ct);
    return 0;
}

if (mode == "retrieval")
{
    await RetrievalEval.RunAsync(system, questions, catalog, label, ct);
}
else if (mode == "answers")
{
    await AnswerEval.RunAsync(system, questions, label, ct);
}
else
{
    await QualityEval.RunAsync(system, label, ct);
}

return 0;
