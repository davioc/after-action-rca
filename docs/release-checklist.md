# Release checklist

Process note for every MINOR/MAJOR release ceremony. It keeps the docs honest
about the shipped state, so nothing stale survives a version bump.

## Ceremony steps

- Bump `Directory.Build.props` (single source of truth for the version).
- CHANGELOG: rename the Unreleased section to the version and date.
- ROADMAP: move the completed phase out of the planned table.
- Tag, push the tag, and publish a GitHub Release with user-facing notes.

## Staleness pass (five items, reviewed in the same ceremony)

- **Quoted numbers.** README status line, test counts, and coverage percentages
  match reality at release time. A number that changes updates the doc that
  quotes it in the same breath, never later.
- **Layout and links.** The repository layout block lists every top-level tool
  and directory that exists, and every link in the docs resolves.
- **Runbook truth.** `docs/deploy.md` steps match current infrastructure:
  placeholder resource names, commands that still run, steps still in order.
- **Couplings.** `eval/golden-set.json` expected citations still match the
  corpus, and CI steps still match the tools they invoke.
- **Orphans.** Anything in `tools/`, `docs/`, or `.github/` that README, CI, or
  the runbook no longer references gets re-referenced or removed.

## Backstop sweep

A full tree walk with fresh eyes: workflows, scripts, docs, golden set versus
corpus, eval thresholds versus live metrics, and anything orphaned. Run it
quarterly or every five roadmap phases, whichever comes first. The cadence is
per repo and deliberately lax: the scope of the deliverables may justify a
longer or shorter interval. Record the chosen cadence in the repo's notes and
revisit it whenever scope changes.

Event-driven reviews happen immediately, outside any cadence: model or provider
deprecations, SDK major bumps, host or platform changes, and corpus edits.