# Roadmap

Plan of record for AfterAction. Phases are numbered continuously from the
original scaffold (phase 0). Phases 0 through 6 completed at v1.0.0 and phase 7
at v1.1.0, recorded in [CHANGELOG.md](CHANGELOG.md). This file tracks what is
planned next.

## Versioning policy

AfterAction follows semantic versioning with three components, MAJOR.MINOR.PATCH.

- **MAJOR:** breaking changes or a re-grounding of the product, such as v2.0.0.
- **MINOR:** added features that keep existing integrations working, such as
  v1.1.0.
- **PATCH:** backward-compatible fixes only, with no new features, such as
  v1.0.1.

Each completed phase that ships a user-visible feature bumps MINOR and gets a
git tag, a CHANGELOG entry, and a GitHub Release. Fix-only phases bump PATCH.
Breaking phases bump MAJOR. The version lives in `Directory.Build.props` as the
single source of truth and matches the latest git tag. Every ceremony includes
a staleness pass over the docs that quote the shipped state; the steps live in
[docs/release-checklist.md](docs/release-checklist.md).

## Planned phases

| Phase | Deliverable | Release |
|-------|-------------|---------|
| 8 | HMAC ingest bridge: authenticated machine-to-machine ingest endpoint with replay window and payload caps; the ephemeral-data caveat is documented until phase 9 lands | v1.2.0 |
| 9 | Persistent corpus storage: Azure Files mount or Postgres so ingested documents survive cold starts | v1.3.0 |
| 10 | MCP server mode: expose search and ask as Model Context Protocol tools | v1.4.0 |
| 11 | Streaming answers: token-streamed `/ask` responses over server-sent events | v1.5.0 |
| 12 | Observability and cost telemetry: OpenTelemetry traces plus per-request cost reporting | v1.6.0 |
| 13 | v2.0.0: Azure AI Search hybrid retrieval with semantic ranking | v2.0.0 |

## Ordering notes

- Phase 7 comes first so every later phase is protected by an eval gate.
- Phase 9 exists to make phase 8's ingested documents durable. Before it lands,
  ingested data lives for the replica's lifetime, which is documented rather
  than hidden.
- Phases 10 through 12 are independent of each other and can be reordered if a
  more urgent need appears.

Phases are a plan, not a promise. Reordering or dropping an item needs owner
approval, and the decision gets recorded in the journal.