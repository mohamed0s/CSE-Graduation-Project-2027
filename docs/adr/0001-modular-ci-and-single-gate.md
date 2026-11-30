# ADR-0001: Modular CI Orchestrator and Single Required Gate

- **Status:** Proposed
- **Date:** 2026-11-30
- **Area:** CI/CD (`.github/workflows/`)

## Context

This monorepo hosts 5 independent engineering teams (`backend`, `ai`, `frontend`, `mobile`, `design`) plus `infra`. We need a pull-request gate on `main` that:
1. Never stalls PRs touching only docs or one team's folder.
2. Scales across language toolchains, Docker builds, Terraform checks, and security scans without turning a single workflow file into a merge-conflict bottleneck.
3. Enforces least-privilege tokens and immutable third-party action versions.

## Decision

1. **Single required status check (`CI passed`):** Branch protection requires only the final aggregator job `CI passed` (`if: always()`), which verifies `changes` succeeded and every team job finished as `success` or `skipped`. Top-level `on.pull_request.paths:` filtering is forbidden so docs-only PRs never deadlock.
2. **Orchestrator + per-team reusable workflows (`on: workflow_call`):** `.github/workflows/ci.yml` handles triggers, concurrency, `dorny/paths-filter` detection, permission scoping, and the `CI passed` gate, delegating each lane to `.github/workflows/_ci-<team>.yml`.
3. **Security baseline:** Top-level `permissions: {}` with explicit per-job minimum scopes propagated from caller to callee, full 40-character SHA action pins, `persist-credentials: false`, explicit job timeouts, and `env:` variable indirection instead of `${{ ... }}` interpolation inside `run:`.

## Alternatives Considered

- **Single monolithic `ci.yml`:** Simpler for the initial skeleton, but would grow to 600+ lines once `.NET`, `Python`, `Flutter`, `Compose`, `Terraform`, and security scanners are added and force frequent merge conflicts across concurrent DevOps tasks.
- **Per-team required checks in GitHub branch protection:** Requires updating repository rulesets whenever a new check is added and breaks docs-only PRs when untouched jobs skip.

## Consequences

- Each DevOps contributor can edit `_ci-<team>.yml` independently without touching `ci.yml`, and editing `_ci-<team>.yml` triggers only that team's job while editing `ci.yml` triggers all 6.
- Any new permission required by a reusable workflow (e.g., `id-token: write`, `pull-requests: write`) must be declared on both the caller job in `ci.yml` and the called `_ci-<team>.yml`.

## References

- [CI Pipeline Guide](../ci.md)
- [Branching & Release Rules](../branching.md)
