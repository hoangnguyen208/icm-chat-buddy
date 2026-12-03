using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.Testing;

namespace IcmChatBuddy.Evals;

/// <summary>
/// Two-turn conversations (evals/golden-multiturn.json) through the real API, once per follow-up retrieval strategy,
/// each on a fresh system (empty cache and conversation store). Scores the second turn: the follow-up.
/// </summary>
public static class MultiTurnEval
{
    private static readonly string[] Strategies = ["CurrentOnly", "Combined", "Merge"];

    private sealed record Turn(string Question, string[] Expected);
    private sealed record Conversation(string Id, string? Category, Turn[] Turns);
    private sealed record TurnResult(string ConversationId, string? Category, bool ShouldAnswer, bool Answered, string[] Cited, string[] Expected)
    {
        public bool Correct => ShouldAnswer ? Answered && Cited.Intersect(Expected).Any() : !Answered;
        public int Wrong => Answered ? Cited.Except(Expected).Count() : 0;
    }

    public static async Task RunAsync(int expectedDocuments, CancellationToken ct)
    {
        var conversations = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepoPaths.EvalsDir, "golden-multiturn.json"), ct))
            .RootElement.GetProperty("conversations").Deserialize<Conversation[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var byStrategy = new Dictionary<string, List<TurnResult>>();
        foreach (var strategy in Strategies)
        {
            Console.WriteLine($"== Strategy {strategy}");
            await using var system = await SystemUnderTest.StartAsync(expectedDocuments, waitForApi: true, ct,
                new Dictionary<string, string> { ["Retrieval__FollowUp"] = strategy });
            using var http = system.App.CreateHttpClient("IcmChatApi", "https");
            http.Timeout = TimeSpan.FromMinutes(5);

            var results = new List<TurnResult>();
            foreach (var c in conversations)
            {
                string? conversationId = null;
                JsonElement answer = default;
                foreach (var turn in c.Turns)
                {
                    using var response = await http.PostAsJsonAsync("/api/chat", new { query = turn.Question, conversationId }, ct);
                    response.EnsureSuccessStatusCode();
                    answer = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                    conversationId = answer.GetProperty("conversationId").GetString();
                }

                var last = c.Turns[^1];
                var cited = answer.GetProperty("citations").EnumerateArray().Select(x => x.GetProperty("incidentId").GetString()!).ToArray();
                var result = new TurnResult(c.Id, c.Category, last.Expected.Length > 0, answer.GetProperty("answered").GetBoolean(), cited, last.Expected);
                results.Add(result);
                Console.WriteLine($"{c.Id}: answered={result.Answered} cited=[{string.Join(", ", cited)}] correct={result.Correct}");
            }

            byStrategy[strategy] = results;
        }

        var report = new
        {
            date = Reports.Today,
            strategies = byStrategy.Select(kv => new
            {
                strategy = kv.Key,
                correct = kv.Value.Count(r => r.Correct),
                total = kv.Value.Count,
                wrongCitations = kv.Value.Sum(r => r.Wrong),
                followUps = kv.Value.Select(r => new { r.ConversationId, r.Category, r.Answered, r.Cited, r.Expected, r.Correct }),
            }),
        };

        await Reports.WriteAsync("multiturn-local", report, Markdown(conversations, byStrategy), ct);
    }

    private static string Markdown(Conversation[] conversations, Dictionary<string, List<TurnResult>> byStrategy)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# Multi-turn eval: follow-up retrieval strategies");
        sb.AppendLine();
        sb.AppendLine(inv, $"{conversations.Length} two-turn conversations (`golden-multiturn.json`); the second turn is scored. Correct = cites the expected incident, or refuses when none is expected. Each strategy ran on a fresh system.");
        sb.AppendLine();
        sb.AppendLine("| Strategy | Follow-ups correct | Wrong citations |");
        sb.AppendLine("|---|---|---|");
        foreach (var (strategy, results) in byStrategy)
        {
            sb.AppendLine(inv, $"| {strategy} | {results.Count(r => r.Correct)}/{results.Count} | {results.Sum(r => r.Wrong)} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Per conversation (second turn)");
        sb.AppendLine();
        sb.AppendLine("| Id | Kind | Expected | " + string.Join(" | ", byStrategy.Keys) + " |");
        sb.AppendLine("|---|---|---|" + string.Concat(byStrategy.Keys.Select(_ => "---|")));
        for (var i = 0; i < conversations.Length; i++)
        {
            var c = conversations[i];
            var expected = c.Turns[^1].Expected.Length > 0 ? string.Join(", ", c.Turns[^1].Expected) : "(refuse)";
            var cells = byStrategy.Values.Select(results =>
            {
                var r = results[i];
                var what = r.Answered ? (r.Cited.Length > 0 ? string.Join(", ", r.Cited) : "answered, no citation") : "refused";
                return (r.Correct ? "✅ " : "❌ ") + what;
            });
            sb.AppendLine("| " + c.Id + " | " + (c.Category ?? "follow_up") + " | " + expected + " | " + string.Join(" | ", cells) + " |");
        }

        return sb.ToString();
    }
}
