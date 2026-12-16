# Guide

## Local setup

Requires the .NET 10 SDK with the ASP.NET Core runtime, Node.js 24 or later, and Docker with Compose. On Arch-based systems, the ASP.NET Core runtime is a separate package (`aspnet-runtime`, `aspnet-targeting-pack`).

From the repository root:

```bash
cp .env.example .env                      # choose a password in .env
docker compose up -d --wait               # PostgreSQL
export ConnectionStrings__Scheduler="Host=localhost;Port=5432;Database=tire_scheduler;Username=tire_scheduler;Password=<your password>"
export Auth__FirstAdmin__Email="<your email>" Auth__FirstAdmin__Password="<a password>"   # needed only while no user exists
dotnet run --project backend/src/TireScheduler.Api    # API on http://localhost:5080
cd frontend && npm install && npm run dev            # app on http://localhost:5173, /api proxied to the API
```

`GET /api/v1/health/live` answers when the API runs; `GET /api/v1/health/ready` also checks the database.

The API creates and updates its database tables on startup. On the first start it also creates the first Admin from the `Auth__FirstAdmin__` variables; sign in at `http://localhost:5173`. Passwords need at least 6 characters with an upper-case letter, a lower-case letter, a digit, and a symbol.

## Configuration

Settings are read from environment variables (or `dotnet user-secrets` for the API in development). Never commit secrets.

| Variable | Read by | Meaning |
|---|---|---|
| `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` | `compose.yaml`, from `.env` | Database name, user, and password of the local PostgreSQL container. Required. |
| `POSTGRES_PORT` | `compose.yaml`, from `.env` | Host port for PostgreSQL. Default `5432`. |
| `ConnectionStrings__Scheduler` | API | PostgreSQL connection string. Required; startup fails if missing. |
| `Auth__FirstAdmin__Email`, `Auth__FirstAdmin__Password` | API | Sign-in of the first Admin, created at startup while no user exists. Required when empty, ignored afterwards. |
| `Auth__Lockout__MaxFailedAttempts`, `Auth__Lockout__Minutes` | API | Consecutive failed sign-ins before lockout and lockout duration. Default `5` and `15` (`appsettings.json`). |
| `Auth__SessionHours` | API | Idle session expiry in hours. Default `12`. |
| `Plant__TimeZone` | API | IANA time zone ID of the plant (e.g. `Europe/Berlin`). Required; validated at startup. Set to `Europe/Berlin` in `appsettings.Development.json` only. |
| `Scheduling__SearchHorizonDays` | API | Days ahead searched by earliest-slot and ASAP proposals. Default `90` (`appsettings.json`); must be > 0. |
| `Security__CookiesRequireHttps` | API | Marks session and anti-forgery cookies HTTPS-only. Default `true`; `false` only in `appsettings.Development.json`. Behind a TLS-terminating proxy, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`. |
| `ASPNETCORE_ENVIRONMENT` | API | `Production` on Render (disables OpenAPI endpoint and development settings). Default `Production`. |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | API | `true` behind Render so the API sees the original HTTPS scheme. |
| `ASPNETCORE_HTTP_PORTS` | API | Container listening port (`10000` on Render). |
| `PlantLoader__Email`, `PlantLoader__Password` | Plant loader | Admin credentials used by the loader. |
| `PlantLoader__RequestTimeoutSeconds` | Plant loader | Per-request timeout in seconds (1 to 2147483). Default `300`. |
| `API_PROXY_TARGET` | Frontend dev server | API origin for the `/api` proxy. Set in `frontend/.env.development`. |

## Load a generated plant

Demo and benchmark data come from the deterministic synthetic plant generator. With the API running and the plant empty (no resource types, products, or orders):

```bash
export PlantLoader__Email="<admin email>" PlantLoader__Password="<admin password>"
dotnet run --project backend/src/TireScheduler.PlantLoader -- --preset plant --seed 7
```

- `--preset` (required): `small` (4 machines, 3 products), `plant` (20 machines, 40 products, 8 weeks of orders), or `stress` (25 machines, 2 weeks, overloaded).
- `--seed` (default `1`): deterministic seed.
- `--start` (default Monday of the current UTC week): horizon start date (`yyyy-MM-dd`).
- `--api` (default `http://localhost:5080`): target API URL.
- `--schedule`: after loading master data and orders, commits ASAP proposals earliest-due-date first from the start of the horizon (unplaceable orders stay unplaced and are listed).
- Exit codes: `0` loaded; `1` API rejection, timeout, non-JSON response, or non-empty plant; `2` invalid CLI arguments or settings. A partial failure leaves rows already written, so re-run against a fresh database.

## Live demo

- **URL:** https://tire-scheduler.onrender.com
- **Demo account:** `admin@example.com` / `AVerySecurePassword_999` (demo data only).
- **Cold starts:** Hosted on Render free Docker tier + Neon free PostgreSQL (Singapore). Idle services sleep, so the first request after a pause can take up to a minute.

### Live deployment & reset steps

1. **Neon:** Create a free project in Singapore (`neondb`), disable connection pooling for the direct string, and format as `Host=...;Port=5432;Database=neondb;Username=neondb_owner;Password=...;SSL Mode=Require;Channel Binding=Require`.
2. **Render:** Deploy a Docker web service from `iamreallyacar/Scheduling` (`main`, Singapore, health check `/api/v1/health/live`) with the required environment variables above. The API applies EF Core migrations at startup and listens on port `10000` (run a single instance while startup migrations are enabled).
3. **Seed:** Export `PlantLoader__Email` and `PlantLoader__Password` (kept locally in gitignored `.env.live`) and run:
   ```bash
   dotnet run --project backend/src/TireScheduler.PlantLoader -- --api https://tire-scheduler.onrender.com --preset plant --seed 7 --start 2026-11-30 --schedule
   ```
4. **Reset:** Stop the Render service, run `DROP SCHEMA IF EXISTS auth, master_data, orders, scheduling, progress CASCADE;` in Neon SQL Editor, start the service to recreate schemas and the first Admin, then seed again.

## Developer tooling

- **EF Core migrations:** Run `dotnet tool restore` once, then from `backend/`:
  ```bash
  ConnectionStrings__Scheduler="Host=localhost" dotnet ef migrations add <Name> --project src/TireScheduler.Api --context <Module>DbContext --output-dir Modules/<Module>/Migrations
  ```
- **OpenAPI & generated frontend client:** After an intended API contract change, run backend tests once with `UPDATE_OPENAPI=1` to rewrite `backend/openapi/tire-scheduler-v1.json`, then run `npm run generate:api` in `frontend/`.
- **Local HTTP cookies:** `appsettings.Development.json` sets `Security:CookiesRequireHttps` to `false` for localhost development.
- **TypeScript & overrides:** `frontend/package.json` stays on TypeScript 6.0 until `typescript-eslint` supports 7, and pins `minimatch` (`>=11.0.1`) and `js-yaml` (`>=4.3.2`) for dependency advisories.
