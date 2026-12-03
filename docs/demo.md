# Demo script (about 2 minutes)

A walkthrough to record or present live. Each step shows one claim from the README and has a number behind it.

## Before recording

1. `dotnet run --project IcmChatBuddy.AppHost`, open the dashboard, wait until `ingestionService` logs
   "Ingestion finished: 25 succeeded".
2. Ask one throwaway question in the UI: the first model call loads llama3.2 into memory (cold start).
3. Do not ask the demo questions in advance: answers are cached in Redis, so a rehearsed question returns in
   ~0.1 s (show that on purpose in step 4 instead).
4. Answers on CPU take 6–15 s (two-problem investigations ~25 s); cut the waits when editing.
5. CPU inference varies between runs even at temperature 0: occasionally a clear question is refused because the
   model cited nothing. If that happens live, say so: the validator refused rather than answering without a source.

## Script

| Time | Show | Say |
|---|---|---|
| 0:00 | README results table | "An incident assistant over past ICM tickets. The point is not the chat: it is that every answer is grounded and every design choice was measured." |
| 0:15 | Aspire dashboard, Resources | "Aspire runs everything: Ollama, Redis, the vector store, the ingestion worker, the API and the UI. Locally on CPU, or on Azure with one switch." |
| 0:25 | UI, click the first example | "Retrieval runs in code first. The matching incidents appear in about a tenth of a second, before the model has written anything." ![](images/evidence-first.png) |
| 0:40 | The answer | "Diagnosis, actions from the past incident, and a citation. Citations are checked in code against what was retrieved: in the baseline, the model invented incident IDs in 6 of 35 answers; now 0." |
| 0:55 | Type "What did they do to fix it?" | "Follow-ups have no subject, so the API searches with the conversation's previous question too. That took follow-ups from 3 of 8 to 7 of 8." ![](images/chat-follow-up.png) |
| 1:05 | New conversation, ask "What is the capital of Australia?" | "Nothing relevant is retrieved, so it refuses without calling the model at all. The baseline answered 5 of 10 questions like this; now it refuses all 10." ![](images/refusal.png) |
| 1:15 | Ask the first question again | "Same question again: Redis response cache, a fraction of a second." |
| 1:20 | Tick "Several problems", ask: *After yesterday's release, checkout in the orders service takes many seconds per request, and separately some users get their notification emails hours late.* | "Two unrelated problems. The normal pipeline cited both incidents in only 9 of 18 runs; this Agent Framework workflow splits the report, answers each problem and combines them: 18 of 18. It is opt-in, because on single-problem questions the small model over-splits and does worse." ![](images/investigation.png) |
| 1:40 | Dashboard, Traces: open the investigate request | "One span per workflow step: split, answer each problem, combine; and the model calls with their token counts." |
| 1:50 | Dashboard, Metrics: `icm.chat.answers` by outcome | "Answer outcomes, cache hits and token usage are metrics, so refusals and model failures are visible in production, not just in the eval." |
| 2:00 | `evals/results/` | "All of these numbers come from the eval tool in the repo, including the ones that argued against my own ideas." |

## Questions to expect

- **Why not let the model call search as a tool?** Measured: the baseline did that and invented IDs (6/35) and
  answered questions it should have refused (5/10). Retrieval in code makes refusal a code decision.
- **Why is the agent workflow not the default?** It wins on multi-problem reports (18/18 vs 9/18) but loses on
  single-problem ones (21/25 vs 25/25) with a 3B model that splits 60% of them. Routing needs a better splitter.
- **What would you do next?** The Azure run: re-calibrate the threshold for the new embedding model, judge answer
  quality with a capable model, and re-measure the workflow and automatic routing there.
