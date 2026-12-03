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

## Running

Needs Docker. Each run starts the AppHost (Ollama, SQLite vector store, ingestion, API), waits until every incident
is indexed, and writes `results/<mode>-<label>.json` (full data) and `.md` (summary).

```
dotnet run --project evals/IcmChatBuddy.Evals -- retrieval local   # retrieval only, no LLM: about 2 minutes
dotnet run --project evals/IcmChatBuddy.Evals -- answers local     # full answers over HTTP: about 10 minutes on CPU
```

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
