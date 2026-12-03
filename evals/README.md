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
