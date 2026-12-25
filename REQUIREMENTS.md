# Requirements

## Goal
Give production planners at a single-plant tire manufacturer (roughly 15–25 machines across 3 shifts and ~40 tire models) one place to maintain master data, generate production lots from routings, build and check the live schedule without violating machine, maintenance, calendar, or stage-dependency rules, track shop-floor lot progress, and monitor due, overdue, unscheduled, conflicted, and down-machine status.

## Non-Goals
- Multi-order auto-scheduling, schedule optimisation, and backward scheduling.
- Cascade-pushing downstream lots on drag or multi-lot bulk drag (v3 drags one unstarted lot at a time).
- Schedule freezing / frozen-horizon windows (v3 adds what-if scenarios, diffing, and atomic publish).
- Customer register, per-machine calendars/overtime exceptions, sequence-dependent changeover/mold times, machine-product eligibility/rates, and manual lot splitting (v1 creates one lot per operation).
- Bill of materials, material stock checks, and molds/crews as secondary constrained resources.
- User management UI, single sign-on, audit trail, optimistic concurrency (`ETag`), CSV/PDF import/export, notifications, and ERP/MES integration.
- Other personas beyond the production planner (shift supervisor shop-floor entry, sales quoting portal, plant-manager analytics).
- Dark mode / theme switching, mobile-phone layouts (v2 targets laptop and desktop viewports ≥1280px), and heavy third-party CSS or UI component frameworks.

## Domain Rules
- **Roles:** Planner (orders, placements, unavailabilities, lot progress), Admin (all Planner capabilities + master data and plant calendar), Viewer (read-only across the app).
- **Time:** All times are stored and transmitted in UTC at whole-minute precision and displayed/entered in the single configured plant IANA time zone. Due dates end at local midnight entering the next day. Calendar shifts are plant-local wall-clock times (respecting 23-hour spring-forward and 25-hour fall-back DST days); dependency lag is elapsed real time ignoring calendars.
- **Lot duration:** `setupMinutes + ceil(quantity / unitsPerCycle) * cycleMinutes` (capped at 525,600 minutes / one year). Routings have at most 50 stages.
- **Scheduling rules (checked on write; rejected with 422 and never silently adjusted):**
  - **R1 (Resource type & active):** A lot can only be placed on an active machine of its operation's required resource type.
  - **R2 (No overlap):** Two placements on the same machine cannot overlap (touching end-to-start is allowed).
  - **R3 (No unavailability overlap):** A placement cannot overlap planned maintenance or a breakdown on its machine across its entire start-to-end span (including non-working pause time); open-ended breakdowns block indefinitely from their start.
  - **R4 (Stage dependencies with lag):** Every placed successor lot starts no earlier than `max(placed predecessor plannedEnd + minLag)` regardless of placement order; unplaced lots impose no constraint.
  - **R6 (Working time):** Placement start must fall inside working time; `plannedEnd` consumes `durationMinutes` of working time, pausing across non-working periods and holidays.
  - **R8 (Started/cancelled immutability):** Started (In Progress or Completed) lots cannot be placed, moved, or unplaced; lots of cancelled orders cannot be placed.
- **Later facts:** Deactivating a machine, recording a breakdown/maintenance, or editing shifts/holidays is always saved; existing placements are never silently deleted or moved. Affected unfinished `plannedEnd` values are recomputed and rule-breaking placements are flagged as conflicts.
- **Derived statuses (never stored):**
  - **Lot:** Cancelled (order cancelled and unstarted) → Completed (`actualEnd` set) → In Progress (`actualStart` set, no `actualEnd`) → Scheduled (placed in live version) → Unscheduled.
  - **Order:** Cancelled (`cancelledAt` set) → Completed (all lots completed) → In Progress (at least one lot started) → Scheduled (at least one lot placed, none started) → Pending.
  - **Late flag:** False for cancelled orders; for unfinished orders, true when now is past the due day or any live lot `plannedEnd` is past the due day; for completed orders, true when the last lot's `actualEnd` is past the due day.
  - **Order progress:** `floor(completedLotQuantity / totalLotQuantity * 100)` across all operations' lots (reads 100% only when every lot is completed).
  - **Machine status (at now):** Down (active breakdown) → Maintenance (active planned unavailability) → Running (a lot on the machine is In Progress) → Idle.

