# ICM Chat Buddy

A RAG assistant that diagnoses IT incidents from a history of past incidents (ICM tickets). Describe what you see,
and it answers with a likely cause, the actions that worked before, and **citations that are checked in code**. When
no past incident matches, it says "Not enough data in ICM history" instead of guessing.

Built with .NET 10, [Aspire](https://learn.microsoft.com/en-us/dotnet/aspire/), Microsoft.Extensions.AI and
Microsoft Agent Framework. It runs fully locally (Ollama + SQLite) or on Azure (AI Foundry + AI Search).
Every design choice below was measured with an evaluation set in [`evals/`](evals/).

![Chat UI: evidence first, then a cited answer and a follow-up](docs/images/chat-follow-up.png)

---

## Results at a glance

Local models (llama3.2 3B, all-minilm) on CPU; 35-question golden set (25 answerable, 10 that must be refused).
Baseline = git tag `pre-m1-baseline`, the original version that let the model call the search as a tool.

| | Baseline | Now |
|---|---|---|
| Answered and cited the expected incident | 17/25 | **25/25** |
| Near-miss and off-topic questions correctly refused | 5/10 | **10/10** |
| Citation precision | 38 % | **96 %** |
| Responses with invented incident IDs | 6/35 | **0/35** |
| Latency p50 | 24.2 s | **6.5 s** |
| Two-problem reports: both incidents cited (investigation workflow) | – | **18/18** (pipeline: 9/18) |
| Follow-up questions answered from the right incident | – | **7/8** (no context: 3/8) |

Sources: `evals/results/answers-m3.md`, `answers-baseline.md`, `investigate-local.md`, `multiturn-local.md`.
Limits: a small, synthetic dataset; one model; LLM-judged answer quality is not reported yet (the local 3B judge was
unusable, see [Limitations](#limitations-and-next-steps)).

---

## Features

- **Grounded answers**: retrieval runs in code before the model is called; citations are validated against what was
  actually retrieved; no evidence means a refusal without any model call.
- **Chat UI** (Blazor): the matching incidents appear in ~0.1 s, the validated answer follows; follow-up questions
  keep the conversation; a "Several problems" option investigates each problem separately.
- **API**: JSON, server-sent events (staged, never unvalidated tokens), and an investigation workflow endpoint.
- **Production concerns**: per-client rate limiting and a model concurrency limit, output token caps, Redis response
  cache, conversation history in Redis, OpenTelemetry metrics and traces (token usage, answer outcomes, cache hits),
  RFC 7807 errors without internal details.
- **Two modes**: local (Ollama + SQLite) or Azure (AI Foundry + AI Search), one index schema for both.

---

## Architecture

```mermaid
flowchart LR
    browser([Browser]) --> web["IcmChatBuddy.Web<br/>Blazor Server"]
    web -- "SSE /api/chat/stream<br/>/api/chat/investigate" --> api["IcmChatApi"]
    api --> vs[("Vector store<br/>SQLite-vec | Azure AI Search")]
    api --> llm[["Chat model<br/>Ollama llama3.2 | Azure AI Foundry"]]
    api --> emb[["Embeddings<br/>all-minilm | text-embedding-3-small"]]
    api --> redis[("Redis<br/>response cache, conversations")]
    ingest["IngestionService"] --> emb
    ingest --> vs
    md["25 incident reports<br/>(Markdown)"] --> ingest
```

All services are orchestrated by the Aspire AppHost, which also wires service discovery and the dashboard
(logs, traces, metrics).

### One question, step by step (`POST /api/chat`)

```mermaid
flowchart TD
    q[Question] --> rl{"Per-client<br/>token bucket"}
    rl -- over limit --> r429[429 + Retry-After]
    rl --> ret["Retrieve in code: 15 chunks, grouped by incident,<br/>relevance >= 0.425, at most 5 incidents"]
    ret -- nothing relevant --> refuse["Refusal: 'Not enough data in ICM history'<br/>(no model call)"]
    ret --> llm["One typed model call: temperature 0, max 800 tokens<br/>Redis cache, then model concurrency limit"]
    llm --> val["Validate: keep only citations of retrieved incidents;<br/>none left = refusal"]
    val --> ans["Answer: diagnosis, actions, citations,<br/>confidence from retrieval relevance"]
```

Follow-up questions add the conversation history (Redis) and a second search; the investigation workflow
(`/api/chat/investigate`) runs this answer step once per problem. Both are described below.

---

## Design decisions and what was measured

Each decision has a number behind it; the details are in [Evaluation](#evaluation).

1. **Retrieve in code, not as a model tool call.** The baseline let llama3.2 decide when to search: it invented
   incident IDs in 6/35 responses and answered 5/10 questions it should have refused. Retrieving first lets code
   refuse before the model is involved; the relevance threshold (0.425) was calibrated on the score gap between
   answerable and unanswerable questions.
2. **Validate citations in code.** The model's output is untrusted: citations of incidents that were not retrieved
   are dropped and logged. One prompt rule ("always cite every incident you used") was measured separately: without
   it, llama3.2 left citations empty after correct diagnoses and 9/25 answerable questions were refused.
3. **Stream stages, not tokens.** Citations can only be checked on the full answer, so streaming raw tokens would
   show unvalidated content. The stream sends the retrieved evidence (~0.1 s), then the validated answer.
4. **Follow-ups search twice.** "What did they do to fix it?" has no subject. Searching the new question alone: 3/8;
   combined with the previous question: 6/8, but a change of topic was pulled back to the old one; both searches
   merged: 7/8 with no wrong citation.
5. **Limit the model, not just the endpoint.** A load test showed a chained rate limiter charged waiting requests
   twice (3 of a 5-request burst admitted). The per-client token bucket stays in the middleware; the concurrency
   limit wraps the model call, after the cache. It is 1 by default: 2 in parallel gave no extra throughput on CPU.
6. **An agent workflow only where it wins.** An autonomous tool-calling agent was tried first: llama3.2 never split a
   two-problem report into separate searches (4/4 runs). The measured gap was elsewhere: the pipeline *retrieved* both
   incidents but one answer call cited only one. A Microsoft Agent Framework workflow (split, answer each problem,
   combine) cites both in 18/18 vs 9/18, but is worse on single-problem questions (21/25 vs 25/25: llama3.2 splits
   60% of them). So it is an explicit option, not the default.
7. **Cap every model call.** The same eval caught a runaway generation: 4,226 tokens, ~5 minutes holding the only
   model slot. Answers are capped at 800 tokens (largest normal answer: 338).
8. **Not built: service filter and hybrid search.** Every incident has its own service, so a filter returns at most
   one incident; hybrid search exists only in Azure AI Search and can only be measured there.

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/): Aspire runs Ollama, Redis and DbGate as
  containers and pulls the models (`all-minilm`, `llama3.2`) on first start. The Ollama image and models are a few GB.
- Azure mode only: an Azure AI Foundry resource with deployments `gpt-5.2-chat` and `text-embedding-3-small`, and an
  Azure AI Search resource.

### Run

```bash
dotnet run --project IcmChatBuddy.AppHost
```

Open the Aspire dashboard link printed in the console, wait until `ingestionService` has indexed the incidents,
then open the **web** resource (locally `https://localhost:7221`). Click an example question, ask a follow-up
("What did they do to fix it?"), or tick **Several problems** for a report where more than one thing is broken.

### Call the API

Swagger UI is at `https://localhost:7217/swagger` in development.

```bash
curl -X POST https://localhost:7217/api/chat \
  -H "Content-Type: application/json" \
  -d '{ "query": "Right after we rotated our token signing certificate, nobody can log in. What should we check?" }'
```

```json
{
  "answered": true,
  "diagnosis": "The old certificate was temporarily restored, and the legacy validation service was migrated to use the shared key-discovery endpoint.",
  "recommendedActions": ["Temporarily restore the old certificate", "Migrate the legacy validation service to the shared key-discovery endpoint"],
  "citations": [{ "incidentId": "incident-02", "title": "Authentication Outage After Certificate Rotation", "reason": "...", "relevance": 0.72 }],
  "confidence": "High",
  "conversationId": "3f2a..."
}
```

### Tests

```bash
dotnet test tests/IcmChatApi.Tests                                   # unit tests, no Docker
RUN_INTEGRATION=1 dotnet test tests/IcmChatBuddy.IntegrationTests   # starts the whole system in Docker
```

A 2-minute demo script, with screenshots of each step, is in [`docs/demo.md`](docs/demo.md).

---

## Evaluation

How to run every evaluation: [`evals/README.md`](evals/README.md). Results are committed in `evals/results/`.

### Answers: baseline vs now

The golden set (`evals/golden.json`) has 25 answerable questions (one per incident, paraphrased symptoms) and 10
that must be refused (near-miss SRE problems no incident covers, and off-topic questions). Each question is asked
over HTTP with an empty response cache, after one unmeasured warm-up request.

| Metric | Baseline (`pre-m1-baseline`) | After M2 (correctness) | Now (after M3/M4) |
|---|---|---|---|
| Answered and cited the expected incident | 17/25 | 24/25 | 25/25 |
| Answerable but refused | 0/25 | 1/25 | 0/25 |
| Near-miss/off-topic correctly refused | 5/10 | 10/10 | 10/10 |
| Responses containing invented incident IDs | 6/35 | 0/35 | not re-scored |
| Citation precision (answerable) | 38 % (18/47) | 96 % (24/25) | 96 % (25/26) |
| Latency p50 / p95, all requests | 24.2 s / 31.6 s | 6.5 s / 12.5 s | 6.5 s / 10.2 s |

- **Retrieval:** the expected incident ranks first for 25/25 questions (Hit@1, MRR 1.0). The set is too easy to tell
  retrievers apart; its value is the score gap that calibrates the refusal threshold (`evals/results/retrieval-local.md`).
- **Noise:** 24/25 vs 25/25 is within run-to-run variation; CPU inference is not fully deterministic even at temperature 0.

### Follow-up questions

Three retrieval strategies on 8 two-turn conversations (`evals/golden-multiturn.json`: 5 follow-ups, a change of
topic, an off-topic and a near-miss follow-up), scoring the second turn (`-- multiturn`):

| Strategy (`Retrieval:FollowUp`) | Follow-ups correct | Wrong citations |
|---|---|---|
| CurrentOnly: the new question alone | 3/8 | 1 |
| Combined: previous + new question as one search | 6/8 | 1 (change of topic pulled back to the old one) |
| **Merge** (default): both searches, best score per incident | **7/8** | **0** |

A small set: the clear result is that follow-ups need context; Merge also handled the change of topic.

### Several problems in one report: pipeline vs investigation workflow

`POST /api/chat/investigate` runs an Agent Framework workflow: the model splits the report into problems (typed
output), each problem gets its own search and validated answer, and code combines them. Six two-problem reports
(`evals/golden-multiproblem.json`), 3 rounds with an empty cache each (`-- investigate`):

| | Pipeline (`/api/chat`) | Workflow (`/api/chat/investigate`) |
|---|---|---|
| Two-problem reports: cited **both** incidents | 9/18 | **18/18** |
| ... wrong citations | 6 | 3 |
| 35 standard questions: answered with the expected incident | **25/25** | 21/25 (3 errors, 1 refusal) |
| Standard questions wrongly split into several problems | – | 21/35 |
| Latency p50, two-problem reports | 12.4 s | 25.0 s |

The workflow wins when a report has several problems and loses as a default, so it is an explicit choice. Automatic
routing needs a model that splits reliably; it will be re-measured with the Azure model.

---

## Configuration

The AppHost sets `useAzure` from the environment: Development runs locally, any other environment uses Azure.

| | Local | Azure |
|---|---|---|
| Chat model | Ollama `llama3.2` | Azure AI Foundry `gpt-5.2-chat` |
| Embeddings | Ollama `all-minilm` (384 dims) | `text-embedding-3-small`, shortened to 384 dims |
| Vector store | SQLite with sqlite-vec | Azure AI Search |
| Cache and conversations | Redis | Redis |

Azure resources are referenced through Aspire parameters (user secrets): `existingAzureSearch`, `existingFoundry`,
`existingIcmBuddyChatRg`.

### API settings (`IcmChatApi` configuration)

| Section | Setting | Default | Meaning |
|---|---|---|---|
| `Retrieval` | `MinRelevance` | 0.425 | Below this cosine similarity an incident is not evidence; calibrated per embedding model |
| | `MaxIncidents` | 5 | Incidents given to the model |
| | `ChunkCandidates` | 15 | Chunks fetched before grouping by incident |
| | `FollowUp` | `Merge` | `CurrentOnly`, `Combined` or `Merge` (see Evaluation) |
| `RateLimiting` | `PerClientBurst` / `PerClientPerMinute` | 5 / 10 | Per-client token bucket on `/api/chat*` |
| | `MaxConcurrent` / `QueueLimit` | 1 / 4 | Model calls in flight / waiting; beyond that 429 |
| | `BusyRetryAfterSeconds` | 10 | `Retry-After` when the model queue is full |

### Embedding model and re-indexing

Both modes share one index schema: 384-dimensional vectors (`IcmChunk.EmbeddingDimensions`, mirrored in the
IngestionService `Worker`). **Changing the embedding model or the dimensions requires a full re-index**: delete the
`data-ice-chunks` collection (local: the SQLite `vector-store`; Azure: the index) and restart; the IngestionService
re-ingests every incident on start-up. Re-check `MinRelevance` with `-- retrieval` afterwards.

### Relevance scores

sqlite-vec returns cosine *distance*; Azure AI Search returns `1 / (1 + cosine distance)`. `Relevance.FromScore`
converts both to cosine similarity, so the threshold and confidence bands mean the same thing in both modes.

### Client addresses behind the UI

The UI calls the API from its server, so it forwards the browser's address in `X-Forwarded-For`. The API trusts that
header only from known proxies (loopback by default), so direct callers cannot spoof a fresh rate-limit bucket.

---

## API Reference

### `POST /api/chat`

| Request field | Type | Description |
|---|---|---|
| query | string | The question (3–2000 characters) |
| conversationId | string? | The `conversationId` of an earlier answer, to ask a follow-up |

| Response field | Type | Description |
|---|---|---|
| answered | bool | `false`: no past incident supports an answer |
| diagnosis | string | Likely cause, or `"Not enough data in ICM history"` |
| recommendedActions | string[] | Steps taken from the cited incidents |
| citations | object[] | `incidentId`, `title`, `reason`, `relevance`: only incidents that were retrieved |
| confidence | string | `None`, `Low`, `Medium` or `High`, from retrieval relevance |
| conversationId | string | Send it with the next question (history: last 5 turns, 30 minutes idle) |
| searches | string[]? | `/investigate` only: the problems the report was split into |

Status codes (errors are RFC 7807 ProblemDetails with a `traceId`, never exception details):
`200` answer or refusal · `400` invalid query · `429` per-client limit or model queue full, with `Retry-After` ·
`499` client cancelled · `502` the model returned an invalid answer twice · `500` unexpected error.

### `POST /api/chat/stream`

Same request and the same validated answer, as server-sent events:

```
event: retrieved   (~0.1 s)   {"incidents":[{"incidentId":"incident-07","title":"...","relevance":0.62}]}
event: answer      (seconds)  same body as POST /api/chat
event: error       instead of answer, after the stream started: {"status":502|429|500,"title":"...","detail":"..."}
```

Validation errors (400) and the per-client limit (429) are returned before the stream starts.

### `POST /api/chat/investigate`

Same request and response as `/api/chat`, plus `searches`. For reports with several problems: one answer per
problem, combined; slower (one extra model call, then one per problem). A single problem takes the `/api/chat` path.

### Health (development only)

`GET /health` (readiness) and `GET /alive` (liveness).

---

## Project Structure

```
IcmChatBuddy.AppHost/            Aspire orchestration: local (Ollama, SQLite) or Azure resources, Redis, the services
IcmChatBuddy.ServiceDefaults/    OpenTelemetry, health checks, service discovery, HTTP resilience
IcmChatApi/
  Controllers/ChatController.cs  /api/chat, /api/chat/stream, /api/chat/investigate
  Answering/                     IcmAssistant (retrieve, refuse, one typed call), AnswerValidator
  Retrieval/                     Vector search, grouping by incident, relevance normalization, options
  Investigation/                 Agent Framework workflow: SymptomSplitter (agent), IncidentInvestigator
  Conversations/                 Conversation history in Redis
  RateLimiting/                  Per-client token bucket, model concurrency limit, forwarded client address
  Telemetry/                     Answer outcome, cache and retrieval metrics
  Incidents/                     Incident metadata (titles) from incidents.json
IcmChatBuddy.Web/                Blazor Server chat UI and its API client
IngestionService/                Markdown -> semantic chunks -> embeddings -> vector store; 25 incidents
evals/                           Golden sets, evaluation tool, committed results
tests/                           Unit tests (no Docker) and an end-to-end integration test
docs/                            Demo script and screenshots
```

---

## Tech Stack

| Area | Technology |
|---|---|
| Runtime | .NET 10, ASP.NET Core, Blazor Server |
| Orchestration | Aspire 13 (AppHost, service discovery, dashboard) |
| AI abstractions | Microsoft.Extensions.AI 10.10 (typed output, caching, telemetry), Microsoft Agent Framework 1.15 (workflow, agent) |
| Models | Ollama `llama3.2` + `all-minilm` locally; Azure AI Foundry on Azure |
| Vector store | Microsoft.Extensions.VectorData with Semantic Kernel connectors: sqlite-vec, Azure AI Search |
| Ingestion | Microsoft.Extensions.DataIngestion (Markdown reader, semantic similarity chunker) |
| Cache, state | Redis |
| Observability | OpenTelemetry (GenAI semantic conventions, custom meters, workflow spans) |
| Evaluation | Custom golden-set tool; Microsoft.Extensions.AI.Evaluation for LLM-judged quality |
| Tests | xUnit v3, ASP.NET Core TestHost, Aspire testing |

Microsoft Agent Framework is pinned to 1.15: 1.16+ requires a newer VectorData than the Semantic Kernel connectors
(1.74-preview, the latest) were built against, which failed at runtime with `MissingMethodException`.

---

## Adding New Incidents

1. Add a Markdown file to `IngestionService/icm_incident_dataset/` with the same sections as the existing ones.
2. Add one line to `incidents.json` in the same folder (JSON Lines: `id`, `title`, `service`, ...); the API uses it
   for titles.
3. The running IngestionService picks the file up within 5 seconds (new or changed files are re-ingested; a
   document's old chunks are replaced).
4. Add golden questions for it and re-run the evaluations; the catalog test fails if a golden question references
   an unknown incident.

---

## Limitations and next steps

- **Small, synthetic dataset**: 25 incidents, one per service; results show the method, not production accuracy.
- **One local model**: llama3.2 3B on CPU. Several findings (over-splitting, missed second citations) are likely
  model-specific; the Azure run will re-measure them.
- **Answer quality is not LLM-judged yet**: the local 3B judge produced usable scores for 14% of judgments. Known
  gap: the investigation workflow sometimes adds generic recommended actions that are not from the cited incidents;
  citation validation does not catch that.
- **Azure checklist** (pending): deploy `text-embedding-3-small` and re-index; calibrate `MinRelevance` for it; run
  the evaluations with a capable judge; add the UI's network as a known proxy; measure hybrid search and automatic
  routing to the investigation workflow.
