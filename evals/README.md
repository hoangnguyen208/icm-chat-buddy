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

```
dotnet run --project evals/IcmChatBuddy.Evals -- local
```

Needs Docker; starts the AppHost (Ollama, SQLite vector store, ingestion), waits until every incident is indexed,
and runs each question through the production `IncidentRetriever` with no threshold, so every threshold candidate
is evaluated offline from the same scores. Writes `results/retrieval-<label>.json` and `.md` (about 2 minutes once
images and models are cached).

| Metric | Meaning |
|---|---|
| Hit@k | Share of answerable questions whose expected incident is in the top k |
| MRR | Mean of 1/rank of the expected incident (0 if not retrieved) |
| Threshold sweep | Per threshold: answerable questions still answered, and near-miss/off-topic questions refused |

The recommended threshold is the best balanced accuracy, taking the middle of tied values so it is not on the edge
of the good range. Results are measurements to read, not pass/fail tests: check the margins in the per-question table.
