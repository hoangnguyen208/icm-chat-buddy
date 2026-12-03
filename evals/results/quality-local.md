# Answer quality: local

24 answered questions from `answers-local.json`, scored 1-5 by Microsoft.Extensions.AI.Evaluation.Quality.
**Judge: local llama3.2 (3B). A small judge: read these as directional, not authoritative.**

> **Judge unusable: only 14 % of judgments had a parseable score with an explanation. Do not quote these numbers; use a stronger judge.**

| Metric | Judged against | Mean | Scored 4-5 | Scored 1-2 | Unscored |
|---|---|---|---|---|---|
| Groundedness | full text of the cited incidents | 4.00 | 1/1 | 0/1 | 23 |
| Relevance | the question | - | 0/0 | 0/0 | 24 |
| Completeness | expected incident's root cause and mitigation | 3.33 | 4/9 | 1/9 | 15 |

## Per question

| Id | Groundedness | Relevance | Completeness |
|---|---|---|---|
| a01 | - | - | 3 |
| a02 | - | - | 3 |
| a03 | - | - | - |
| a04 | - | - | - |
| a05 | - | - | - |
| a06 | - | - | 2 |
| a07 | - | - | - |
| a08 | - | - | - |
| a09 | - | - | 4 |
| a11 | - | - | - |
| a12 | - | - | - |
| a13 | - | - | - |
| a14 | - | - | - |
| a15 | - | - | - |
| a16 | - | - | - |
| a17 | - | - | 3 |
| a18 | - | - | 4 |
| a19 | - | - | 4 |
| a20 | - | - | - |
| a21 | - | - | 4 |
| a22 | - | - | - |
| a23 | - | - | - |
| a24 | - | - | - |
| a25 | 4 | - | 3 |

Judge reasons per score: `quality-local.json`. HTML report: `dotnet aieval report -p evals/results/aieval-store -o evals/results/quality-report.html`.
