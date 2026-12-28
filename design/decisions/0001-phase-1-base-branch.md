# Decision 0001: Phase 1 works on `feat/0.14`

Date: 2026-12-26. Status: accepted by delegation from the owner ("continue with
Phase 1, take the decisions you consider pertinent").

## Context

Phase 0 found the checkout on `feat/0.14` at `b91247e` (version 0.14.0,
unpublished, 20 commits past the `feat/0.13` tip `009fdda`), while published
`master` on GitHub is `d36462b` (v0.13.0). The master prompt asks Phase 0 to
propose either continuing from `feat/0.14` or publishing it first. Publishing
(push, pull request, merge, tag, release) still needs the owner's explicit yes
for each outward step (master prompt 2.2), and the owner's Phase 1 instruction
was to continue, delegating the pending calls.

## Options

1. Publish 0.14 first, then measure the Phase 1 baseline on the tagged commit.
2. Continue Phase 1 directly on `feat/0.14` and defer publishing.

## Choice

Option 2 for now: Phase 1 commits land on `feat/0.14`, which stays local. The
Phase 1 baseline commit is `b91247e`. A protective bundle of every ref exists
outside the repository (Phase 0 report). Publishing remains recommended before
any Phase 4 work that changes generated code, and it still requires the
owner's explicit yes per step; the dangling `v0.14.0` reference in
`docs/overview/performance.md` is one more reason to do it soon.

## Consequences

- Phase 1 starts immediately; no release cycle blocks measurement work.
- Nothing verifies `feat/0.14` outside this machine until it is pushed, so CI
  stays the green gate for the branch (decision 0002).
- Local `master` stays stale at `e7f6a86` until the owner agrees to fetch and
  fast-forward it to `d36462b`.

## What would reverse it

The owner says to publish first, or the Phase 1 baseline shows a regression
against 0.13.0 that should be fixed in a 0.14.x context instead of on top.
