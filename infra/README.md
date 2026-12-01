# Infra / DevOps

**Owner:** DevOps

You own everything about building, testing, and deploying the project.
This README is your starting brief. **There is no infra code in the repo yet; creating it is your job.**

## Environments & Deployments

| Environment | Setup | Trigger / Lifetime | Purpose |
| ----------- | ----- | ------------------ | ------- |
| **Dev (VPS)** | Docker Compose | Auto-deployed on every merge to `main`. Permanent. | Teams test against the latest merged code. |
| **Staging (Cluster)** | Kubernetes (Terraform + Helm + ArgoCD) | Triggered by Release Candidate tag (`v*-rc.*`). Temporary (destroyed after QA). | QA conducts tests on a live cluster without draining cloud credits. |
| **Prod** | Official GitHub Release | Promoted from staging once QA signs off (`v*` tag). | Tagged images & GitHub release. (Not hosted on a separate live server). |

> [!IMPORTANT]
> - Dev is permanent on the VPS via Docker Compose.
> - Staging on Kubernetes is temporary: spin up for testing, verify, and destroy once QA finishes.
> - Both environments run the **same Docker images**: build once, deploy anywhere.

## Suggested layout

```
infra/
├── docker-compose.yml   # Dev deployment on VPS (and local dev)
├── terraform/           # provisions / destroys the staging Kubernetes cluster
├── helm/                # one chart per service (backend, ai, frontend)
└── argocd/              # ArgoCD Applications pointing at the Helm charts
```

## What each team gives you

| Service  | Port in container | Health endpoint | Notes                                               |
| -------- | ----------------- | --------------- | --------------------------------------------------- |
| backend  | 8080              | `GET /health`   | needs Postgres connection string + `AI_SERVICE_URL` |
| ai       | 8000              | `GET /health`   | needs `GEMINI_API_KEY`                              |
| frontend | 80 (nginx)        | `/`             | static Flutter web build                            |
| postgres | 5432              | n/a             | official image                                      |

Settings reach services through **environment variables** (see each team's README). Teams write the code;
you help them write the `Dockerfile` in their own folder (open a PR in their folder and tag them).

## Docs & Decisions

- [CI Pipeline Guide](../docs/ci.md) — how `.github/workflows/ci.yml` + `_ci-*.yml` work and how to add checks per team.
- [ADR-0001: Modular CI Orchestrator and Single Required Gate](../docs/adr/0001-modular-ci-and-single-gate.md)
- [ADR-0002: Backend Containerization and Temporary Dev Preview Hosting](../docs/adr/0002-backend-containerization-and-temp-preview.md)

## Your TODO (in this order)

1. [ ] **GitHub settings** - apply the checklist at the bottom of [docs/branching.md](../docs/branching.md)
       (protect `main`, require the `CI passed` check once run, create `dev`/`staging` environments, protect `v*` tags).
2. [x] **CI workflow (`M1a` skeleton)** - modular orchestrator ([`ci.yml`](../.github/workflows/ci.yml)) + 6 per-team reusable workflows (`_ci-*.yml`).
3. [ ] **Dockerfiles** - one per service, in the service's folder (`backend/` in progress via PR #3).
4. [ ] **Compose file** - the full stack on one machine; used for Dev on the VPS and local development.
5. [ ] **Dev pipeline** - on merge to `main`: build images, tag with commit SHA, push to GHCR, deploy to VPS (Dev).
6. [ ] **Staging pipeline** - on tag `v*-rc.*`: spin up temporary K8s cluster (Terraform), deploy Helm charts via ArgoCD for QA testing.
7. [ ] **Release promotion** - on QA approval: push final release tag `v*`, create GitHub Release, and destroy the staging cluster.

## CI spec (what the PR check must do)

See [docs/ci.md](../docs/ci.md) for the full modular architecture and guide. Core rules enforced by `.github/workflows/ci.yml`:

- Runs on every PR to `main`, and on `merge_group` / `push` to `main`.
- **Do not use workflow-level `paths:` filters.** A required check skipped by a path filter stays "pending"
  forever and blocks the PR. `changes` uses `dorny/paths-filter` inside the workflow so unaffected teams skip individually.
- Each team lane lives in its own reusable workflow (`.github/workflows/_ci-<team>.yml` via `on: workflow_call`), keeping `ci.yml` thin and avoiding merge conflicts as `M1b` / `M1c` / `M2` checks are added:
  - `backend/` → restore, build, test, build the Docker image
  - `frontend/` and `mobile/` → `flutter pub get`, `flutter analyze`, `flutter test` (+ `flutter build web` for frontend)
  - `ai/` → install requirements, lint (ruff), tests with **Gemini mocked** (CI has no API key), Docker build
- Folders with no project yet must **skip cleanly**, not fail.
- A final always-running job named `CI passed` that fails if `changes` failed or any team job failed/cancelled
  (`skipped` is OK). This is the only job set as "required" in branch protection.
- Once Dockerfiles exist: add a job that starts the whole stack and curls every `/health`. This is the
  pre-merge verification before code enters `main`.

## Rules

- Secrets: **GitHub Actions secrets / environment secrets** and the server's `.env`. Never in the repo.
  No secrets in Helm values either; use Kubernetes Secrets.
- Staging cluster must be destroyed after QA completes to conserve cloud credits.
