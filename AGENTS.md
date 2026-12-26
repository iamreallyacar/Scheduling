# AGENTS.md

## Project
- **What:** Single-plant tire production scheduler built with .NET 10 (ASP.NET Core Web API, EF Core, PostgreSQL) and React/TypeScript (Vite, Playwright).
- **Play:** `./play` (starts PostgreSQL via `docker compose`, backend API on `http://localhost:5080`, and frontend dev server on `http://localhost:5173`; see `GUIDE.md` for manual setup and seeding).
- **Verify:** `./verify` (runs `dotnet build`/`test` and frontend `typecheck`, `lint`, `test`, `build`; pass `--e2e` to also run Playwright smoke tests against an ephemeral PostgreSQL container). Requires .NET 10 SDK, Node 24+, and Docker.
- **Diagrams:** `./diagrams` (generates Mermaid architecture diagrams in `DIAGRAMS.md` from source; pass `--check` to fail if out of date or `--stdout` to print. `backend/tests/TireScheduler.Architecture.Tests` enforces module boundaries).
- **X-Ray:** `./xray` (codebase map, orphan files, unused exports/CSS, size/coupling hotspots, and stale-doc hygiene; pass `--strict` for non-zero exit on dead code).
- **Layout:** `backend/src/` (`TireScheduler.Api` modules & queries, `TireScheduler.Engine`, `TireScheduler.PlantGenerator`, `TireScheduler.PlantLoader`), `backend/tests/`, `backend/openapi/tire-scheduler-v1.json`, `frontend/src/` (React SPA & generated API client), `frontend/e2e/`, `REQUIREMENTS.md` (spec + Non-Goals), `GUIDE.md` (setup, config, plant loader & live deploy).

## Engineering Rules
- **Challenge the premise:** Before non-trivial work, challenge the premise first: if it looks flawed or unnecessary, push back and discuss it before proposing solutions.
- **Simpler path:** Once the premise holds, check for a simpler or better option before committing to the proposed approach.
- **Scope:** Implement only what `REQUIREMENTS.md` specifies, respecting its Non-Goals.
- **Black-box verification:** Test exclusively through public boundaries (UI, HTTP/SSE/CLI, or a declared public domain contract), asserting observable behavior and domain invariants so any compliant implementation passes. Place tests outside internal source trees and test public contracts rather than private helpers or sub-components. When a slice touches timers, state machines, or concurrency/networking, add a deterministic-seed fuzz/chaos test exercising those invariants.
- **Test integrity:** Keep existing passing tests intact; escalate if one looks wrong. Remove legacy white-box tests only in a dedicated test-cleanup session after passing public-boundary tests cover the same requirements.
- **Root-cause fixes:** Reproduce bugs first with a failing black-box test, then fix the root cause; escalate if it sits outside current scope or design.
- **Tight loop & Done gate:** Iterate with targeted checks and tests while coding or fixing; run the full `Verify` command once at the end and report actual output confirming exit `0`. Report `BLOCKED` (never `PASS`) if a missing tool or environment prevents verification.

## Slice Workflow
- **Specified slices only:** Build only the slice(s) I specify from `REQUIREMENTS.md` (`Active Version`), checking off `[x]` only when completely done.
- **Commit gates:** Commit and stop after I approve updated `REQUIREMENTS.md`. After I approve playtested slice(s), run `Diagrams`, commit, and stop.
