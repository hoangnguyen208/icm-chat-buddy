using System.Diagnostics;
using System.Runtime.ExceptionServices;
using IcmChatApi.Answering;
using IcmChatApi.Conversations;
using IcmChatApi.Models;
using IcmChatApi.Retrieval;
using IcmChatApi.Telemetry;
using Microsoft.Agents.AI.Workflows;

namespace IcmChatApi.Investigation;

/// <summary>A validated answer plus the problems it was split into (shown to the user).</summary>
public sealed record InvestigationResult(ValidatedAnswer Answer, IReadOnlyList<string> Searches);

/// <summary>
/// Investigation for reports with several problems, as an Agent Framework workflow:
/// split (LLM, typed output) -> answer each problem (search + the same validated answer step as POST /api/chat)
/// -> combine (code). Measured motivation: on a two-problem report the pipeline already RETRIEVED both incidents,
/// but one answer call cited only one of them; one answer per problem targets that.
/// </summary>
public sealed class IncidentInvestigator(
    SymptomSplitter splitter, IcmAssistant assistant, IIncidentRetriever retriever, ChatMetrics metrics,
    RetrievalOptions options, ILogger<IncidentInvestigator> logger)
{
    public static readonly ActivitySource ActivitySource = new("IcmChatBuddy.Investigation");

    private sealed record Plan(string Question, IReadOnlyList<string> Problems);
    private sealed record ProblemAnswer(string Problem, ValidatedAnswer Answer, IReadOnlyList<string> RetrievedIds);
    private sealed record Findings(Plan Plan, IReadOnlyList<ProblemAnswer> Answers);

    public async Task<InvestigationResult> InvestigateAsync(string question, IReadOnlyList<ConversationTurn> history, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        // Built per request: the executors close over this request's history; building is cheap (no I/O).
        var split = new Func<string, IWorkflowContext, CancellationToken, ValueTask<Plan>>(async (q, _, token) =>
            new Plan(q, await splitter.SplitAsync(q, history.Count > 0 ? history[^1].Question : null, token)))
            .BindAsExecutor("split");
        var answerEach = new Func<Plan, IWorkflowContext, CancellationToken, ValueTask<Findings>>(async (plan, _, token) =>
            new Findings(plan, await AnswerEachAsync(plan, history, token)))
            .BindAsExecutor("answer-each-problem");
        var combine = new Func<Findings, IWorkflowContext, CancellationToken, ValueTask<InvestigationResult>>((findings, _, _) =>
            ValueTask.FromResult(Combine(findings)))
            .BindAsExecutor("combine");

        var workflow = new WorkflowBuilder(split)
            .AddEdge(split, answerEach)
            .AddEdge(answerEach, combine)
            .WithOutputFrom(combine)
            .WithOpenTelemetry(activitySource: ActivitySource)
            .Build();

        await using var run = await InProcessExecution.RunAsync(workflow, question, cancellationToken: ct);
        InvestigationResult? result = null;
        foreach (var e in run.NewEvents)
        {
            switch (e)
            {
                // Rethrow the original exception (ModelBusyException, AnswerFormatException, ...) so the endpoint
                // maps it exactly like POST /api/chat does.
                case ExecutorFailedEvent { Data: Exception ex }:
                    ExceptionDispatchInfo.Throw(ex);
                    break;
                case WorkflowErrorEvent { Exception: { } ex }:
                    ExceptionDispatchInfo.Throw(ex);
                    break;
                case WorkflowOutputEvent { Data: InvestigationResult output }:
                    result = output;
                    break;
            }
        }

        ct.ThrowIfCancellationRequested();
        return result ?? throw new InvalidOperationException("The investigation workflow produced no answer.");
    }

    private async Task<IReadOnlyList<ProblemAnswer>> AnswerEachAsync(Plan plan, IReadOnlyList<ConversationTurn> history, CancellationToken ct)
    {
        if (plan.Problems.Count <= 1)
        {
            // One problem (or an unusable split): exactly POST /api/chat's path, outcome metrics included.
            return [new ProblemAnswer(plan.Question, await assistant.AskAsync(plan.Question, ct, history: history), [])];
        }

        // Per problem: the full question's results merged with the problem's own search, so a poorly phrased
        // problem (small models return fragments like "slow") never loses evidence the pipeline would have found;
        // the focus comes from the per-problem answer. Model calls queue behind the model concurrency limit.
        var whole = await retriever.SearchAsync(plan.Question, ct);
        return await Task.WhenAll(plan.Problems.Select(async problem =>
        {
            var evidence = IcmAssistant.Merge(whole, await retriever.SearchAsync(problem, ct), options.MaxIncidents);
            var focused = $"{plan.Question}\n\nFocus only on this problem: {problem}";
            var answer = await assistant.AnswerFromEvidenceAsync(focused, evidence, history, ct, recordOutcome: false);
            return new ProblemAnswer(problem, answer, evidence.Select(e => e.IncidentId).ToList());
        }));
    }

    private InvestigationResult Combine(Findings findings)
    {
        var parts = findings.Answers;
        if (parts.Count == 1)
        {
            return new InvestigationResult(parts[0].Answer, [findings.Plan.Question]);
        }

        var problems = parts.Select(p => p.Problem).ToList();
        var answered = parts.Where(p => p.Answer.Answered).ToList();
        metrics.RecordRetrievedIncidents(parts.SelectMany(p => p.RetrievedIds).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        logger.LogInformation("Investigation: {ProblemCount} problems ({Problems}), {AnsweredCount} answered, retrieved per problem: {Retrieved}",
            parts.Count, problems, answered.Count, parts.Select(p => p.RetrievedIds.Count));

        if (answered.Count == 0)
        {
            metrics.RecordAnswer(parts.All(p => p.RetrievedIds.Count == 0) ? AnswerOutcome.RefusedNothingRetrieved : AnswerOutcome.RefusedNoValidCitation);
            return new InvestigationResult(AnswerValidator.Refusal(parts.SelectMany(p => p.Answer.DroppedCitationIds).ToList()), problems);
        }

        metrics.RecordAnswer(AnswerOutcome.Answered);
        var combined = new ValidatedAnswer(
            Answered: true,
            // One section per problem; a problem without evidence says so instead of being silently dropped.
            Diagnosis: string.Join("\n\n", parts.Select(p => $"{p.Problem}: {p.Answer.Diagnosis}")),
            RecommendedActions: answered.SelectMany(p => p.Answer.RecommendedActions).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Citations: answered.SelectMany(p => p.Answer.Citations)
                .GroupBy(c => c.IncidentId, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(c => c.Relevance ?? double.MinValue)!)
                .ToList(),
            // Conservative: the answer is only as confident as its weakest answered part.
            Confidence: answered.Min(p => p.Answer.Confidence),
            DroppedCitationIds: parts.SelectMany(p => p.Answer.DroppedCitationIds).Distinct().ToList());
        return new InvestigationResult(combined, problems);
    }
}
