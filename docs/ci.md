# CI Pipeline Guide

This document explains how GitHub Actions CI works in this repository, why each piece is structured the way it is, and how to add checks for a team without breaking the merge gate.

## Overview

Every PR to `main`, push to `main`, and merge-queue run executes a single orchestrator workflow ([`.github/workflows/ci.yml`](../.github/workflows/ci.yml)) that fans out only to the team workflows whose files changed, then reports one status check: **`CI passed`**.

```mermaid
flowchart LR
    PR["PR / Push / merge_group"] --> Changes["changes (dorny/paths-filter)"]
    Changes -->|"backend/** or _ci-backend.yml"| BE["Backend CI (_ci-backend.yml)"]
    Changes -->|"ai/** or _ci-ai.yml"| AI["AI CI (_ci-ai.yml)"]
    Changes -->|"frontend/** or _ci-frontend.yml"| FE["Frontend CI (_ci-frontend.yml)"]
    Changes -->|"mobile/** or _ci-mobile.yml"| MB["Mobile CI (_ci-mobile.yml)"]
    Changes -->|"design/** or _ci-design.yml"| DS["Design CI (_ci-design.yml)"]
    Changes -->|"infra/** or _ci-infra.yml"| IN["Infra CI (_ci-infra.yml)"]
    Changes -->|"ci.yml changed"| All["All 6 team workflows"]
    BE --> Gate["CI passed (if: always)"]
    AI --> Gate
    FE --> Gate
    MB --> Gate
    DS --> Gate
    IN --> Gate
    All --> Gate
```

## Workflow Layout

| File | Trigger | Role |
|---|---|---|
| `.github/workflows/ci.yml` | `pull_request`, `push` (`main`), `merge_group` | Orchestrator: detects changed paths, calls team workflows, enforces `CI passed` |
| `.github/workflows/_ci-backend.yml` | `workflow_call` | `.NET 10` backend checks (`backend/`) |
| `.github/workflows/_ci-ai.yml` | `workflow_call` | Python / FastAPI checks (`ai/`) |
| `.github/workflows/_ci-frontend.yml` | `workflow_call` | Flutter Web checks (`frontend/`) |
| `.github/workflows/_ci-mobile.yml` | `workflow_call` | Flutter Mobile checks (`mobile/`) |
| `.github/workflows/_ci-design.yml` | `workflow_call` | UI/UX asset validation (`design/`) |
| `.github/workflows/_ci-infra.yml` | `workflow_call` | Compose / Terraform / infra checks (`infra/`) |

Files prefixed with `_` are reusable workflows (`on: workflow_call`): GitHub never triggers them directly on pushes or PRs — only `ci.yml` invokes them.

## Key Design Choices

### 1. Why there is no top-level `paths:` filter on `ci.yml`
`CI passed` is configured as the required status check on `main`. If `ci.yml` used a workflow-level `on.pull_request.paths:` filter, any PR outside those paths (such as `README.md` or `docs/`) would skip the workflow entirely, leaving `CI passed` stuck as **Expected — Waiting for status to be reported** and deadlocking the merge button.

Instead, `ci.yml` always starts, `changes` decides which folders were touched, untouched team jobs are skipped, and `ci-passed` still runs and passes in seconds.

### 2. Why one `CI passed` aggregator check
Requiring each team check individually in GitHub branch protection forces an admin to update repository rulesets whenever a new check is added or skipped. Using one `ci-passed` job with `if: always()` lets untouched teams skip cleanly while keeping `CI passed` required on `main` permanently.

Inside `ci-passed`:
- **`changes` must report `success`:** If `changes` crashes, GitHub automatically marks all downstream team jobs as `skipped`. Checking `RES_CHANGES != "success"` separately prevents a broken path-filter step from passing `CI passed` as green.
- **Team jobs accept `success` or `skipped`:** Any `failure` or `cancelled` result marks `CI passed` red after printing the full summary table to `$GITHUB_STEP_SUMMARY`.

