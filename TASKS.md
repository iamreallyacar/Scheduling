# Tasks

## Milestones

Version 1 (M1 to M5) delivers the 26 P0 features of [features.md](REQUIREMENTS/features.md) and is live. M6 hardens and polishes v1 before new feature work begins.

| Milestone | Outcome | Features |
|---|---|---|
| M1 Foundation | Planner signs in and maintains machines and products | F-AUTH-1, F-AUTH-2, F-NFR-1, F-NFR-2, F-MD-1, F-MD-2 |
| M2 Orders | Planner enters orders and gets operations and lots generated from the product routing | F-MD-3, F-MD-5, F-ORD-1, F-ORD-2, F-ORD-3, F-ORD-4, F-ORD-5 |
| M3 Scheduling | Planner places lots on machines and is blocked from conflicts, broken stage dependencies and unavailable machines | F-SCH-7, F-SCH-1, F-SCH-2, F-SCH-5, F-SCH-6, F-SCH-4, F-MNT-1, F-MNT-2 |
| M4 Assisted scheduling | Planner gets earliest-slot suggestions and schedules a whole order in one step | F-SCH-11, F-SCH-16 |
| M5 Execution | Planner records lot progress and sees a dashboard of due, overdue, unscheduled and conflicted work | F-PRG-1, F-PRG-2, F-RPT-1 |
| M6 Polish and hardening | Close remaining v1 bugs, add CI and Playwright smoke tests, and verify stress-scale performance | F-NFR-5 |

## Handover

Handover for a new session. Updated at the end of every session; last updated 2026-12-01, after completing Milestone 6 (M6-1 to M6-7). It holds only what the task rows, criteria and decisions do not say.

- State: version 1 (M1 to M5, all 26 P0 features, maintenance and live deploy) and Milestone 6 (M6-1 to M6-7: polish, CI, Playwright smoke test, `F-NFR-5` stress benchmark) are Done. Live demo at https://tire-scheduler.onrender.com (setup, demo account and reset steps in [GUIDE.md](GUIDE.md) section "Live demo"; hosting details in [ARCHITECTURE.md](ARCHITECTURE.md) section "Hosting" and DEC-71). Live plant is preset `plant`, seed 7, start 2026-11-30 (320 orders, 1280 placed lots, 0 unscheduled, 0 conflicted). DEC-66 to DEC-71 were accepted.
- Next task: none in M1 to M6; ready to plan v1.x (P1) work from [BACKLOG.md](REQUIREMENTS/BACKLOG.md) and [features.md](REQUIREMENTS/features.md).
- Implementation notes: a progress write checks its fields before looking up the lot, as a placement does, so an unknown lot with bad times answers 400 rather than 404; `ProgressRules.CanRecordProgress` lives in `Modules/Scheduling` because `ModuleDependencyTests` do not let Progress use the engine; `START_GRID_STEP_SECONDS` (900) is a frontend-only constant (A2); from a page far past the end, the order list steps back one page at a time; the plant loader request timeout defaults to 300 seconds (AC-227); CI runs docs, backend, frontend and Playwright E2E in `.github/workflows/ci.yml`; stress-scale timings (`F-NFR-5`) are recorded in [TESTING.md](TESTING.md) section "Stress benchmark".
- Open questions: BQ1 to BQ5 in the Open table of [decisions.md](REQUIREMENTS/decisions.md) wait for the business; the docs follow the stated assumptions until it replies.
- Patterns to copy: `Modules/Orders` for a full module (context, register, reader, endpoints, ports) with tests in `TireScheduler.Api.Tests/Orders` and builders in `TestData` (DEC-38, DEC-53); `Modules/Progress` for locking another module's row through a port; `Queries/Dashboard` for a composite read; `frontend/src/orders` for a paged list with URL filters and detail page; `frontend/src/calendar` and `frontend/src/routing` for save-as-a-whole rows.
- Conventions reminder: frontend reads/writes register keys in `queryKeys.ts` and come from `npm run generate:api` (DEC-36, DEC-37); button-triggered reads are queries (DEC-58); forms use `FormPanel` (DEC-57); typed times use `usePlantTimeZone` and `plantClock.ts` (DEC-40); pages check server-derived `actions` flags (DEC-70); backend tests use `ProblemAssert.ErrorFields`, `HeldRowLock` and `ChangeWhileHeldAsync` ([TESTING.md](TESTING.md) sections "Fixtures and helpers" and "Pitfalls").
- Local setup: [GUIDE.md](GUIDE.md). Documentation layout: [CLAUDE.md](CLAUDE.md) section DIRECTORY.

