# Before / after M1: `baseline` vs current

Same 35 golden questions, same local models (llama3.2, all-minilm), one request at a time after one unmeasured warm-up.
Before = git tag `pre-m1-baseline` (tool-calling agent, free-text answer). After = current (`answers-local.json`).
The baseline is scored leniently: an incident counts as cited if its ID or exact title appears anywhere in the text.

| Metric | Before | After |
|---|---|---|
| Answered and cited the expected incident | 17/25 | 24/25 |
| Answerable but refused | 0/25 | 1/25 |
| Near-miss/off-topic correctly refused | 5/10 | 10/10 |
| Responses containing invented incident IDs | 6/35 | 0/35 |
| Citation precision (answerable) | 38 % (18/47) | 96 % (24/25) |
| Errors | 0 | 0 |
| Latency p50 / p95, all requests | 24.2 s / 31.6 s | 6.5 s / 12.5 s |
| Latency p50 / p95, answered | 24.9 s / 31.6 s | 7.4 s / 12.5 s |

Per-question responses of the baseline, with mentioned and invented IDs: `answers-baseline.json`.
