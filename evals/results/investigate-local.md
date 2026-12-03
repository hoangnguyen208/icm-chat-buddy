# Investigation eval: pipeline vs workflow

## Two-problem reports (6 reports x 3 rounds, empty cache per round)

| Endpoint | Cited both incidents | Cited at least one | Refused | Errors | Wrong citations | Split into 2+ problems | Latency p50 / p95 |
|---|---|---|---|---|---|---|---|
| pipeline | 9/18 | 16/18 | 0 | 0 | 6 | n/a | 12.4 s / 25.9 s |
| workflow | 18/18 | 18/18 | 0 | 0 | 3 | 18/18 | 25.0 s / 30.2 s |

| Report | Expected | pipeline r1 | pipeline r2 | pipeline r3 | workflow r1 | workflow r2 | workflow r3 |
|---|---|---|---|---|---|---|---|
| p01 | 01, 04 | ✅ 01, 04 | ✅ 01, 04 | ✅ 01, 04 | ✅ 01, 04 | ✅ 01, 04 | ✅ 01, 04 |
| p02 | 02, 22 | ✅ 22, 02 | ✅ 22, 02 | ✅ 22, 02 | ✅ 02, 22 | ✅ 02, 22 | ✅ 02, 22 |
| p03 | 05, 25 | ½ 05 | ½ 05 | ½ 05 | ✅ 05, 01, 25 | ✅ 05, 01, 25 | ✅ 05, 01, 25 |
| p04 | 07, 15 | ✅ 15, 07, 22 | ✅ 15, 07, 22 | ✅ 15, 07, 22 | ✅ 07, 15 | ✅ 07, 15 | ✅ 07, 15 |
| p05 | 14, 23 | ½ 23 | ½ 23 | ½ 23 | ✅ 14, 23 | ✅ 14, 23 | ✅ 14, 23 |
| p06 | 09, 18 | ½ 09, 01 | ❌ 01 | ❌ 01 | ✅ 09, 18 | ✅ 09, 18 | ✅ 09, 18 |

✅ both expected incidents cited, ½ one of them, numbers are incident numbers.

## Regression check: standard golden set (one problem per question)

| Metric | Pipeline (answers-m3) | Workflow |
|---|---|---|
| Answered and cited the expected incident | 25/25 | 21/25 |
| Answerable but refused | 0/25 | 1/25 |
| Near-miss/off-topic correctly refused | 10/10 | 10/10 |
| Citation precision | 96 % | 95 % |
| Errors | 0 | 3 |
| Latency p50 / p95 | 6.5 s / 10.2 s | 10.3 s / 29.0 s |
| Questions the workflow split into 2+ problems | - | 21/35 |
