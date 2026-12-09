# AfterAction

A .NET 8 minimal-API agent that answers incident questions from your past postmortems
and runbooks, with citations — retrieval-augmented and Azure-native.

**Status:** Phase 2 — retrieval live. Ingest, embedding, and `POST /api/v1/search`
work over the sample corpus; grounded answers (`/api/v1/ask`) land in Phase 3.

## What it does

AfterAction ingests markdown postmortems, runbooks, and incident notes, splits them
into sections, embeds them, and answers incident questions with grounded, cited
answers. It covers the "search what is already known" half of incident triage;
raw-log analysis lives in a separate project.

## Stack

- C# / .NET 8 LTS, minimal APIs, xUnit
- SQLite vector store with cosine similarity (Azure AI Search later, behind the same interface)
- Embeddings via a provider interface: deterministic local stub first, Azure OpenAI later
- GitHub Actions CI; Azure deployment in Phase 4

## Repository layout

```
AfterAction.sln
Directory.Build.props          # shared TargetFramework, LangVersion, nullable
src/AfterAction.Core/          # ingest, chunking, embedding, retrieval, prompts; no web
src/AfterAction.Api/           # minimal-API host and endpoints
tests/AfterAction.Core.Tests/
tests/AfterAction.Api.Tests/
data/postmortems/              # sample markdown corpus, committed
docs/                          # deploy notes and ADRs
.github/workflows/ci.yml
```

## Getting started

```powershell
dotnet restore
dotnet build
dotnet test
dotnet run --project src/AfterAction.Api            # starts the web host
dotnet run --project src/AfterAction.Api -- ingest # chunks data/postmortems into data/afteraction.db
dotnet run --project src/AfterAction.Api -- embed  # embeds sections with the deterministic stub provider
```

## Search

`POST /api/v1/search` returns the top-k most relevant sections, each with
citation fields (`filePath`, `title`, `heading`, `date`) and an excerpt:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/v1/search `
  -ContentType "application/json" -Body '{"query":"pool exhaustion","topK":3}'
```

Embeddings currently come from a deterministic local stub (hashed bag-of-words,
SHA-256 based) so tests stay offline and results reproducible; Phase 4 swaps in
Azure OpenAI — or Azure AI Search — behind the same `IEmbeddingProvider` /
`SectionSearch` shapes.

## Roadmap

| Phase | Deliverable |
|-------|-------------|
| 0 | Scaffold + CI green |
| 1 | Ingest + chunk CLI over `data/postmortems` |
| 2 | Embed + top-k search (`POST /api/v1/search`) |
| 3 | Grounded ask endpoint (`POST /api/v1/ask`) |
| 4 | Azure public deploy |
| 5 | Polish: rate limiting, coverage, docs |
| 6 | Portfolio release v1.0.0 |

## License

MIT — see [LICENSE](LICENSE).