# Answer eval: m3

25 answerable and 10 near-miss/off-topic questions through `POST /api/chat`, one at a time, empty response cache, after one unmeasured warm-up request.

| Metric | Value |
|---|---|
| Answered and cited the expected incident | 25/25 |
| Answered without citing the expected incident | 0/25 |
| Answerable but refused | 0/25 |
| Near-miss/off-topic correctly refused | 10/10 |
| Citation precision (answerable) | 96 % (25/26) |
| Errors (of which 502 invalid model output) | 0 (0) |
| Latency p50 / p95, all requests | 6.5 s / 10.2 s |
| Latency p50 / p95, answered (LLM called) | 7.8 s / 10.2 s |
| Confidence | High 20, Medium 5, None 10 |

## Per question

| Id | Expected | Status | Latency | Answered | Cited | Confidence |
|---|---|---|---|---|---|---|
| a01 | incident-01 | 200 | 6.8 s | yes | incident-01 | High |
| a02 | incident-02 | 200 | 6.1 s | yes | incident-02 | High |
| a03 | incident-03 | 200 | 5.6 s | yes | incident-03 | High |
| a04 | incident-04 | 200 | 8.8 s | yes | incident-04 | High |
| a05 | incident-05 | 200 | 6.4 s | yes | incident-05 | High |
| a06 | incident-06 | 200 | 6.5 s | yes | incident-06 | Medium |
| a07 | incident-07 | 200 | 9.6 s | yes | incident-07 | High |
| a08 | incident-08 | 200 | 9.3 s | yes | incident-08 | High |
| a09 | incident-09 | 200 | 5.8 s | yes | incident-09 | High |
| a10 | incident-10 | 200 | 7.2 s | yes | incident-10 | High |
| a11 | incident-11 | 200 | 5.7 s | yes | incident-11 | High |
| a12 | incident-12 | 200 | 11.5 s | yes | incident-12 | High |
| a13 | incident-13 | 200 | 10.2 s | yes | incident-13 | High |
| a14 | incident-14 | 200 | 9.5 s | yes | incident-14 | High |
| a15 | incident-15 | 200 | 7.8 s | yes | incident-15 | High |
| a16 | incident-16 | 200 | 10.2 s | yes | incident-16 | High |
| a17 | incident-17 | 200 | 7.7 s | yes | incident-17 | Medium |
| a18 | incident-18 | 200 | 8.4 s | yes | incident-18 | High |
| a19 | incident-19 | 200 | 5.7 s | yes | incident-19 | Medium |
| a20 | incident-20 | 200 | 10.2 s | yes | incident-20, **incident-07** | High |
| a21 | incident-21 | 200 | 6.9 s | yes | incident-21 | High |
| a22 | incident-22 | 200 | 10.2 s | yes | incident-22 | High |
| a23 | incident-23 | 200 | 9.4 s | yes | incident-23 | High |
| a24 | incident-24 | 200 | 6.4 s | yes | incident-24 | Medium |
| a25 | incident-25 | 200 | 8.2 s | yes | incident-25 | Medium |
| n01 | (refuse) | 200 | 0.0 s | no |  | None |
| n02 | (refuse) | 200 | 0.0 s | no |  | None |
| n03 | (refuse) | 200 | 0.0 s | no |  | None |
| n04 | (refuse) | 200 | 0.0 s | no |  | None |
| n05 | (refuse) | 200 | 0.0 s | no |  | None |
| o01 | (refuse) | 200 | 0.0 s | no |  | None |
| o02 | (refuse) | 200 | 0.0 s | no |  | None |
| o03 | (refuse) | 200 | 0.0 s | no |  | None |
| o04 | (refuse) | 200 | 0.0 s | no |  | None |
| o05 | (refuse) | 200 | 0.0 s | no |  | None |

Bold citations are neither the expected incident nor listed as related (`also`) in the golden set.
