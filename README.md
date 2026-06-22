# IcmChatBuddy

An AI-powered chatbot assistant that helps engineers and operators diagnose and resolve IT infrastructure incidents using Retrieval-Augmented Generation (RAG).

Built with [.NET Aspire](https://learn.microsoft.com/en-us/dotnet/aspire/), it ingests a dataset of historical incident reports into a vector database and provides a chat API that answers questions by retrieving and synthesizing the most relevant past incidents.

---

## Features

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
  - Azure AI Foundry (with a deployed chat model, e.g. `gpt-5.2-chat`)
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

### 3. Access the API

Once running, you can:

- **Swagger UI**: `https://localhost:<port>/swagger` (available in development)
- **Health check**: `https://localhost:<port>/health`
- **Liveness check**: `https://localhost:<port>/alive`

### 4. Send a chat query

```bash
curl -X POST https://localhost:<port>/api/chat \
  -H "Content-Type: application/json" \
  -d '{ "query": "What caused the authentication outage and how was it fixed?" }'
```

**Example response:**

```json
{
  "message": "Diagnosis:\n- The outage was caused by a certificate rotation where...\n\nRecommended actions:\n- Restore the old certificate temporarily...\n\nRelated incidents:\n- incident-02: Authentication Outage After Certificate Rotation...",
  "status": "Success"
}
```

### 5. Run with Docker (API only)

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

## Configuration

The `useAzure` flag (set automatically by the AppHost based on environment) determines which backend is used:

| Setting | Local (`useAzure=false`) | Azure (`useAzure=true`) |
|---|---|---|
| **LLM (chat)** | Ollama `llama3.2` | Azure AI Foundry `gpt-5.2-chat` |
| **LLM (embeddings)** | Ollama `all-minilm` | Ollama `all-minilm` |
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

---

## API Reference

### `POST /api/chat`

Send a natural-language query about an IT incident.

**Request body:**

| Field  | Type   | Description                           |
|--------|--------|---------------------------------------|
| query  | string | The incident-related question to ask  |

**Response body:**

| Field   | Type   | Description                               |
|---------|--------|-------------------------------------------|
| message | string | AI-generated analysis in markdown format  |
| status  | string | `"Success"` on success                    |

**Status codes:**
- `200 OK` — Successful response
- `499 Client Closed Request` — Request was cancelled
- `500 Internal Server Error` — Unexpected error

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