## Task list

Status values: Todo, Doing, Done. Update this file when a task changes state. Feature IDs refer to [features.md](REQUIREMENTS/features.md). Completed v1 tasks are kept as one-line summaries because decisions, criteria and tests refer to their IDs; full history is in git.

### Completed planning

Design revision (D, 2026-11-04) and preparation (P, 2026-11-04 to 2026-11-10).

| ID | Summary | Status |
|---|---|---|
| D1 | Domain model: Operation and Lot replace Job, resources with calendars, cycle-based durations | Done |
| D2 | Domain model: Unavailability replaces machine status, stage dependencies with lag | Done |
| D3 | Domain model: schedule versions; rules R1-R8, worked examples and lifecycles rewritten | Done |
| D4 | `ARCHITECTURE.md` follows D1-D3 | Done |
| D5 | `features.md`: earliest slot and ASAP to P0, CSV import and export to P1, maintenance features merged | Done |
| D6 | `TASKS.md`: synthetic plant generator, M1-M4 updated | Done |
| D7 | `decisions.md` created | Done |
| D8 | Consistency pass across all documents | Done |
| P1 | Domain-model questions answered: Late as a derived flag, A1-A3, A6 | Done |
| P2 | `features.md` updated for the P1 outcome | Done |
| P3 | `ARCHITECTURE.md` written | Done |
| P4 | Open and proposed decisions settled (DEC-16 to DEC-23) | Done |
| P5 | Acceptance criteria for M1 and M2 features | Done |
| P6 | Acceptance criteria for rules R1-R8 and the engine search | Done |
| P8 | Wireframes for the three scheduling screens | Done |
| P9 | Repository scaffolded (backend, frontend, PostgreSQL, engine, test projects) | Done |
| P10 | `CLAUDE.md` filled in | Done |
| P11 | Milestones broken into vertical-slice tasks | Done |

### Implementation

Each task is a vertical slice: data, API, UI and tests together.

- Criteria column: acceptance criteria IDs or ranges ("AC-1 to AC-15") the task covers. "Write first" means add the criteria to [acceptance-criteria.md](REQUIREMENTS/acceptance-criteria.md) before writing code.
- WQ questions in [decisions.md](REQUIREMENTS/decisions.md) are settled by the task that names them.

### M1 Foundation

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M1-2 | Error handling baseline, validation filter, correlation id, OpenAPI and generated client | F-NFR-2 | AC-21, AC-22, AC-23, AC-25, AC-26 | P9 | Done |
| M1-1 | Identity cookie sign-in/out, roles/policies, first Admin, sign-in page and app shell | F-AUTH-1, F-AUTH-2 | AC-1 to AC-15, AC-138, AC-139 | M1-2 | Done |
| M1-3 | Resource types, machine register and plant default calendar migration | F-MD-1, F-NFR-1 | AC-16, AC-20, AC-24, AC-27 to AC-30, AC-40, AC-140, AC-141 | M1-1 | Done |
| M1-4 | Product register | F-MD-2 | AC-20, AC-24, AC-31 to AC-33 | M1-1 | Done |

### M2 Orders

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M2-1 | Product routing: stages, dependencies with lag, routing editor | F-MD-3 | AC-20, AC-33, AC-34 to AC-38, AC-142, AC-143 | M1-3, M1-4 | Done |
| M2-2 | Plant time zone setting, plant calendar shifts and holiday list | F-MD-5 | AC-24, AC-41 to AC-44, AC-144 | M1-3 | Done |
| M2-3 | Order CRUD and cancel with operation/lot generation and soft delete | F-ORD-1, F-ORD-3, F-NFR-1 | AC-11, AC-17 to AC-20, AC-23, AC-24, AC-32, AC-39, AC-45 to AC-52, AC-61 to AC-64, AC-65, AC-68, AC-69, AC-145, AC-146 | M2-1 | Done |
| M2-4 | Derived order status and late flag in Queries (DEC-29) | F-ORD-2 | AC-53 to AC-57, AC-146, AC-147, AC-148 | M2-3 | Done |
| M2-5 | Order list with search, filter and sort | F-ORD-4 | AC-65 to AC-69, AC-149, AC-150 | M2-4 | Done |
| M2-6 | Order detail view with operations and lots | F-ORD-5 | AC-70 | M2-4 | Done |
| M2-7 | Synthetic plant generator core and HTTP API loader (see below) | none | AC-151 to AC-160 | M2-2, M2-3 | Done |
| M2-8 | Maintenance (AUDIT.md item 1): shared request transaction and EF row locks (DEC-33) | F-NFR-1 | AC-161, AC-162 | M2-3 | Done |
| M2-9 | Maintenance (AUDIT.md item 2): named required API records and single order mapping (DEC-34) | F-ORD-2, F-ORD-5 | none | M2-6 | Done |
| M2-10 | Maintenance (AUDIT.md item 3): group-level request validation filter and test (DEC-35) | F-NFR-2 | AC-163 | M1-2 | Done |
| M2-11 | Maintenance (AUDIT.md item 4): central query keys and cache invalidation (DEC-36) | F-NFR-1 | AC-164 | M2-6 | Done |
| M2-12 | Maintenance (AUDIT.md item 5): OpenAPI-generated frontend endpoint functions (DEC-37) | F-NFR-1 | AC-165 | M2-11 | Done |
| M2-13 | Maintenance (AUDIT.md item 6): shared API `TestData` builders per module (DEC-38) | none | none | M2-12 | Done |

