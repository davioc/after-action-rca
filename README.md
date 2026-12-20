# AfterAction

A .NET 8 minimal-API agent that answers incident questions from your past postmortems
and runbooks, with citations. It is retrieval-augmented and Azure-native.

**Status:** v1.4.0. The grounded ask service is live at
`afteraction.proudmeadow-31eb3141.eastus.azurecontainerapps.io` over the sample
corpus, powered by Azure OpenAI (gpt-4.1-mini + text-embedding-3-small). The API
carries a per-IP rate limit and request guards, merged test coverage is 90%,
and what shipped along with the development roadmap is documented in
[CHANGELOG.md](CHANGELOG.md), the planned roadmap lives in
[ROADMAP.md](ROADMAP.md), and deployment steps live in
[docs/deploy.md](docs/deploy.md).

## What it does

AfterAction ingests markdown postmortems, runbooks, and incident notes, splits them
into sections, embeds them, and answers incident questions with grounded, cited
answers. It covers the "search what is already known" half of incident triage;
raw-log analysis lives in the companion project
[incident-triage-engine](https://github.com/davioc/incident-triage-engine), with a
live demo on Render: [incident-triage-engine demo](https://incident-triage-engine-cb9m.onrender.com/).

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
eval/golden-set.json           # golden question set for the eval harness
docs/                          # deploy notes and ADRs
tools/AfterAction.Eval/        # eval runner: offline CI gate + live report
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

## Ingest bridge

`POST /api/v1/ingest` is the machine-to-machine endpoint for adding markdown
documents to a running service. It is disabled by default and answers `503`
until a shared secret is configured with `AfterAction:IngestSecret` (env var
`AfterAction__IngestSecret`). Each request signs its raw body with
HMAC-SHA256 under that secret and carries a Unix-seconds timestamp:

- `X-AfterAction-Signature`: lowercase hex HMAC-SHA256 of `{timestamp}.{body}`
- `X-AfterAction-Timestamp`: Unix seconds, bounded by the replay window
  (`AfterAction:IngestReplayWindowSeconds`, default 300) in both directions

Signature comparison is constant-time. Missing headers, out-of-window
timestamps, and mismatched signatures are all rejected with `401`. Bodies are
capped at 512 KB with at most 20 documents per request (`413`/`400` otherwise).
Paths must be corpus-relative `.md` paths; rooted paths and `..` segments are
rejected. Every document is validated before any write, and ingested sections
are embedded immediately, so new documents are searchable within the same call.
Re-ingesting a path replaces that file's sections, which makes replays
idempotent:

```powershell
$body = '{"documents":[{"path":"notes/incident-x.md","markdown":"# Incident X\n\n## Summary\n\n..."}]}'
$secret = $env:AfterAction__IngestSecret
$ts = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds().ToString()
$hmac = [System.Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($secret))
$sig = [Convert]::ToHexString($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes("$ts.$body"))).ToLower()
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/v1/ingest `
  -ContentType "application/json" -Body $body `
  -Headers @{"X-AfterAction-Signature" = $sig; "X-AfterAction-Timestamp" = $ts}
```

> **Ephemeral data caveat:** the Container Apps filesystem is ephemeral by
> default, so ingested documents do not survive a restart unless the store is
> the managed Azure SQL database described in `docs/deploy.md`, section 5.
> Treat the public demo as a staging surface until that store is configured.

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
dotnet test              # 100 hermetic tests; no network, no ambient env
pwsh tools/coverage.ps1  # merged line coverage across both test projects
```

Merged line coverage is **90%** against an 80% target. Tests are hermetic by
design: every test builds its own temp corpus and database, and the offline
stub/mock providers keep runs deterministic and network-free. Two gated
integration tests exercise the Azure SQL store when
`AFTERACTION_SQL_TEST_CONNECTION` is configured and skip otherwise. `tools/coverage.ps1`
merges the per-project coverage reports so code exercised by both suites is
counted once.

## Evals

`tools/AfterAction.Eval` scores the pipeline against the golden question set in
`eval/golden-set.json` on four metrics: retrieval recall@k, citation accuracy,
faithfulness of the answer to the excerpts its sources supplied, and refusal
correctness on out-of-corpus questions.

```powershell
dotnet run --project tools/AfterAction.Eval                  # offline: hermetic, gates on thresholds
dotnet run --project tools/AfterAction.Eval -- --live <url>  # live: same set against a deployed API, report-only
```

Offline mode is the CI gate: stub embedder, an extractive offline provider, and
a temp database keep it deterministic and network-free, and the run exits
non-zero below the recall, citation, faithfulness, and refusal thresholds. Live
mode applies the identical scorer to a deployed service and never gates CI.
Refusal semantics differ by mode on purpose: offline gates the retrieval
short-circuit against an empty store, while live accepts the model's
content-level refusal, because retrieval over a populated store always returns
some context and the model is what declines off-topic questions.

## License

MIT. See [LICENSE](LICENSE).