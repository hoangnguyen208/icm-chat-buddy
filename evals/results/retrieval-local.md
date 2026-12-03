# Retrieval eval: local

Embedding model `all-minilm`; 25 answerable and 10 near-miss/off-topic questions.

| Metric | Value |
|---|---|
| Hit@1 | 100 % (25/25) |
| Hit@3 | 100 % (25/25) |
| Hit@5 | 100 % (25/25) |
| MRR | 1.000 |

## Threshold sweep

Current threshold 0.425; recommended (best balanced accuracy, middle of ties) **0.425**.

| Threshold | Answerable kept | Answerable refused | Negatives refused | Balanced accuracy |
|---|---|---|---|---|
| 0.300 | 25/25 | 0/25 | 4/10 | 70 % |
| 0.325 | 25/25 | 0/25 | 4/10 | 70 % |
| 0.350 | 25/25 | 0/25 | 7/10 | 85 % |
| 0.375 | 25/25 | 0/25 | 10/10 | 100 % |
| 0.400 | 25/25 | 0/25 | 10/10 | 100 % |
| 0.425 | 25/25 | 0/25 | 10/10 | 100 % |
| 0.450 | 25/25 | 0/25 | 10/10 | 100 % |
| 0.475 | 23/25 | 2/25 | 10/10 | 96 % |
| 0.500 | 23/25 | 2/25 | 10/10 | 96 % |
| 0.525 | 21/25 | 4/25 | 10/10 | 92 % |
| 0.550 | 20/25 | 5/25 | 10/10 | 90 % |
| 0.575 | 18/25 | 7/25 | 10/10 | 86 % |
| 0.600 | 17/25 | 8/25 | 10/10 | 84 % |

## Per question

| Id | Expected | Rank | Expected relevance | Top 3 |
|---|---|---|---|---|
| a01 | incident-01 | 1 | 0.60 | incident-01 0.60, incident-15 0.38, incident-09 0.38 |
| a02 | incident-02 | 1 | 0.71 | incident-02 0.71, incident-22 0.26, incident-20 0.25 |
| a03 | incident-03 | 1 | 0.60 | incident-03 0.60, incident-05 0.40, incident-16 0.40 |
| a04 | incident-04 | 1 | 0.65 | incident-04 0.65, incident-23 0.40, incident-12 0.31 |
| a05 | incident-05 | 1 | 0.68 | incident-05 0.68, incident-01 0.40, incident-10 0.34 |
| a06 | incident-06 | 1 | 0.45 | incident-06 0.45, incident-19 0.34, incident-25 0.29 |
| a07 | incident-07 | 1 | 0.63 | incident-07 0.63, incident-11 0.44, incident-20 0.40 |
| a08 | incident-08 | 1 | 0.74 | incident-08 0.74, incident-07 0.30, incident-11 0.30 |
| a09 | incident-09 | 1 | 0.60 | incident-09 0.60, incident-01 0.42, incident-03 0.38 |
| a10 | incident-10 | 1 | 0.65 | incident-10 0.65, incident-08 0.37, incident-20 0.37 |
| a11 | incident-11 | 1 | 0.70 | incident-11 0.70, incident-06 0.38, incident-24 0.35 |
| a12 | incident-12 | 1 | 0.57 | incident-12 0.57, incident-03 0.52, incident-25 0.50 |
| a13 | incident-13 | 1 | 0.62 | incident-13 0.62, incident-06 0.52, incident-20 0.42 |
| a14 | incident-14 | 1 | 0.70 | incident-14 0.70, incident-23 0.46, incident-04 0.43 |
| a15 | incident-15 | 1 | 0.72 | incident-15 0.72, incident-22 0.36, incident-20 0.32 |
| a16 | incident-16 | 1 | 0.60 | incident-16 0.60, incident-08 0.48, incident-17 0.39 |
| a17 | incident-17 | 1 | 0.52 | incident-17 0.52, incident-02 0.30, incident-16 0.30 |
| a18 | incident-18 | 1 | 0.61 | incident-18 0.61, incident-20 0.46, incident-10 0.37 |
| a19 | incident-19 | 1 | 0.47 | incident-19 0.47, incident-03 0.33, incident-01 0.30 |
| a20 | incident-20 | 1 | 0.56 | incident-20 0.56, incident-07 0.44, incident-22 0.39 |
| a21 | incident-21 | 1 | 0.66 | incident-21 0.66, incident-12 0.47, incident-11 0.39 |
| a22 | incident-22 | 1 | 0.68 | incident-22 0.68, incident-15 0.43, incident-02 0.41 |
| a23 | incident-23 | 1 | 0.66 | incident-23 0.66, incident-04 0.46, incident-14 0.43 |
| a24 | incident-24 | 1 | 0.50 | incident-24 0.50, incident-06 0.40, incident-11 0.22 |
| a25 | incident-25 | 1 | 0.53 | incident-25 0.53, incident-12 0.40, incident-01 0.38 |
| n01 | (refuse) | - | - | incident-10 0.33, incident-20 0.30, incident-12 0.26 |
| n02 | (refuse) | - | - | incident-03 0.35, incident-16 0.31, incident-05 0.31 |
| n03 | (refuse) | - | - | incident-20 0.37, incident-06 0.28, incident-07 0.25 |
| n04 | (refuse) | - | - | incident-19 0.37, incident-07 0.31, incident-16 0.30 |
| n05 | (refuse) | - | - | incident-05 0.34, incident-16 0.34, incident-14 0.34 |
| o01 | (refuse) | - | - | incident-21 0.37, incident-10 0.21, incident-12 0.20 |
| o02 | (refuse) | - | - | incident-04 0.22, incident-23 0.17, incident-12 0.17 |
| o03 | (refuse) | - | - | incident-15 0.10, incident-25 0.07, incident-19 0.06 |
| o04 | (refuse) | - | - | incident-02 0.19, incident-23 0.15, incident-18 0.12 |
| o05 | (refuse) | - | - | incident-21 0.09, incident-16 0.08, incident-25 0.07 |
