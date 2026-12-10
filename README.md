# AfterAction

A .NET 8 minimal-API agent that answers incident questions from your past postmortems
and runbooks, with citations. It is retrieval-augmented and Azure-native.

**Status:** v1.0.0 — first public release. The grounded ask service is live at
`afteraction.proudmeadow-31eb3141.eastus.azurecontainerapps.io` over the sample
corpus, powered by Azure OpenAI (gpt-4.1-mini + text-embedding-3-small). The API
carries a per-IP rate limit and request guards, merged test coverage is 88%,
and what shipped is documented in [CHANGELOG.md](CHANGELOG.md); deployment
steps live in [docs/deploy.md](docs/deploy.md).

## What it does

AfterAction ingests markdown postmortems, runbooks, and incident notes, splits them
into sections, embeds them, and answers incident questions with grounded, cited
answers. It covers the "search what is already known" half of incident triage;
raw-log analysis lives in a separate project.

## Stack

- C# / .NET 8 LTS, minimal APIs, xUnit
- SQLite vector store with cosine similarity (Azure AI Search later, behind the same interface)
- Embeddings and chat via provider interfaces: deterministic offline stubs for
  tests and local runs, Azure OpenAI in production, selected by configuration
- GitHub Actions CI; deployed to Azure Container Apps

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
tools/coverage.ps1             # merged cross-project coverage report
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

Embeddings come from an `IEmbeddingProvider`: a deterministic local stub
(hashed bag-of-words, SHA-256 based) keeps tests offline and results
reproducible, while Azure OpenAI (text-embedding-3-small) serves production
traffic. The host picks the provider from configuration alone. Setting
`AzureOpenAI__Endpoint` and `AzureOpenAI__ApiKey` switches the whole pipeline
over with no code change.

## Ask

`POST /api/v1/ask` retrieves the top-k sections for a question, then answers
through a chat provider with the retrieved context and cites its sources:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/v1/ask `
  -ContentType "application/json" -Body '{"question":"what caused the pool exhaustion?","topK":3}'
```

The response carries the `answer`, the `sources` it was grounded in, and the
provider/model that produced it. When retrieval finds nothing, the endpoint
returns an explicit "no relevant context" answer without calling a provider.
The service never answers ungrounded. Tests run against a deterministic offline
mock chat provider; production runs on Azure OpenAI (gpt-4.1-mini) behind the
same `IChatProvider` interface.

## Rate limiting

`/api/v1/*` endpoints are rate-limited per client IP with a fixed window:
**60 requests per minute** by default. Over the limit, the API answers `429`
with a `Retry-After` header and a `retryAfterSeconds` field; the root page is
exempt. Configure with `AfterAction:RateLimit:PermitLimit` and
`AfterAction:RateLimit:WindowSeconds` (set the permit limit to `0` to disable).
Counting is per replica. With multiple Container Apps replicas, the effective
limit scales with the replica count. It is a runaway-client guard, not a
distributed quota.

Both endpoints also enforce hard request guards that bound per-call cost
regardless of traffic: request bodies are capped at 32 KB, and question/query
text at 2,000 characters. Violations are rejected with `413`/`400` before any
provider call, so an oversized or abusive request never reaches Azure OpenAI.

## Testing and coverage

```powershell
dotnet test              # 81 hermetic tests; no network, no ambient env
pwsh tools/coverage.ps1  # merged line coverage across both test projects
```

Merged line coverage is **88%** against an 80% target. Tests are hermetic by
design: every test builds its own temp corpus and database, and the offline
stub/mock providers keep runs deterministic and network-free. `tools/coverage.ps1`
merges the per-project coverage reports so code exercised by both suites is
counted once.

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

MIT. See [LICENSE](LICENSE).