# Postmortem: payments webhook retry storm after upstream outage

**Date:** 2026-06-02
**Severity:** SEV-2
**Duration:** 1 hour 55 minutes
**Author:** platform-team

## Summary

An upstream payment provider outage caused our webhook consumer to queue failed
deliveries. When the provider recovered, it replayed every failed webhook at once,
and our consumer processed the replayed storm without idempotency keys, producing
duplicate payment confirmations and an out-of-order ledger.

## Impact

- 3,400 duplicate payment confirmations sent to customers.
- Ledger required a 6-hour reconciliation pass.
- No funds were lost; two customers saw duplicated receipts.

## Timeline (UTC)

- 09:10 — Upstream provider reports an outage affecting webhook delivery.
- 09:12 — Our consumer starts failing webhooks with 5xx and enqueues them for retry.
- 10:31 — Provider recovers and begins replaying the backlog at full speed.
- 10:33 — Consumer throughput saturates; duplicate processing begins.
- 11:20 — On-call disables automatic retries and drains the queue manually.
- 11:45 — Reconciliation job completes; incident resolved.

## Root cause

The consumer had no idempotency check on webhook delivery IDs, and the retry queue
had no rate limit on replay. A recovered upstream replaying thousands of deliveries
in minutes overwhelmed the consumer, and the lack of deduplication turned a delivery
problem into a correctness problem.

## Resolution

- Added an idempotency table keyed on webhook delivery ID.
- Capped replay throughput at 50 deliveries per second per partition.
- Manual reconciliation script rewritten as a repeatable job.

## Action items

- Make every external webhook consumer idempotent by delivery ID.
- Add a dead-letter queue with alerting for webhook delivery failures.
- Run a game-day exercise simulating an upstream replay storm.