### 3. Why modular `_ci-*.yml` reusable workflows
Keeping all 6 language toolchains, Docker builds, Terraform plans, and security scanners inside a single `ci.yml` would grow it to hundreds of lines and cause frequent merge conflicts across DevOps tasks. Splitting each lane into `_ci-<team>.yml` gives three benefits:
1. Contributors edit only their own workflow file (e.g., `_ci-backend.yml` vs `_ci-infra.yml`).
2. `dorny/paths-filter` maps each `_ci-<team>.yml` to its own lane, so updating `_ci-mobile.yml` only triggers `Mobile CI`.
3. Editing `ci.yml` itself flips `workflows=true`, which triggers all 6 team workflows as a regression guard.

### 4. How `dorny/paths-filter` runs on PR vs `push`
- **`pull_request`:** Calls the GitHub PR Files REST API using `pull-requests: read` — no repository clone is needed in `changes`.
- **`push` / `merge_group`:** No PR exists, so `dorny/paths-filter` runs `git diff` locally. Because `actions/checkout` wipes the token (`persist-credentials: false`), `changes` checks out with `fetch-depth: 0` on non-PR events so full history is available offline without leaving credentials in `.git/config`.

### 5. Security Baselines Enforced
- **Minimal token permissions:** Top-level `permissions: {}` drops all default `GITHUB_TOKEN` scopes. Caller jobs in `ci.yml` grant only what each reusable workflow needs (e.g., `contents: read`); a called workflow cannot escalate beyond its caller.
- **Full SHA pinning:** All third-party actions are pinned to immutable 40-character commit SHAs with version comments (`# v7.0.1`, `# v4.0.3`).
- **No `${{ ... }}` in `run:` scripts:** Job results and event expressions are passed via `env:` and referenced as quoted shell variables (`"$RES_CHANGES"`) to prevent shell injection.
- **Timeouts & concurrency:** Every job caps `timeout-minutes` (5–10 min), and `concurrency` cancels superseded runs on PRs while letting `push` to `main` runs finish.

## Current State vs Next Milestones (`M1a` → `M1b` / `M2`)

Right now (`M1a` skeleton), every `_ci-<team>.yml` checks only whether project files exist in its folder (such as `backend/*.sln`, `ai/pyproject.toml`, `pubspec.yaml`, `.tf` files, or non-comment lines in `infra/docker-compose.yml`) and exits `0` with a `::notice::` when a folder has not merged code yet.

On a PR, GitHub checks out the **PR merge commit** (not `main`), so as soon as a team adds project files on their branch, CI detects them automatically.

### How to add real checks to a team (`M1b`+)
1. Open **only** `.github/workflows/_ci-<team>.yml`.
2. Replace the presence-check notice with the team's pinned runtime setup, dependency cache, linter, and tests (keeping the job name `Check` or updating docs if split).
3. If the new steps need additional token permissions (for example `pull-requests: write` to post PR comments or `id-token: write` for AWS OIDC), grant them on both the caller job in `.github/workflows/ci.yml` **and** inside `_ci-<team>.yml`.
4. Pin every newly added action to a full 40-character commit SHA and pass any dynamic values through `env:`.

## Repository Code Ownership (`CODEOWNERS`)

[`.github/CODEOWNERS`](../.github/CODEOWNERS) maps each folder to its team handles (all verified repo collaborators with write access). Each team folder lists all active members rather than a single person so PR authors never get blocked waiting for themselves (GitHub does not allow self-approval for CODEOWNERS):

- `/backend/` → Backend team
- `/mobile/` → Flutter Mobile team
- `/ai/` → AI / FastAPI team
- `/infra/`, `/.github/` → DevOps team (`@mohamed0s @TassneemAmer`)
- `/docs/api/` → Backend + AI teams
- `/frontend/`, `/design/` → Unassigned (commented out so GitHub does not warn on placeholders; falls back to `* @mohamed0s`)