## v1

### Slice 1 — Access & Roles
- [x] Active users sign in with email and password via an HTTP-only, `SameSite=Lax` (`Secure` in production) session cookie and sign out to invalidate all sessions immediately.
- [x] Unknown emails, wrong passwords, and inactive users return identical invalid-credentials errors; repeated failed attempts trigger temporary account lockout, serialized safely under concurrent sign-in/sign-out requests.
- [x] Unauthenticated requests are rejected with 401 and redirect UI visitors to sign in (returning after sign-in); state-changing requests require a valid session anti-forgery token.
- [x] On first startup with an empty user table, an initial Admin account is bootstrapped from configuration (failing fast if missing).
- [x] Every endpoint enforces role policies (Viewer read-only, Planner operational writes, Admin master-data writes); the UI shows or hides actions purely from server-returned permission and state action flags.

### Slice 2 — Master Data & Plant Calendar
- [x] Admins create, rename, and delete unreferenced machine types (`Machine` kind only) and create, edit, deactivate/reactivate, and delete unreferenced machines; names are trimmed and case-insensitively unique.
- [x] Machines with placements cannot change resource type; deactivating a machine preserves its placements and flags them as R1 conflicts.
- [x] Admins create, edit, and delete unreferenced products (case-insensitively unique codes) and replace a product's routing (up to 50 stages, sequential 1..N, acyclic dependencies with non-negative lag, linear defaults with parallel branches supported).
- [x] A single plant default calendar is created on migration (Mon–Fri 3×8h shifts) in the required configured IANA time zone; Admins replace weekly shifts (non-overlapping, ending at most 24:00) and add/delete unique-date holidays.
- [x] Changing shifts or holidays atomically recomputes `plannedEnd` for all unfinished placements (leaving starts now outside working time at their stored end and flagging them as R6 conflicts).

### Slice 3 — Orders, Operations & Lots
- [x] Planners create orders for products with a routing, auto-generating one operation and one lot per routing stage by copying routing values and dependencies (later routing edits never mutate existing orders).
- [x] Planners edit non-cancelled order fields; editing product or quantity is allowed only while no lot is placed or started, regenerating operations and lots.
- [x] Planners soft-delete Pending orders with no placement or progress (freeing the order number) and cancel orders with no In Progress lot (atomically removing unstarted placements).
- [x] The order list supports server-side paging (default 50, max 200), case-insensitive search, multi-value status/priority filters, late/customer/due-date filters, sorting, and graceful empty-page pagination when past the last page.
- [x] The order detail page shows order fields, derived status, late flag, completion percentage, creation/cancellation timestamps, operations, dependencies, lots, live placements, actual progress times, and server-derived action controls.

### Slice 4 — Scheduling, Assisted Planning & Timeline
- [x] The unscheduled-lots queue lists all Unscheduled live lots ordered by due date, order number, and stage sequence with their dependency lags.
- [x] Planners place, move, and remove unstarted lots via form (15-minute picker step hint; whole-minute server validation; untouched fields preserve stored UTC across DST fallback); invalid placements return 422 with all violated rules, conflicting item links, and earliest allowed start for R4.
- [x] Concurrent placements, order edits/cancellations, progress writes, master-data deletes, and calendar edits serialize via row locks so conflicting state is never persisted.
- [x] Planners can request an earliest feasible slot for a lot (specific machine or any active eligible machine, optional `notBefore`, bounded by search horizon) without saving, apply the suggestion to the placement form, and re-run with identical inputs to fetch a fresh result.
- [x] Planners can preview an as-soon-as-possible whole-order schedule (placing all unplaced lots in dependency order without moving existing placements, showing predicted finish and lateness on a two-week timeline preview) and commit it atomically; changing `notBefore` disables Commit until recalculated, and stale proposals are rejected with 409.
- [x] The read-only timeline (1-day or 2-week view, up to 31 days via API) displays machines grouped by type with derived status, shaded non-working periods, unavailability bands, placement bars, current-time indicator, conflict markers (`!`) with explicit loading/error states, and popovers linking to conflicting items and actions.
- [x] The conflicts view lists every live placement currently violating a rule after later facts, sorted by planned start, with links to move or inspect conflicting items.

