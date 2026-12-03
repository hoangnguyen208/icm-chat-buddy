# IcmChatBuddy

An AI-powered chatbot assistant that helps engineers and operators diagnose and resolve IT infrastructure incidents using Retrieval-Augmented Generation (RAG).

Built with [.NET Aspire](https://learn.microsoft.com/en-us/dotnet/aspire/), it ingests a dataset of historical incident reports into a vector database and provides a chat API that answers questions by retrieving and synthesizing the most relevant past incidents.

---

## Features

- **Chat UI** — Blazor web app: the matching incidents appear in ~0.1 s, then the validated answer with its sources; follow-up questions keep the conversation.
- **RAG-powered chat** — Answers incident-related questions by semantically searching a knowledge base of past incidents and having an LLM synthesize structured responses (diagnosis, recommended actions, and related incidents).
- **Dual-mode architecture** — Runs fully locally with [Ollama](https://ollama.com/) + SQLite for development, or on Azure (AI Foundry + Azure AI Search) for production.
- **Smart ingestion pipeline** — Processes Markdown incident reports through semantic similarity chunking, embedding generation, and incremental vector store writes.
- **Built-in dataset** — Includes 25 synthetic SRE/DevOps incident reports covering API latency, auth outages, cache stampedes, deadlocks, DNS issues, misconfigurations, memory leaks, and more.
- **Observability** — OpenTelemetry integration with metrics, tracing, and OTLP export support.
- **Resilience** — HTTP resilience with circuit breakers, retries with jitter, and configurable timeouts.
- **Distributed caching** — Redis-backed response caching to avoid redundant LLM calls.
- **Health checks** — `/health` and `/alive` endpoints for monitoring.

---

## Architecture

```
┌─────────────────────────────────────────────────────┐
│                 .NET Aspire AppHost                   │
│                                                       │
│  ┌──────────────┐  ┌──────────────────────────────┐  │
│  │ IngestionSvc  │  │         IcmChatApi            │  │
│  │               │  │                               │  │
│  │ • Reads .md   │  │  POST /api/chat               │  │
│  │ • Chunks text │  │    ├─ SearchIcmAsync (tool)   │  │
│  │ • Generates   │  │    ├─ LLM call w/ context     │  │
│  │   embeddings  │  │    └─ Structured response      │  │
│  │ • Writes to   │  │                               │  │
│  │   vector DB   │  │                               │  │
│  └──────┬───────┘  └───────────┬───────────────────┘  │
│         │                      │                       │
│    ┌────▼────┐           ┌─────▼─────┐                │
│    │ Vector   │           │  Ollama /  │                │
│    │ Store    │◄──────────│  Azure AI  │                │
│    │(SQLite / │  search   │  Foundry   │                │
│    │ AI Search│           │  (LLM)     │                │
│    └─────────┘           └───────────┘                │
│                                                       │
│  ┌─────────┐                                         │
│  │  Redis   │  (distributed cache)                    │
│  └─────────┘                                         │
└─────────────────────────────────────────────────────┘
```

---

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (preview)
- [Ollama](https://ollama.com/) installed and running (for local development)
- Ollama models pulled:
  ```bash
  ollama pull all-minilm    # embedding model
  ollama pull llama3.2      # chat model
  ```
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (for container-based dependencies managed by Aspire)

### Optional (Azure production mode)

- An Azure subscription with:
  - Azure AI Foundry with two deployments: chat model `gpt-5.2-chat` and embedding model `text-embedding-3-small`
  - Azure AI Search resource

---

## Getting Started

### 1. Clone the repository

```bash
git clone <repository-url>
cd IcmChatBuddy
```

### 2. Run with .NET Aspire

The AppHost project orchestrates all services and dependencies. Run it from the solution root:

```bash
dotnet run --project IcmChatBuddy.AppHost
```

Aspire will automatically:
- Start an **Ollama** container and pull the required models
- Start a **Redis** container for distributed caching
- Start a **SQLite** vector store
- Launch the **IngestionService** which processes the 25 incident Markdown files into vector embeddings
- Launch the **IcmChatApi** once all dependencies are ready
- Launch the **web** chat UI once the API is ready

### 3. Open the chat UI

Open the `web` resource from the Aspire dashboard (locally `https://localhost:7221`). Click an example question or
describe an incident; ask a follow-up ("What did they do to fix it?") in the same conversation, or start a new one.

### 4. Access the API

Once running, you can:

- **Swagger UI**: `https://localhost:<port>/swagger` (available in development)
- **Health check**: `https://localhost:<port>/health`
- **Liveness check**: `https://localhost:<port>/alive`

### 5. Send a chat query

```bash
curl -X POST https://localhost:<port>/api/chat \
  -H "Content-Type: application/json" \
  -d '{ "query": "What caused the authentication outage and how was it fixed?" }'
```

**Example response:**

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

### 6. Run with Docker (API only)

```bash
docker build -f IcmChatApi/Dockerfile -t icmchatapi .
docker run -p 8080:8080 icmchatapi
```

---

## Project Structure

```
IcmChatBuddy/
├── IcmChatBuddy.sln
├── aspire.config.json
│
├── IcmChatBuddy.AppHost/          # Aspire orchestration (entry point)
│   ├── AppHost.cs                 # Orchestrates all services and infra dependencies
│   └── IcmChatBuddy.AppHost.csproj
│
├── IcmChatApi/                    # Chat API service
│   ├── Program.cs                 # Service configuration and DI
│   ├── Controllers/
│   │   └── ChatController.cs      # POST /api/chat — RAG endpoint
│   ├── Models/
│   │   ├── ChatRequestAndResponse.cs
│   │   └── IcmChunk.cs            # Vector store record model
│   ├── Extensions/
│   │   ├── AzureSearchCollectionExtension.cs
│   │   └── OllamaResilienceHandlerExtension.cs
│   ├── Dockerfile
│   └── IcmChatApi.csproj
│
├── IcmChatBuddy.Web/              # Blazor chat UI (streams from /api/chat/stream)
├── IngestionService/              # Background ingestion worker
│   ├── Program.cs
│   ├── Worker.cs                  # Reads .md files, chunks, embeds, writes
│   ├── icm_incident_dataset/      # 25 incident Markdown files
│   │   ├── incident-01.md ... incident-25.md
│   │   └── incidents.json
│   ├── Extensions/
│   │   └── AzureSearchVectorStoreExtension.cs
│   └── IngestionService.csproj
│
└── IcmChatBuddy.ServiceDefaults/  # Shared Aspire service defaults
    ├── Extensions.cs              # OpenTelemetry, health checks, resilience
    └── IcmChatBuddy.ServiceDefaults.csproj
```

---

## Evaluation

Measured on a golden set of 35 questions (`evals/golden.json`): 25 answerable (one per incident, paraphrased
symptoms) and 10 that must be refused (near-miss SRE problems no incident covers, and off-topic questions).
Local models (llama3.2, all-minilm) on CPU. Before = git tag `pre-m1-baseline`; after = current.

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

- **Retrieval:** the expected incident ranks first for 25/25 questions (Hit@1, MRR 1.0). The set is too easy to tell
  retrievers apart; its value is the score gap that calibrates the refusal threshold (0.425, `evals/results/retrieval-local.md`).
- **One prompt rule, measured:** without "Always cite every provided incident you used", llama3.2 left citations empty
  after correct diagnoses and 9/25 answerable questions were refused (`evals/results/answers-local-no-cite-rule.md`).
- **Limits:** one run per version on 35 questions; the baseline is scored leniently from free text. LLM-judged
  answer quality is not reported: the local 3B judge produced usable scores for only 14% of judgments
  (`evals/results/quality-local.md`); it needs a stronger judge.

How to run the evaluations: [`evals/README.md`](evals/README.md).

---

### Follow-up questions

A follow-up like "What did they do to fix it?" has no subject, so searching it alone finds nothing useful.
Three retrieval strategies were compared on 8 two-turn conversations (`evals/golden-multiturn.json`: 5 follow-ups,
a change of topic, an off-topic and a near-miss follow-up), scoring the second turn
(`dotnet run --project evals/IcmChatBuddy.Evals -- multiturn`):

| Strategy (`Retrieval:FollowUp`) | Follow-ups correct | Wrong citations |
|---|---|---|
| CurrentOnly: the new question alone | 3/8 | 1 |
| Combined: previous + new question as one search | 6/8 | 1 (change of topic pulled back to the old one) |
| **Merge** (default): both searches, best score per incident | **7/8** | **0** |

A small set: the clear result is that follow-ups need context; Merge is chosen because it also handled the change
of topic. Details: `evals/results/multiturn-local.md`.

### Several problems in one report: pipeline vs investigation workflow

`POST /api/chat/investigate` runs an Agent Framework workflow: the model splits the report into problems (typed
output), each problem gets its own search and validated answer, and code combines them. It was built after
measuring that on a two-problem report the pipeline usually *retrieved* both incidents, but its single answer call
cited only one. Measured with `dotnet run --project evals/IcmChatBuddy.Evals -- investigate`
(`evals/results/investigate-local.md`; 3 rounds with an empty cache, because CPU inference varies even at temperature 0):

| | Pipeline (`/api/chat`) | Workflow (`/api/chat/investigate`) |
|---|---|---|
| 6 two-problem reports x 3: cited **both** incidents | 9/18 | **18/18** |
| ... wrong citations | 6 | 3 |
| 35 standard questions: answered with the expected incident | **25/25** | 21/25 (3 errors, 1 refusal) |
| Standard questions wrongly split into several problems | - | 21/35 |
| Latency p50, two-problem reports | 12.4 s | 25.0 s |

The workflow is clearly better when a report has several problems, and worse as a default: llama3.2 splits 60% of
single-problem questions, which costs model calls and accuracy. So the pipeline stays the default and the workflow
is an explicit choice ("my report has several problems"). Automatic routing needs a model that splits reliably;
it will be re-measured with the Azure model. An autonomous tool-calling agent was tried first and dropped: in a spike,
llama3.2 never split a two-problem question into separate searches (4 of 4 runs).

This eval also found a runaway generation (4,226 output tokens, ~5 minutes on CPU, holding the only model slot).
Every model call is now capped (answers 800 tokens: 2x the largest normal answer of 338), so a runaway ends as a
502 within about a minute instead of blocking everyone.

### Considered and not built: service filter and hybrid search

A filter by service was planned, but in this dataset every incident belongs to a different service (25 incidents,
25 services), so a filter could return at most one incident: a new indexed field and a re-index for no measurable
gain. Hybrid (keyword + vector) search is only available in Azure AI Search, not in the SQLite connector, so it can
only be measured in Azure mode. Both belong with a larger dataset or the Azure deployment, measured with this eval
before and after.

## Configuration

The `useAzure` flag (set automatically by the AppHost based on environment) determines which backend is used:

| Setting | Local (`useAzure=false`) | Azure (`useAzure=true`) |
|---|---|---|
| **LLM (chat)** | Ollama `llama3.2` | Azure AI Foundry `gpt-5.2-chat` |
| **Embeddings** | Ollama `all-minilm` (384 dims) | Azure AI Foundry `text-embedding-3-small`, shortened to 384 dims |
| **Vector store** | SQLite with `SqliteVec` | Azure AI Search |
| **Cache** | Redis | Redis |

### Connection strings

Injected automatically by Aspire via service discovery:
- `vector-store` — SQLite (local) or Azure Search endpoint (Azure)
- `cache` — Redis
- `ollama` — Ollama API endpoint
- `embeddings` — Embedding model endpoint
- `chat` — Chat model endpoint (local only)
- `azure-search` — Azure AI Search (Azure only)
- `foundry` — Azure AI Foundry (Azure only)

### Azure parameters (production)

Configure via Aspire parameters or user secrets:
- `existingAzureSearch` — reference to Azure Search resource
- `existingFoundry` — reference to Azure AI Foundry
- `existingIcmBuddyChatRg` — resource group name

### Embedding model and re-indexing

Both modes use one index schema: 384-dimensional vectors (`IcmChunk.EmbeddingDimensions`, mirrored in the
IngestionService `Worker`). `text-embedding-3-small` natively returns 1536 dimensions; the app asks it for 384 so the
schema is shared, trading a little retrieval quality for a smaller index.

**Changing the embedding model or the dimensions requires a full re-index.** Vectors from different models (or sizes)
live in different spaces and cannot be compared, and the stored vector field has a fixed size. To re-index: change
the model/dimension constants in both projects, delete the `data-ice-chunks` collection (local: the SQLite
`vector-store` database; Azure: the index in Azure AI Search), and restart: the IngestionService re-ingests every
incident on start-up. The relevance threshold (`IncidentRetriever.MinRelevance`) is calibrated per model and should be
re-checked with the evaluation set afterwards.

### Relevance scores

Stores report closeness on different scales: sqlite-vec returns cosine *distance* (lower = closer), Azure AI Search
returns `1 / (1 + cosine distance)` (0.333–1). `Relevance.FromScore` converts both to cosine similarity, so the
threshold and confidence bands mean the same thing in both modes.

---

## API Reference

### `POST /api/chat`

Send a natural-language query about an IT incident.

**Request body:**

| Field  | Type   | Description                           |
|--------|--------|---------------------------------------|
| query  | string | The incident-related question to ask (3-2000 characters) |
| conversationId | string? | Optional: the `conversationId` of an earlier answer, to ask a follow-up |

**Response body:**

| Field              | Type     | Description                                                                 |
|--------------------|----------|-----------------------------------------------------------------------------|
| answered           | bool     | `false` when no historical incident is relevant enough                      |
| diagnosis          | string   | Likely cause, or `"Not enough data in ICM history"`                          |
| recommendedActions | string[] | Steps taken from the cited incidents                                        |
| citations          | object[] | `incidentId`, `title`, `reason`, `relevance` — only incidents that were actually retrieved |
| confidence         | string   | `None`, `Low`, `Medium` or `High`, computed from retrieval relevance        |
| conversationId     | string   | Send it with the next question to continue the conversation (history kept 30 min idle, last 5 turns) |

**Status codes** (errors are RFC 7807 ProblemDetails with a `traceId`, never exception details):
- `200 OK` — Answer, or a refusal with `answered: false`
- `400 Bad Request` — Invalid query (empty, shorter than 3 or longer than 2000 characters)
- `499 Client Closed Request` — Request was cancelled
- `502 Bad Gateway` — The language model returned an invalid answer twice
- `500 Internal Server Error` — Unexpected error
- `429 Too Many Requests` — Per-client limit (default: burst 5, 10/minute) or the model queue is full; has `Retry-After`

### `POST /api/chat/stream`

Same request and the same validated answer, as server-sent events, so a client can show the evidence before the
model has finished:

```
event: retrieved      (~0.1 s)  {"incidents":[{"incidentId":"incident-07","title":"...","relevance":0.62}]}
event: answer         (seconds) same body as POST /api/chat
event: error          instead of answer, after the stream started: {"status":502|429|500,"title":"...","detail":"..."}
```

Only validated content is streamed: raw model tokens are not, because citations are checked after the full answer.
Validation errors (400) and the per-client limit (429) are returned before the stream starts.

### Health endpoints (development only)

- `GET /health` — Full health check
- `GET /alive` — Liveness check (lightweight)

---

## Tech Stack

| Layer | Technology |
|---|---|
| Language | C# (.NET 10.0 preview) |
| Orchestration | [.NET Aspire](https://learn.microsoft.com/en-us/dotnet/aspire/) |
| AI / LLM (local) | [Ollama](https://ollama.com/) — `all-minilm` + `llama3.2` |
| AI / LLM (cloud) | Azure AI Foundry |
| Vector DB (local) | SQLite with `SqliteVec` |
| Vector DB (cloud) | Azure AI Search |
| Semantic Kernel | `Microsoft.SemanticKernel.Connectors` |
| Ingestion | `Microsoft.Extensions.DataIngestion` + `Markdig` |
| Tokenization | `Microsoft.ML.Tokenizers` (O200kBase / GPT-4o) |
| Caching | Redis (distributed) |
| Observability | OpenTelemetry |
| Resilience | `Microsoft.Extensions.Http.Resilience` |
| API docs | NSwag (Swagger UI) |

---

## How It Works

1. **Ingestion**: The `IngestionService` background worker scans `.md` incident files, parses them with Markdig, chunks them using semantic similarity splitting, generates embeddings via Ollama, and stores them in the vector database.

2. **Query**: When a user sends a question to `POST /api/chat`, the `ChatController`:
   - Constructs a system prompt instructing the LLM to use only retrieved incident data
   - Exposes the `SearchIcmAsync` function as a tool the LLM can call
   - The LLM calls `SearchIcmAsync` with keywords extracted from the question
   - The top 5 most semantically similar incident chunks are retrieved from the vector store
   - The LLM synthesizes a structured response: **Diagnosis** → **Recommended actions** → **Related incidents**

3. **Caching**: LLM responses are cached in Redis to reduce latency and cost for repeated or similar queries.

---

## Adding New Incidents

Place new Markdown files in `IngestionService/icm_incident_dataset/`. The ingestion worker watches for unprocessed files (tracked via `tracking.txt`) and will automatically process them on the next cycle. Updates to `incidents.json` are not required for ingestion but provide metadata.