### M2-7 synthetic plant generator

Deterministic generator building consistent plants for demos, property tests and `F-NFR-5` benchmarks, split into a pure core and an API loader (DEC-32) that never runs on production startup (`ARCHITECTURE.md` section "Persistence rules").

- Parameters: machines per type, products, routing shape (stages, lags, cycle times, units per cycle), shifts/holidays, orders per week, quantity/due-date/rush distributions, downtime frequency and horizon.
- Presets: `small` (4 machines, tests), `plant` (~20 machines, ~40 products, 3 shifts), `stress` (25 machines x 2 weeks, overloaded for `F-NFR-5`).
- Live scheduling via `ScheduleOrderAsap` was added in M4-5 (DEC-61).

### M3 Scheduling

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M3-1 | Scheduling engine: `ComputeEnd`, `Validate` (R1-R8), `FindConflicts` and DST tests | F-SCH-4, F-SCH-5, F-SCH-6 | AC-73 to AC-76, AC-78 to AC-81, AC-84 to AC-108, AC-110 to AC-114 | P9 | Done |
| M3-2 | Machine unavailabilities, derived machine status and loader downtime writes | F-MNT-1, F-MNT-2 | AC-11, AC-20, AC-157, AC-166 to AC-173 | M1-3 | Done |
| M3-3 | Unscheduled-lots queue on the schedule page | F-SCH-7 | AC-174, AC-175 | M2-3 | Done |
| M3-4 | Place, move and remove lots via form with locking and 422 violations (WQ1) | F-SCH-1, F-SCH-4, F-SCH-5 | AC-19, AC-20, AC-29, AC-49, AC-50, AC-58, AC-71, AC-74, AC-75, AC-77, AC-78, AC-82, AC-83, AC-84, AC-89, AC-102, AC-109, AC-111 to AC-114, AC-174, AC-176 to AC-181 | M2-2, M3-1, M3-2, M3-3 | Done |
| M3-5 | Conflicts endpoint, planned-end recompute on calendar/holiday edits, drop exclusion constraint (DEC-43) | F-SCH-4 | AC-76, AC-83, AC-88, AC-107, AC-108, AC-182 to AC-184 | M3-4 | Done |
| M3-6 | Read-only timeline view with conflict flags (WQ3) | F-SCH-2 | AC-185 to AC-191 | M3-5 | Done |
| M3-7 | Maintenance (AUDIT.md item 7): indexed snapshot placement context in engine (DEC-47) | F-SCH-5 | none | M3-1 | Done |
| M3-8 | Maintenance (AUDIT.md item 8): unified scoped snapshot loader (DEC-48) | F-SCH-4 | none | M3-5 | Done |
| M3-9 | Maintenance (AUDIT.md item 10): single calendar conversion and timeline working periods (DEC-49) | F-SCH-2 | none | M3-8 | Done |
| M3-10 | Maintenance (AUDIT.md item 9): scoped lot-context and machine-name read ports (DEC-50) | F-SCH-2, F-SCH-4 | none | M3-6 | Done |
| M3-11 | Maintenance (AUDIT.md item 11): filter timeline on schedule page so chart is reusable (DEC-51) | F-SCH-2 | none | M3-6 | Done |
| M3-12 | Maintenance (AUDIT.md item 16): treat unloaded conflict list as unknown, not empty (DEC-52) | F-SCH-2 | AC-192 | M3-11 | Done |
| M3-13 | Maintenance (AUDIT.md items 13, 18, 22): shared API test fixture, readers, plant constants and fakes (DEC-53) | none | none | M3-6 | Done |
| M3-14 | Maintenance (AUDIT.md items 17, 20): single whole-minute check and rule-from-code helper (DEC-54) | F-NFR-2, F-SCH-5 | none | M3-5 | Done |
| M3-15 | Maintenance (AUDIT.md items 23-25): shared frontend constants/test helpers and cast comment | none | none | M3-6 | Done |
| M3-16 | Maintenance (AUDIT.md item 26): `check_docs.py` checks criteria for every started milestone | none | none | M3-6 | Done |

