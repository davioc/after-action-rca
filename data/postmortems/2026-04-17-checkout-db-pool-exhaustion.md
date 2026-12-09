# Postmortem: checkout-service database connection pool exhaustion

**Date:** 2026-04-17
**Severity:** SEV-1
**Duration:** 42 minutes
**Author:** platform-team

## Summary

The checkout service exhausted its database connection pool during a deploy of
release 2026.4.3, causing checkout request failures for roughly 40 minutes. The new
release opened a database connection per request instead of reusing the shared pool,
and a slow query held connections longer than usual, compounding the exhaustion.

## Impact

- About 12,000 checkout requests failed or timed out.
- Estimated revenue impact: moderate; no data loss.
- Support ticket volume tripled for 90 minutes after recovery.

## Timeline (UTC)

- 14:02 — Release 2026.4.3 rolled out to 25% of checkout pods.
- 14:09 — Alert: checkout p99 latency above 5s; error rate climbing.
- 14:14 — On-call sees "connection pool exhausted" errors in checkout logs.
- 14:21 — Rollback started; database connections still pinned by old pods.
- 14:36 — Rollback complete; pool drained and error rate returns to normal.
- 14:44 — Incident declared resolved.

## Root cause

The release replaced the shared `DbContext` with a per-request scope that opened a
new pool connection for every checkout. Under normal load the pool of 100 was
sufficient, but a query plan regression in the same release made the order-history
query 8x slower, holding each connection for up to 3 seconds. The pool exhausted
within seven minutes of the rollout.

## Resolution

- Rolled back to release 2026.4.2 and drained stuck connections.
- Fixed the query plan regression in a follow-up release.
- Restored the shared pool configuration with per-pod limits.

## Action items

- Add a load test that asserts pool utilization stays under 70% at 2x peak traffic.
- Alert when pool utilization exceeds 80% for more than 2 minutes.
- Require a query-plan review for any release touching the checkout data access layer.