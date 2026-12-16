# Tire Production Scheduler

A web application that lets production planners at a single-plant tire manufacturer maintain master data, schedule production lots on machines without rule conflicts, track shop-floor lot progress, and monitor due, overdue, unscheduled, conflicted, and down-machine status in one place.

- **Live demo:** https://tire-scheduler.onrender.com (demo credentials, cold-start notes, and reset steps in [GUIDE.md](GUIDE.md))
- **Stack:** .NET 10 (LTS) ASP.NET Core Web API, EF Core with PostgreSQL, and React with TypeScript (Vite), deployed as a single Docker web service on Render with Neon PostgreSQL.

## Documentation

- [REQUIREMENTS.md](REQUIREMENTS.md) — goal, Non-Goals, core scheduling rules, and delivered v1 acceptance criteria.
- [GUIDE.md](GUIDE.md) — local setup, environment variables, synthetic plant loader, live demo deployment/reset steps, and developer tooling.
- [backend/openapi/tire-scheduler-v1.json](backend/openapi/tire-scheduler-v1.json) — generated OpenAPI contract for `/api/v1`.

## Running and Verifying

- **Run locally:** See [GUIDE.md](GUIDE.md) (PostgreSQL via `docker compose up -d --wait`, `dotnet run --project backend/src/TireScheduler.Api`, and `npm run dev` in `frontend/`).
- **Verify backend** (requires .NET 10 SDK and Docker for Testcontainers):
  ```bash
  dotnet build backend
  dotnet test --solution backend/TireScheduler.slnx
  ```
- **Verify frontend** (from `frontend/`):
  ```bash
  npm run typecheck && npm run lint && npm test && npm run build
  ```
- **End-to-end smoke test:** `npm run test:e2e` in `frontend/` against a running API seeded with the `small` plant preset (see `.github/workflows/ci.yml`).
