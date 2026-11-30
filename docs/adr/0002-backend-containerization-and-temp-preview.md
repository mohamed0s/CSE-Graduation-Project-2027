# ADR-0002: Backend Containerization and Temporary Dev Preview Hosting

- **Status:** Proposed
- **Date:** 2026-11-30
- **Area:** Backend Runtime & Temporary Dev Hosting (`backend/`, `infra/`)

## Context

The Flutter mobile team needed a live HTTPS backend endpoint (`GET /health`, auth endpoints under `/api/v1/auth/*`) immediately to integrate authentication before the permanent Terraform-provisioned AWS `dev` stack (`M2`/`M3a`) is built. Meanwhile, the `.NET 10` backend relies on `Npgsql` + `NetTopologySuite` (`PostGIS` + `btree_gist` extensions) and EF Core migrations (`InitialSchema`).

## Decision

1. **Multi-stage `.NET 10` Dockerfile (`backend/Dockerfile`) with three targets:**
   - `build`: layer-cached `dotnet tool restore` (`dotnet-ef`) and `dotnet restore`, builds `Backend.Api`, and generates a self-contained `/out/efbundle` migration executable.
   - `migrator`: runs `/app/efbundle` as non-root (`1654:1654`) in a dedicated one-off init container before the API starts (`depends_on: migrate: condition: service_completed_successfully`).
   - `runtime`: minimal `aspnet:10.0` runtime (with `curl` for container `HEALTHCHECK` on `http://127.0.0.1:8080/health`), listening on port `8080` as non-root (`1654:1654`). Base images and PostGIS (`postgis/postgis:16-3.4`) are pinned by SHA-256 digest.
2. **Temporary manual HTTPS preview (`api.webdeps.me`):** Run the Docker Compose stack manually behind Nginx + Cloudflare TLS (single-level subdomain `api.webdeps.me`, because free Cloudflare Universal SSL and `*.webdeps.me` Origin certificates do not cover multi-level subdomains) on an existing compute node strictly until `M3a` provisions the dedicated `dev` EC2 instance via Terraform.

## Alternatives Considered

- **Run EF Core `Database.Migrate()` inside `Backend.Api` startup:** Couples schema changes to every API replica/restart and causes race conditions when scaling. A separate `migrator` target also prepares cleanly for a Kubernetes/ArgoCD `PreSync` hook later (`M4c-2`).
- **Scheduled start/stop Lambda on AWS Lightsail:** Rejected because Lightsail charges flat monthly rates even while stopped; timed compute shutdown saves money only on EC2 instances (`M3a-3`).
- **Rewrite for AWS serverless (Lambda + serverless DB):** Rejected because PostGIS spatial extensions and keeping the app stack cloud-agnostic via standard containers/Compose are hard requirements.

## Consequences

- Mobile and frontend teams can integrate against a live HTTPS API immediately without changing code paths when traffic moves to the Terraform-managed `dev` EC2 box.
- The temporary host is strictly manual and must never be wired into CI/CD or SSM `gha-deploy-dev`; CI deployment starts only after `M2`/`M3a` provision a dedicated `dev` instance.

## References

- [PR #3 — Backend Dockerfile & PostGIS Compose](https://github.com/mohamed0s/CSE-Graduation-Project-2027/pull/3)
- [Infra README](../../infra/README.md)