### Slice 5 — Machine Unavailability & Lot Progress
- [x] Planners record, edit, and delete Planned maintenance (end required) and Breakdown (optional open end) unavailabilities per machine; machine register, detail page, and timeline display derived `Down`, `Maintenance`, `Running`, or `Idle` status.
- [x] Planners record, update, reopen, and clear `actualStart` and optional `actualEnd` (whole minutes, not in the future, `actualEnd > actualStart`) for live-placed lots of non-cancelled orders, driving lot/order/machine status and order completion percentage.

### Slice 6 — Planner Dashboard, Error Handling & Scale
- [x] Opening `/` or signing in defaults to `/dashboard`, showing overdue orders, orders due within the next 7 plant-local days, unscheduled lot count, conflicted placement count, and active `Down` machines (all server-derived).
- [x] All API errors return RFC 9457 problem details with stable machine-readable `code`, field-level validation maps (including nested paths such as `stages`), and a `correlationId` on 500s; forms keep entered values and display field/detail errors, and an app error boundary keeps navigation usable on render failures.
- [x] Deterministic synthetic plant generator (`small`, `plant`, `stress` presets) and HTTP API loader populate empty plants and optionally schedule orders via ASAP proposals.
- [x] Under the overloaded `stress` preset (25 machines × 2 weeks), engine operations finish under 100 ms and API schedule/dashboard reads finish under 500 ms.

## v2

### Slice 1 — Design System, App Shell & Hybrid Layout
- [x] Replace the monolithic `styles.css` with a modular light-mode CSS design system (tokens, typography, tabular numerals for times/quantities/percentages, cohesive neutral/semantic palette, and refined button, form, card, table, and alert styles).
- [x] Redesign the signed-in app shell (edge-to-edge header bar, clear active navigation state, user/role badge, clean sign-out) and Sign-in page card, paired with a hybrid responsive page-width system: comfortable centered bounded containers for standard/register/detail/form views and fluid full-width containers for wide timeline canvases across laptop (~1280px) through wide desktop (1920px+) screens.
- [x] Introduce reusable semantic status pills/badges (order statuses, lot statuses, `Late`, machine statuses `Down`/`Maintenance`/`Running`/`Idle`, and conflict indicators) without breaking existing semantic markup or accessible labels.

### Slice 2 — Full-Width Schedule Timeline, Drawer Inspection & ASAP Preview
- [x] Switch the Schedule page to the fluid full-width layout so the timeline uses available screen width; give the timeline a horizontally scrollable viewport with readable minimum column widths, sticky machine/status columns, sticky time-scale header, and polished visuals for non-working shading, maintenance/breakdown bands, placement bars, conflict markers, proposed bars, and the current-time indicator.
- [x] Display timeline bar inspection (`LotPopover`) and lot placement/move (`PlacementForm`) in a side drawer / overlay panel so the timeline stays in view instead of being pushed down, and organize the toolbar, conflicts list, and collapsible unscheduled-lots queue cleanly across laptop and wide desktop screens.
- [x] Widen the ASAP proposal review (`AsapProposalReview` and `ProposalPreview`) so both the proposal table and its two-week timeline preview span a spacious, readable layout instead of the narrow form panel cap.

### Slice 3 — Dashboard, Registers, Detail & Editor Polish
- [x] Upgrade `/dashboard` with a top KPI summary strip (overdue orders, due-soon orders, unscheduled lots, conflicted placements, down machines) linking directly to relevant views, paired with clean card-framed attention tables.
- [x] Polish the Orders list and Order detail pages (aligned filter toolbar, status pills, visual completion progress bar, structured metadata summary grid, and cleanly framed operations/lots/dependencies tables and action panels).
- [x] Polish the Machines register & detail pages (status pills, unavailability tables/forms), Products register & Routing editor (clean stage/dependency cards), and Plant Calendar (shift editor grid and holiday list) with consistent spacing, alignment, and table overflow handling across laptop and desktop widths.

