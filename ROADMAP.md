# Roadmap

Plan of record for AfterAction. Phases are numbered continuously from the
original scaffold (phase 0). Phases 0 through 6 completed at v1.0.0, phase 7 at
v1.1.0, phase 8 at v1.2.0, and phase 9 at v1.3.0, recorded in
[CHANGELOG.md](CHANGELOG.md). This file tracks what is planned next.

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
| 10 | Managed SQL store: Azure SQL Database Serverless free tier as the durable backend, replacing the rolled-back SQLite-on-SMB mount | v1.4.0 |
| 11 | MCP server mode: expose search and ask as Model Context Protocol tools | v1.5.0 |
| 12 | Streaming answers: token-streamed `/ask` responses over server-sent events | v1.6.0 |
| 13 | Observability and cost telemetry: OpenTelemetry traces plus per-request cost reporting | v1.7.0 |
| 14 | v2.0.0: Azure AI Search hybrid retrieval with semantic ranking | v2.0.0 |

## Ordering notes

- Phase 7 comes first so every later phase is protected by an eval gate.
- Phase 9's Azure Files mount was rolled back in operations after SQLite on the
  SMB mount failed at startup with a database-lock error; `docs/deploy.md`
  records the findings. Ingested data lives for the replica's lifetime until
  phase 10 lands, which is documented rather than hidden.
- Phases 11 through 13 are independent of each other and can be reordered if a
  more urgent need appears.

Phases are a plan, not a promise. Reordering or dropping an item needs owner
approval, and the decision gets recorded in the journal.