### M4 Assisted scheduling

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M4-1 | Engine `EarliestSlot` with property tests and shared `PlantSnapshot` (AUDIT.md item 19) | F-SCH-11 | AC-115 to AC-124, AC-193 | M3-1, M2-7, M3-7 | Done |
| M4-2 | Earliest-slot API and placement form suggestion; timeline hook and `FormPanel` (AUDIT.md items 12, 15) | F-SCH-11 | AC-122, AC-125, AC-126, AC-194 to AC-198 | M4-1, M3-4, M3-8, M3-14 | Done |
| M4-3 | Engine `ScheduleOrderAsap` | F-SCH-16 | AC-127 to AC-131 | M4-1 | Done |
| M4-4 | Whole-order proposal/commit API, review screen (WQ2) and single time-zone read (AUDIT.md item 14) | F-SCH-16 | AC-131 to AC-137, AC-199 to AC-202 | M4-3, M3-6, M2-6, M3-9, M3-10, M3-11 | Done |
| M4-5 | Plant loader `--schedule` option and engine-based load sum (AUDIT.md item 21) | none | AC-203 to AC-205 | M4-4, M2-7 | Done |

### M5 Execution

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M5-1 | Record lot actual start/end; In Progress, Completed and Running statuses (DEC-62, DEC-63) | F-PRG-1, F-MNT-2 | AC-11, AC-19, AC-49, AC-50, AC-51, AC-59, AC-60, AC-72 (actuals), AC-112, AC-113, AC-182, AC-183, AC-206 to AC-214 | M3-4 | Done |
| M5-2 | Order progress percentage derived from lot completion (DEC-64) | F-PRG-2 | AC-72 (progress), AC-215 to AC-217 | M5-1 | Done |
| M5-3 | Planner dashboard: overdue, due soon, queue/conflict counts, machines down (DEC-65) | F-RPT-1 | AC-218 to AC-221 | M5-2, M3-5, M3-3, M3-10 | Done |

### Maintenance after M5

Third audit fixes (AUDIT.md items 27 to 44).

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M5-4 | Maintenance (AUDIT.md item 27): discover module folders automatically in `ModuleDependencyTests` | none | none | M5-3 | Done |
| M5-5 | Maintenance (AUDIT.md item 32): shared `ProblemAssert.ErrorFields` helper | none | none | M5-3 | Done |
| M5-6 | Lock tests (AUDIT.md item 36): `HeldRowLock` tests for existing order, placement, proposal and calendar locks | F-NFR-1, F-SCH-1, F-SCH-16 | AC-19, AC-49, AC-51, AC-89, AC-134, AC-182 | M5-5 | Done |
| M5-7 | Product and machine type row locks on writes and deletes (AUDIT.md item 35, DEC-66) | F-MD-1, F-MD-2, F-MD-3, F-ORD-1, F-NFR-1 | AC-20, AC-222 | M5-6 | Done |
| M5-8 | Handle concurrent deletes in planned-end recompute and unavailability writes (AUDIT.md item 40) | F-MNT-1, F-MD-5 | AC-25, AC-169, AC-170, AC-182 | M5-6 | Done |
| M5-21 | Order cancel locks all resources before the order to prevent deadlocks (DEC-67) | F-ORD-1, F-MD-5, F-NFR-1 | AC-50, AC-223 | M5-8 | Done |
| M5-9 | Lock user row during sign-in for parallel lockout attempts (AUDIT.md item 37, DEC-68) | F-AUTH-1 | AC-3, AC-25, AC-224 | M5-5 | Done |
| M5-10 | Upper bounds on lot duration and routing stage count (AUDIT.md item 39, WQ5, DEC-69) | F-MD-3, F-ORD-1, F-NFR-2 | AC-145, AC-225 | M5-7 | Done |
| M5-11 | Maintenance (AUDIT.md items 29, 30): single response mappings and single ordered routing query | F-ORD-2, F-ORD-5, F-SCH-1, F-MD-3 | none | M5-7 | Done |
| M5-12 | Maintenance (AUDIT.md item 34): seed draw-order comment and shared `PlantSnapshot` calendar helpers | none | AC-151 | M5-3 | Done |
| M5-13 | Plant loader error handling, timeout setting and duplicate prefix rejection (AUDIT.md item 43) | none | AC-156, AC-159, AC-226, AC-227 | M5-12 | Done |
| M5-14 | Maintenance (AUDIT.md items 31, 33): strict priority select, typed zoom list, `useNow` for today | F-ORD-1, F-SCH-2 | none | M5-3 | Done |
| M5-15 | Parse time fields on submit/click with field errors and app error boundary (AUDIT.md item 38) | F-NFR-2, F-SCH-1, F-SCH-11, F-SCH-16, F-PRG-1, F-MNT-1 | AC-26, AC-228, AC-229 | M5-14 | Done |
| M5-16 | Preserve original UTC instant for untouched time fields across DST fallback (AUDIT.md item 42) | F-SCH-1, F-PRG-1, F-MNT-1 | AC-171, AC-212, AC-230 | M5-15 | Done |
| M5-17 | Empty-page message and pager for order list past its last page (AUDIT.md item 41) | F-ORD-4 | AC-150, AC-231 | M5-14 | Done |
| M5-18 | Disable Commit and prompt to recalculate when proposal not-before changes (AUDIT.md item 44) | F-SCH-16 | AC-201, AC-202, AC-232 | M5-15 | Done |
| M5-19 | 15-minute step on placement start and not-before fields (AUDIT.md item 44, DEC-3, A2) | F-SCH-1, F-SCH-11, F-SCH-16 | AC-233 | M5-16 | Done |
| M5-20 | Server-derived `actions` flags on lot and order responses (AUDIT.md item 28, WQ6, DEC-70) | F-SCH-1, F-SCH-16, F-PRG-1 | AC-201, AC-212, AC-213, AC-234 to AC-237 | M5-11, M5-18 | Done |