## v3

### Slice 1 — Scenario Lifecycle & Sandboxed Editing
- [x] Planners can list schedule versions (`live` plus named scenarios), create a new scenario cloned from `live` or another scenario (trimmed, case-insensitively unique name up to 100 characters), rename a scenario, and delete a scenario; `live` cannot be renamed or deleted. Viewers have read-only access to all versions.
- [x] All version-scoped reads and writes (timeline, unscheduled lots, conflicts, placement create/move/remove, earliest-slot, and ASAP proposal/commit) operate against the selected version without mutating `live`; calendar edits continue recomputing `plannedEnd` across all versions, and order cancellations atomically remove unstarted placements across all versions.
- [x] Started and completed lots (`actualStart` set) remain immutable in scenarios (R8) and reflect shop-floor progress; dashboard KPIs, order/lot derived statuses, and lot progress writes remain strictly anchored to `live`.
- [x] The Schedule page provides a scenario switcher bar (`Live` vs. scenarios, plus Create / Rename / Delete controls gated by server action flags) and an unmistakable non-live banner while working in a scenario so planners never confuse a sandbox with `live`.

### Slice 2 — Scenario Diff & Atomic Publish
- [x] Planners and Viewers can inspect a server-computed diff comparing any scenario against `live`, returning KPI deltas (scheduled/unscheduled lot counts, late order count, conflict count), every placement delta (`Added`, `Removed`, `Moved` with old/new machine and start/end times), any publish blockers (e.g., unresolved R1–R8 conflicts or started/completed `live` lot mismatches), and a fingerprint of the current `live` schedule state.
- [x] Planners can atomically publish a scenario to `live` by submitting the reviewed `live` fingerprint: under row locks, the server rejects with `409 Conflict` if `live` changed since the diff was reviewed, rejects with `422` if the scenario has unresolved R1–R8 conflicts or attempts to alter a started/completed `live` lot, and otherwise replaces all unstarted `live` placements atomically while preserving started/completed `live` placements (with an option to delete or keep the scenario after publish).
- [x] Concurrent publish, placement, lot-progress, calendar-edit, and order-cancellation requests serialize safely under row locks; a deterministic-seed concurrency/chaos test verifies that `live` never persists partial publishes or R1–R8 violations.
- [x] The Schedule UI provides a Scenario Diff & Publish review panel showing KPI deltas, per-lot changes, publish blockers with links to affected lots, stale-diff refresh prompts on `409`, and a guarded Publish action that switches back to refreshed `live` on success.

### Slice 3 — Drag-and-Drop Gantt Placement & Move
- [x] Planners can drag unstarted placement bars horizontally (rescheduling start time) and vertically (reassigning machines) directly on the timeline—and drag unscheduled lots from the unscheduled-lots queue onto a machine row—in both `live` and scenario versions; Viewers and started/completed lots are non-draggable.
- [x] Dragging snaps to 15-minute plant-local increments, uses pointer capture with smooth edge auto-scrolling across the scrollable timeline viewport, supports `Escape`/cancel cleanly, and preserves full keyboard and drawer-form placement/move accessibility as an equivalent path.
- [x] Dropping commits through the existing placement write endpoint with full server validation (R1–R8); rejected drops revert cleanly to the prior state and surface the server's structured `422` violations (including earliest allowed start for R4) without resetting timeline scroll position.

