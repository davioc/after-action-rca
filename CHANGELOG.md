# Changelog

All notable changes to AfterAction are documented in this file. The format
follows Keep a Changelog, and this project adheres to semantic versioning.

## [1.4.0] - 2026-12-19

### Features

- **Azure SQL Serverless durable store.** The corpus store now sits behind an
  `ISectionStore` interface with two backends: SQLite for local and hermetic
  runs, and T-SQL against the Azure SQL Database Serverless free tier for
  durable deployments. `StoreFactory` switches on `AfterAction:Store`, and the
  free-tier database auto-pauses when its monthly allowance runs out, so
  overage billing cannot happen. The store absorbs serverless wake latency
  with connect retries and a 90-second command timeout. `docs/deploy.md`
  section 5 replaces the rolled-back Azure Files mount runbook with the
  free-tier steps, including managed-identity auth and the gated integration
  test contract.

## [1.3.0] - 2026-12-16

### Features

- **Persistent corpus storage.** An Azure Files volume mount makes the SQLite
  database durable, so the seeded corpus and every document added through the
  ingest bridge survive cold starts, restarts, and redeploys. AutoIngest now
  seeds an empty store rather than a missing file, so a mount left behind by a
  crashed cold start still self-heals. `docs/deploy.md` section 5 documents the
  share, the environment storage attachment, the YAML volume merge, and the
  single-replica pin that keeps SQLite's single-writer discipline on a network
  share.

## [1.2.0] - 2026-12-15

### Features

- **HMAC ingest bridge.** `POST /api/v1/ingest` accepts machine-to-machine
  markdown ingest: every request signs its raw body with HMAC-SHA256 under a
  shared secret and carries a Unix-seconds timestamp bounded by a replay
  window, with 512 KB and 20-document payload caps and corpus-relative path
  validation. Ingested sections are embedded immediately, so new documents are
  searchable in the same call, and re-ingesting a path replaces its sections.
  The endpoint answers 503 until `AfterAction:IngestSecret` is configured, and
  ingested data is ephemeral until persistent corpus storage lands in phase 9.

## [1.1.0] - 2026-12-15

### Features

- **Eval harness.** `tools/AfterAction.Eval` scores retrieval and grounded ask
  against a golden question set on four metrics: recall@k, citation accuracy,
  faithfulness to retrieved excerpts, and refusal correctness. Offline runs are
  hermetic and gate CI; `--live <url>` runs the same scorer against a deployed
  service as a report.
- **Root landing page.** `GET /` now serves a self-contained HTML page with a
  project overview, copy-pasteable curl examples for both endpoints, a link to
  the companion incident-triage-engine demo, and a cold-start note explaining
  the wake-up delay and hosting.

## [1.0.0] - 2026-12-10

First public release. AfterAction ingests postmortems, runbooks, and incident
notes, then answers incident questions with grounded, cited answers.

### Features

- **Knowledge ingestion.** A CLI ingests markdown postmortems, runbooks, and
  incident notes, splits them into citable sections, and stores them in a
  local SQLite database. A 14-document sample corpus ships with the project.
- **Semantic search.** `POST /api/v1/search` returns the most relevant
  sections for a query, with document titles and citations.
- **Grounded answers.** `POST /api/v1/ask` answers incident questions using
  only retrieved sections and always returns its sources. When nothing
  relevant is found, it says so instead of guessing.
- **Offline or Azure, by configuration.** Runs fully offline with deterministic
  stub providers for local development and tests, or switches to Azure OpenAI
  (gpt-4.1-mini + text-embedding-3-small) through configuration alone. No
  code changes.
- **Public deployment.** Deployable to Azure Container Apps with
  scale-to-zero; the bundled corpus re-ingests automatically on cold start.
- **Bounded cost under abuse.** Per-IP rate limiting on the API, a 32 KB
  request-body cap, and a 2,000-character question/query cap. Oversized or
  abusive requests are rejected before any model call.
- **Quality gates.** 81 hermetic tests (no network required), GitHub Actions
  CI, and a cross-project coverage report at 88% line coverage.

### Fixes

- None. This is the first release.

### Breaking changes

- None. This is the first release.

### Development roadmap

The development that produced this release followed this roadmap, now complete:

| Phase | Deliverable |
|-------|-------------|
| 0 | Scaffold + CI green |
| 1 | Ingest + chunk CLI over `data/postmortems` |
| 2 | Embed + top-k search (`POST /api/v1/search`) |
| 3 | Grounded ask endpoint (`POST /api/v1/ask`) |
| 4 | Azure public deploy |
| 5 | Polish: rate limiting, coverage, docs |
| 6 | Release v1.0.0 |