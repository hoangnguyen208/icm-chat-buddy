# Multi-turn eval: follow-up retrieval strategies

8 two-turn conversations (`golden-multiturn.json`); the second turn is scored. Correct = cites the expected incident, or refuses when none is expected. Each strategy ran on a fresh system.

| Strategy | Follow-ups correct | Wrong citations |
|---|---|---|
| CurrentOnly | 3/8 | 1 |
| Combined | 6/8 | 1 |
| Merge | 7/8 | 0 |

## Per conversation (second turn)

| Id | Kind | Expected | CurrentOnly | Combined | Merge |
|---|---|---|---|---|---|
| m01 | follow_up | incident-03 | ❌ incident-15 | ✅ incident-03 | ✅ incident-03 |
| m02 | follow_up | incident-04 | ❌ refused | ✅ incident-04 | ✅ incident-04 |
| m03 | follow_up | incident-15 | ❌ refused | ✅ incident-15 | ✅ incident-15 |
| m04 | follow_up | incident-09 | ❌ refused | ✅ incident-09 | ✅ incident-09 |
| m05 | follow_up | incident-13 | ✅ incident-13 | ❌ refused | ❌ refused |
| m06 | topic_switch | incident-22 | ❌ refused | ❌ incident-01 | ✅ incident-22 |
| m07 | off_topic_follow_up | (refuse) | ✅ refused | ✅ refused | ✅ refused |
| m08 | near_miss_follow_up | (refuse) | ✅ refused | ✅ refused | ✅ refused |