### Slice 4 — Live Constraint Preview During Drag
- [x] Add a read-only placement-preview endpoint (`POST /versions/{versionId}/lots/{lotId}/placement/preview`) that evaluates a candidate `(resourceId, plannedStart)` through `TireScheduler.Engine` without writing, returning the exact calendar/DST-aware `plannedEnd` and all R1–R8 rule violations.
- [x] While dragging a lot, the timeline renders instant client-side spatial guides from loaded schedule data: visually distinguishing R1-eligible vs. ineligible machine rows, drawing the R4 earliest-allowed-start boundary line for the dragged lot, and snapping a ghost bar to the pointer's target row and 15-minute slot.
- [x] As the pointer pauses or moves across candidate slots (debounced, cancelling stale in-flight requests), the timeline queries the preview endpoint to size the ghost bar to its exact server-computed `plannedEnd` and display live valid/invalid styling with concise violation feedback (R1–R4, R6, R8) before drop.

## v4

### Slice 1 — Private Demo Sandbox & Zero-Friction Entry
- [ ] Add a config-gated demo mode (`Demo:Enabled`, default `false`): when enabled, unauthenticated visitors opening the app land straight into a private, in-memory demo sandbox (backed by an HTTP-only `SameSite=Lax` sandbox cookie, cloned from the seeded plant snapshot without writing to PostgreSQL), while authenticated users continue using full Planner Mode against PostgreSQL.
- [ ] Each sandbox enforces idle expiration (default 20 minutes) and a configurable max concurrent session cap (evicting least-recently-used sandboxes when full); visitors can reset their sandbox in one click to a fresh seeded state without affecting other visitors or the shared database.
- [ ] Within a demo sandbox, visitors have full operational interactivity powered by `TireScheduler.Engine`: Schedule timeline, drag-and-drop with live constraint preview, placement drawer, earliest-slot, ASAP proposals, v3 scenarios (create/rename/delete/diff/publish), Orders (create/edit/cancel/progress), Machine unavailabilities (planned maintenance & breakdowns), and Dashboard KPIs; Admin master-data registers (machine types, machines, products/routings, plant calendar) remain browsable read-only.
- [ ] The app shell displays a compact Demo Bar while in a sandbox with a `Reset Demo` button, a `Planner Sign In` switch (to enter authenticated PostgreSQL mode), and clear visual distinction from live Planner Mode.

### Slice 2 — Virtual Factory Clock & Live Progression
- [ ] Each demo sandbox maintains a server-authoritative virtual factory clock (`Pause`, `1×`, `Fast`, and `Time-lapse` speeds) with smooth client-side interpolation of the timeline's `"Now"` indicator and periodic server state sync while running.
- [ ] As virtual time advances across the schedule, placed unstarted lots automatically start at `plannedStart` (`actualStart` set, lot becomes R8-immutable, machine switches to `Running`), `In Progress` lots automatically complete at `plannedEnd` (`actualEnd` set, order completion % updates, machine returns to `Idle`), and planned maintenance/breakdowns activate and clear on schedule—updating timeline statuses and Dashboard KPIs live.
- [ ] The virtual clock automatically pauses while a visitor drags a lot or edits a placement in the drawer (preventing unexpected mid-interaction R8 locks) and resumes cleanly when finished; a deterministic-seed state-machine test verifies clock speed changes, pause/resume, and lot/machine transitions never violate R1–R8 invariants or produce future actual timestamps.

### Slice 3 — Paced Factory Events, Live Feed & Conflict Resolution
- [ ] A deterministic, seeded event director emits paced, realistic factory events while the sandbox clock is running: injecting urgent rush tire orders (briefly showing the ASAP proposal preview wrapping around shifts and existing jobs on the timeline before committing) and triggering sudden machine breakdowns that immediately flag R3 conflicts (`!`).
- [ ] The UI displays a collapsible Live Factory Feed in the bottom-right corner narrating recent events with timestamps and clickable links to the affected order, machine, or conflicted lot.
- [ ] In the default **Interactive** mode, a breakdown that introduces conflicts automatically pauses the virtual clock and invites the visitor to choose **Fix it myself** (focusing the conflicted lot on the timeline to resolve via drag-and-drop or drawer) or **Auto-reschedule** (running bounded greedy `EarliestSlotSearch` per affected unstarted lot in dependency order, without global re-optimization); an **Auto-pilot** toggle in the Demo Bar briefly highlights conflicts before auto-rescheduling and continuing playback.
