# AGENTS.md

## Project
- **What:** Single-plant tire production scheduler built with .NET 10 (ASP.NET Core Web API, EF Core, PostgreSQL) and React/TypeScript (Vite, Playwright).
- **Play:** `./play` (starts PostgreSQL via `docker compose`, backend API on `http://localhost:5080`, and frontend dev server on `http://localhost:5173`; see `GUIDE.md` for manual setup and seeding).
- **Verify:** `./verify` (runs `dotnet build`/`test` and frontend `typecheck`, `lint`, `test`, `build`; pass `--e2e` to also run Playwright smoke tests against an ephemeral PostgreSQL container). Requires .NET 10 SDK, Node 24+, and Docker.
- **Diagrams:** Deferred until v2 (`backend/tests/TireScheduler.Architecture.Tests` currently enforces module boundaries).
- **X-Ray:** `./xray` (codebase map, orphan files, unused exports/CSS, size/coupling hotspots, and stale-doc hygiene; pass `--strict` for non-zero exit on dead code).
- **Layout:** `backend/src/` (`TireScheduler.Api` modules & queries, `TireScheduler.Engine`, `TireScheduler.PlantGenerator`, `TireScheduler.PlantLoader`), `backend/tests/`, `backend/openapi/tire-scheduler-v1.json`, `frontend/src/` (React SPA & generated API client), `frontend/e2e/`, `REQUIREMENTS.md` (spec + Non-Goals), `GUIDE.md` (setup, config, plant loader & live deploy).

## Engineering Rules
- **Challenge the premise:** Before non-trivial work, challenge the premise first: if it looks flawed or unnecessary, push back and discuss it before proposing solutions.
- **Simpler path:** Once the premise holds, check for a simpler or better option before committing to the proposed approach.
- **Scope:** Follow `REQUIREMENTS.md` (including Non-Goals). Never add unrequested features or behavior.
- **Verification:** Test only observable behavior and invariants, never internal implementation or internal mocks. Any solution that satisfies the behavior must pass the same tests. Whenever a slice touches timers, state machines, or concurrency/networking, add a deterministic-seed fuzz/chaos test exercising those invariants.
- **Test integrity:** Never weaken, skip, or delete an existing passing test to make code pass. If an existing test looks wrong, stop and escalate.
- **Root-cause fixes:** Reproduce bugs first, then fix the underlying cause, never the symptom. If the root cause sits outside current scope or design, stop and escalate instead of working around it.
- **Done gate:** Run the `Verify` command above and report actual output confirming exit `0` before declaring work done. If a missing tool or environment blocks verification, report `BLOCKED`, never `PASS`.

## Slice Workflow
- **One slice at a time:** Build only the single slice I pick—never implement multiple slices or all of `REQUIREMENTS.md` in one pass. Track completed items with `- [ ]` / `- [x]` in `REQUIREMENTS.md` (never check off partial items).
- **Adversarial verify:** Before handing a completed slice to me for playtesting (after delivered items are `[x]` and `Verify` exits `0`), follow `.agents/skills/adversarial-verify/SKILL.md`.
- **Commit gates:** When I approve updated `REQUIREMENTS.md`, commit and stop. When I approve a playtested slice, run the `Diagrams` command above, commit, and stop.
