# Evaluations

`golden.json` is the evaluation set: questions with known correct answers, used to measure retrieval and answers.

| Category | Count | Correct behaviour |
|---|---|---|
| `answerable` | 25 (one per incident) | Cite the `expected` incident. `also` lists incidents that are related too and are not counted as wrong. |
| `near_miss` | 5 | SRE problems that no incident covers, not even partly: refuse ("Not enough data in ICM history"). |
| `off_topic` | 5 | Unrelated to operations: refuse. |

Rules for adding questions:
- Describe symptoms the way an on-call engineer would; do not copy an incident's title or wording
  (copied words make vector search look better than it is).
- A near miss must not be partly answered by any incident; if it is ambiguous whether it should be answered,
  it does not measure refusal and should be left out.
- `tests/IcmChatApi.Tests/Evals/GoldenSetTests.cs` checks the file against the incident catalog on every test run.

Two smaller sets measure specific features:

| File | Content | Used by |
|---|---|---|
| `golden-multiturn.json` | 8 two-turn conversations: 5 follow-ups without a subject, a change of topic, an off-topic and a near-miss follow-up | `multiturn` |
| `golden-multiproblem.json` | 6 reports with two unrelated problems; a complete answer cites both expected incidents | `investigate` |

## Running

Needs Docker. Each run starts the AppHost (Ollama, SQLite vector store, ingestion, API), waits until every incident
is indexed, and writes `results/<mode>-<label>.json` (full data) and `.md` (summary).

```
dotnet run --project evals/IcmChatBuddy.Evals -- retrieval local   # retrieval only, no LLM: about 2 minutes
dotnet run --project evals/IcmChatBuddy.Evals -- answers local     # full answers over HTTP: about 10 minutes on CPU
dotnet run --project evals/IcmChatBuddy.Evals -- quality local     # LLM-judged quality of results/answers-local.json
dotnet run --project evals/IcmChatBuddy.Evals -- multiturn         # follow-up strategies, a fresh system each: about 15 minutes
dotnet run --project evals/IcmChatBuddy.Evals -- investigate       # pipeline vs investigation workflow: about 30 minutes
```

### Multi-turn (`multiturn`)

Runs every conversation once per follow-up retrieval strategy (`Retrieval:FollowUp`: CurrentOnly, Combined, Merge),
each on a fresh system, and scores the second turn: it must cite the expected incident, or refuse when none is
expected. Result: `results/multiturn-local.md`.

### Investigation (`investigate`)

1. Each two-problem report through `/api/chat` and `/api/chat/investigate`, 3 rounds with the response cache emptied
   before each round: CPU inference varies between runs even at temperature 0, so one run per question would mislead.
   Scores: both expected incidents cited, at least one cited, refusals, wrong citations, how often the workflow split
   the report, latency.
2. The standard golden set through the workflow once, compared with the pipeline's answers eval
   (`results/answers-m3.json`), to see what the workflow costs on single-problem questions.

Result: `results/investigate-local.md`.

### Retrieval

Each question goes through the production `IncidentRetriever` with no threshold, so every threshold candidate is
evaluated offline from the same scores.

| Metric | Meaning |
|---|---|
| Hit@k | Share of answerable questions whose expected incident is in the top k |
| MRR | Mean of 1/rank of the expected incident (0 if not retrieved) |
| Threshold sweep | Per threshold: answerable questions still answered, and near-miss/off-topic questions refused |

The recommended threshold is the best balanced accuracy, taking the middle of tied values so it is not on the edge
of the good range. Results are measurements to read, not pass/fail tests: check the margins in the per-question table.

### Answers

Each question goes through `POST /api/chat`, one at a time. One unmeasured warm-up request loads the model first,
and the Redis response cache is flushed before measuring (a cache hit would report fake latency).

| Metric | Meaning |
|---|---|
| Answered correctly | Answered and cited the expected incident |
| Citation precision | Share of citations that are the expected incident or listed as related (`also`) |
| Correct refusals | Near-miss/off-topic questions answered with "Not enough data in ICM history" |
| Errors | Non-200 responses; 502 = the model returned an invalid answer twice |
| Latency p50/p95 | Nearest-rank, all requests and answered-only (refusals skip the LLM and would hide its cost) |

### Quality

Scores the answers saved by the answer eval (not regenerated) with `Microsoft.Extensions.AI.Evaluation.Quality`,
1 to 5 per metric. Refusals are not scored.

| Metric | Judged against |
|---|---|
| Groundedness | Full text of the incidents the answer cites: is every claim supported? |
| Relevance | The question: does the answer address it? |
| Completeness | The expected incident's root cause and mitigation: is anything important missing? |

The judge is the local llama3.2 (3B), so scores are directional: a small judge is noisy and can fail to produce a
parseable score (reported as "unscored"). Use a stronger judge (e.g. the Azure chat deployment) before trusting
small differences. Judge responses are cached in `results/aieval-store/` (not committed); render the HTML report with
`dotnet tool install --global Microsoft.Extensions.AI.Evaluation.Console --version 10.10.0` and
`dotnet aieval report -p evals/results/aieval-store -o evals/results/quality-report.html`.

### Before / after (baseline)

Compares the current answers (`results/answers-local.json`) with the pre-M1 version at git tag `pre-m1-baseline`,
which answers in free text. Run the baseline from its own worktree, then point the tool at it:

```
git worktree add --detach ../icm-baseline pre-m1-baseline
dotnet run --project ../icm-baseline/IcmChatBuddy.AppHost          # serves the API at https://localhost:7217
dotnet run --project evals/IcmChatBuddy.Evals -- baseline https://localhost:7217
dotnet run --project evals/IcmChatBuddy.Evals -- baseline rescore   # re-score saved responses after changing rules
git worktree remove ../icm-baseline
```

Free text is scored leniently (`TextCitations`): an incident counts as cited if its ID, title or title slug appears
anywhere. Refusal = the baseline prompt's own sentence "Not enough data in ICM history". Invented IDs = ID-shaped
references to incidents that do not exist (`#1234`, `INC-42`, `incident 7890`, hex IDs).