### Deployment

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M5-22 | Record Render and Neon hosting decision and configuration (DEC-71) | none | none | M5-20 | Done |
| M5-23 | Multi-stage `Dockerfile`, `.dockerignore` and SPA fallback from API `wwwroot` | none | none | M5-22 | Done |
| M5-24 | Provision Neon database and Render web service and verify first HTTPS deploy | none | none | M5-23 | Done |
| M5-25 | Seed live demo with plant loader (`plant`, seed 7, `--schedule`) and smoke-test | none | none | M5-24 | Done |
| M5-26 | Document live demo, owner deployment/reset steps and hosting limits in `GUIDE.md` and `ARCHITECTURE.md` | none | none | M5-25 | Done |

### M6 Polish and hardening

Closes remaining v1 edge cases and adds automated CI, Playwright end-to-end smoke tests and stress-scale verification before new feature milestones begin.

| ID | Task | Features | Criteria | Depends on | Status |
|---|---|---|---|---|---|
| M6-1 | Write first. Lock the user row during sign-out so sign-out racing a sign-in attempt cannot answer 500 (same row lock as DEC-68); add a concurrency test | F-AUTH-1, F-NFR-1 | AC-25, AC-238 | M5-9 | Done |
| M6-2 | Write first. Show `stages`-level validation errors in the routing editor instead of only the problem `detail` (AC-35, AC-225), with a frontend test | F-MD-3, F-NFR-2 | AC-35, AC-225, AC-239 | M5-10 | Done |
| M6-3 | Write first. Make `/dashboard` the default start route after sign-in instead of `/machines`, updating the App route test and related docs | F-RPT-1 | AC-221, AC-240 | M5-3 | Done |
| M6-4 | Write first. Ensure pressing "Find earliest slot" again with the same inputs fetches a fresh answer instead of reusing an infinite-stale cache entry (`useEarliestSlot`), with a frontend test | F-SCH-11 | AC-196, AC-241 | M5-15 | Done |
| M6-5 | Add GitHub Actions CI running `scripts/check_docs.py`, backend build and tests (with Docker for Testcontainers) and frontend typecheck, lint, tests and build; update `TESTING.md` section "Known gaps" | none | none | M5-26 | Done |
| M6-6 | Add Playwright and the first end-to-end smoke flow (sign in, create order, schedule as soon as possible, see it on the timeline, record progress), wired into CI and documented in `TESTING.md` | none | none | M6-3, M6-5 | Done |
| M6-7 | Write first. Benchmark schedule and timeline performance against the `stress` preset (25 machines x 2 weeks) for `F-NFR-5`, document measured timings and fix any bottleneck above the target | F-NFR-5 | AC-242 | M5-26 | Done |
