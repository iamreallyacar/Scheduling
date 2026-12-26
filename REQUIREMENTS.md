# Requirements

State only observable user or operator behavior and external constraints (what, never how). Keep file paths, functions, components, tables, fields, libraries, and internal API routes out of this document (unless a public API or CLI is the product). Every bullet must be verifiable from the outside without reading source code.

## Goal
Give production planners at a single-plant tire manufacturer (roughly 15–25 machines across 3 shifts and ~40 tire models) one place to maintain master data, generate production lots from routings, build and check schedules without violating machine, maintenance, calendar, or stage-dependency rules, explore what-if scenarios, track shop-floor lot progress, and monitor due, overdue, unscheduled, conflicted, and down-machine status—alongside an isolated, zero-friction demo sandbox for visitors.

## Non-Goals
- Multi-order auto-scheduling, schedule optimisation, and backward scheduling.
- Cascade-pushing downstream lots on drag or multi-lot bulk drag (dragging moves one unstarted lot at a time).
- Schedule freezing / frozen-horizon windows (what-if scenarios, diffing, and atomic publish are provided instead).
- Customer register, per-machine calendars/overtime exceptions, sequence-dependent changeover/mold times, machine-product eligibility/rates, and manual lot splitting (one lot is created per operation).
- Bill of materials, material stock checks, and molds/crews as secondary constrained resources.
- User management UI, single sign-on, audit trail, optimistic concurrency headers, CSV/PDF import/export, notifications, and ERP/MES integration.
- Other personas beyond the production planner (shift supervisor shop-floor entry, sales quoting portal, plant-manager analytics).
- Dark mode / theme switching, mobile-phone layouts (targets laptop and desktop viewports ≥1280px), and heavy third-party UI component frameworks.

## Domain Rules
- **Roles:** Planner (orders, placements, unavailabilities, lot progress, scenarios), Admin (all Planner capabilities plus master data and plant calendar), Viewer (read-only across all schedule versions).
- **Time & calendar:** All times are stored and exchanged in UTC at whole-minute precision and displayed/entered in the single configured plant IANA time zone. Due dates end at local midnight entering the next day. Calendar shifts are plant-local wall-clock times (respecting 23-hour spring-forward and 25-hour fall-back DST days); dependency lag is elapsed real time ignoring calendars.
- **Lot duration & routings:** `setupMinutes + ceil(quantity / unitsPerCycle) * cycleMinutes` (capped at 525,600 minutes / one year). Routings have at most 50 sequential stages (`1..N`) with acyclic dependencies and non-negative lag.
- **Scheduling rules (checked on write; rejected with `422` and never silently adjusted):**
  - **R1 (Resource type & active):** A lot can only be placed on an active machine of its operation's required resource type.
  - **R2 (No overlap):** Two placements on the same machine cannot overlap (touching end-to-start is allowed).
  - **R3 (No unavailability overlap):** A placement cannot overlap planned maintenance or a breakdown on its machine across its entire start-to-end span (including non-working pause time); open-ended breakdowns block indefinitely from their start.
  - **R4 (Stage dependencies with lag):** Every placed successor lot starts no earlier than `max(placed predecessor plannedEnd + minLag)` regardless of placement order; unplaced lots impose no constraint.
  - **R6 (Working time):** Placement start must fall inside working time; `plannedEnd` consumes `durationMinutes` of working time, pausing across non-working periods and holidays.
  - **R8 (Started/cancelled immutability):** Started (In Progress or Completed) lots cannot be placed, moved, or unplaced; lots of cancelled orders cannot be placed.
- **Later facts:** Deactivating a machine, recording a breakdown/maintenance, or editing shifts/holidays is always saved; existing placements are never silently deleted or moved. Affected unfinished `plannedEnd` values are recomputed and rule-breaking placements are flagged as conflicts (starts now outside working time retain their stored end and are flagged as R6 conflicts).
- **Derived statuses (never stored; anchored to `live`):**
  - **Lot:** Cancelled (order cancelled and unstarted) → Completed (actual end set) → In Progress (actual start set, no actual end) → Scheduled (placed in `live`) → Unscheduled.
  - **Order:** Cancelled (cancelled) → Completed (all lots completed) → In Progress (at least one lot started) → Scheduled (at least one lot placed, none started) → Pending.
  - **Late flag:** False for cancelled orders; for unfinished orders, true when now is past the due day or any `live` lot `plannedEnd` is past the due day; for completed orders, true when the last lot's actual end is past the due day.
  - **Order progress:** `floor(completedLotQuantity / totalLotQuantity * 100)` across all operations' lots (reads 100% only when every lot is completed).
  - **Machine status (at now):** Down (active breakdown) → Maintenance (active planned unavailability) → Running (a lot on the machine is In Progress) → Idle.
- **Scenarios & publish invariants:**
  - `live` cannot be renamed or deleted. Scenario names are trimmed, case-insensitively unique, and up to 100 characters.
  - Calendar edits recompute `plannedEnd` across all versions; order cancellations atomically remove unstarted placements across all versions.
  - Started and completed lots remain immutable (R8) in scenarios and reflect shop-floor progress; dashboard KPIs, order/lot derived statuses, and lot progress writes remain strictly anchored to `live`.
  - Publishing a scenario to `live` requires a matching `live` fingerprint (rejects with `409 Conflict` if `live` changed since review), rejects with `422` if the scenario has unresolved R1–R8 conflicts or alters a started/completed `live` lot, and otherwise replaces all unstarted `live` placements atomically while preserving started/completed `live` placements.
  - Concurrent publish, placement, order edit/cancellation, progress, master-data delete, and calendar edit requests never persist conflicting state, partial publishes, or R1–R8 violations.
- **Demo sandbox rules:**
  - Config-gated (`Demo:Enabled`, default `false`). When enabled, unauthenticated visitors land in a private, isolated sandbox cloned from a seeded plant snapshot without affecting shared plant data or other visitors.
  - Each sandbox enforces idle expiration (default 20 minutes) and a configurable max concurrent session cap (evicting least-recently-used sandboxes when full).
  - As the virtual clock advances, placed unstarted lots automatically start at `plannedStart` (becoming R8-immutable, machine `Running`), In Progress lots complete at `plannedEnd` (updating completion %, machine `Idle`), and planned maintenance/breakdowns activate and clear on schedule without ever violating R1–R8 invariants or producing future actual timestamps.
  - The virtual clock automatically pauses while a visitor drags a lot or edits a placement in the drawer and resumes cleanly when finished.

## Current Behavior

### Access & Roles
- Active users sign in with email and password via an HTTP-only, `SameSite=Lax` (`Secure` in production) session cookie and sign out to invalidate all sessions immediately.
- Unknown emails, wrong passwords, and inactive users return identical invalid-credentials errors; repeated failed attempts trigger temporary account lockout, safely handling concurrent sign-in and sign-out requests.
- Unauthenticated requests are rejected with `401` and redirect UI visitors to sign in (returning them after sign-in); state-changing requests require a valid session anti-forgery token.
- On first startup with no users present, an initial Admin account is bootstrapped from configuration (failing fast if missing).
- Every operation enforces role policies (Viewer read-only, Planner operational writes, Admin master-data writes); the UI shows or hides actions purely from server-returned permission and state action flags.

### Master Data & Plant Calendar
- Admins create, rename, and delete unreferenced machine types (`Machine` kind only) and create, edit, deactivate/reactivate, and delete unreferenced machines; names are trimmed and case-insensitively unique.
- Machines with placements cannot change resource type; deactivating a machine preserves its placements and flags them as R1 conflicts.
- Admins create, edit, and delete unreferenced products (case-insensitively unique codes) and replace a product's routing (up to 50 stages, sequential `1..N`, acyclic dependencies with non-negative lag, linear defaults with parallel branches supported).
- A single plant default calendar starts with Mon–Fri 3×8h shifts in the required configured IANA time zone; Admins replace weekly shifts (non-overlapping, ending at most 24:00) and add/delete unique-date holidays.
- Changing shifts or holidays atomically recomputes `plannedEnd` for all unfinished placements across all versions, flagging starts now outside working time as R6 conflicts.

### Orders, Operations & Lots
- Planners create orders for products with a routing, auto-generating one operation and one lot per routing stage by copying routing values and dependencies (later routing edits never mutate existing orders).
- Planners edit non-cancelled order fields; editing product or quantity is allowed only while no lot is placed or started, regenerating operations and lots.
- Planners soft-delete Pending orders with no placement or progress (freeing the order number) and cancel orders with no In Progress lot (atomically removing unstarted placements across all versions).
- The order list supports server-side paging (default 50, max 200), case-insensitive search, multi-value status/priority filters, late/customer/due-date filters, sorting, and graceful empty-page pagination when past the last page.
- The order detail page shows order fields, derived status, late flag, completion percentage with visual progress bar, creation/cancellation timestamps, structured metadata grid, operations, dependencies, lots, live placements, actual progress times, and server-derived action controls.

### Scheduling, Timeline & Assisted Planning
- The schedule view uses a fluid full-width layout with a horizontally scrollable timeline, readable minimum column widths, sticky machine/status columns, and a sticky time-scale header.
- The timeline (1-day or 2-week view, up to 31 days via API) displays machines grouped by type with derived status, shaded non-working periods, maintenance/breakdown bands, placement bars, proposed bars, current-time indicator, conflict markers (`!`) with explicit loading/error states, and popovers linking to conflicting items and actions.
- Timeline bar inspection and lot placement/move open in a side drawer overlay so the timeline stays in view; the toolbar, conflicts list, and collapsible unscheduled-lots queue remain accessible across laptop and wide desktop screens.
- The unscheduled-lots queue lists all Unscheduled live lots ordered by due date, order number, and stage sequence with their dependency lags.
- Planners place, move, and remove unstarted lots via form (15-minute picker step hint; whole-minute server validation; untouched fields preserve stored UTC across DST fallback); invalid placements return `422` with all violated rules, conflicting item links, and earliest allowed start for R4.
- Planners can request an earliest feasible slot for a lot (specific machine or any active eligible machine, optional `notBefore`, bounded by search horizon) without saving, apply the suggestion to the placement form, and re-run with identical inputs to fetch a fresh result.
- Planners can preview an as-soon-as-possible whole-order schedule (placing all unplaced lots in dependency order without moving existing placements, showing predicted finish and lateness on a wide two-week timeline preview alongside a spacious proposal table) and commit it atomically; changing `notBefore` disables Commit until recalculated, and stale proposals are rejected with `409`.
- The conflicts view lists every live placement currently violating a rule after later facts, sorted by planned start, with links to move or inspect conflicting items.

### Drag-and-Drop & Live Constraint Preview
- Planners can drag unstarted placement bars horizontally (rescheduling start time) and vertically (reassigning machines) directly on the timeline—and drag unscheduled lots from the queue onto a machine row—in both `live` and scenario versions; Viewers and started/completed lots are non-draggable.
- Dragging snaps to 15-minute plant-local increments, supports smooth edge auto-scrolling across the timeline viewport, supports `Escape`/cancel cleanly, and preserves full keyboard and drawer-form placement/move accessibility as an equivalent path.
- While dragging, the timeline displays instant spatial guides distinguishing R1-eligible vs. ineligible machine rows, an R4 earliest-allowed-start boundary line, and a ghost bar snapped to the target row and 15-minute slot.
- As the pointer pauses or moves across candidate slots (debounced, cancelling stale in-flight requests), a read-only server preview sizes the ghost bar to its exact calendar/DST-aware `plannedEnd` and shows live valid/invalid styling with concise rule-violation feedback (R1–R4, R6, R8) before drop.
- Dropping commits with full server validation (R1–R8); rejected drops revert cleanly to the prior state and surface structured `422` violations (including earliest allowed start for R4) without resetting timeline scroll position.

### Scenarios, Diff & Publish
- Planners list schedule versions (`live` plus named scenarios), create scenarios cloned from `live` or another scenario, rename scenarios, and delete scenarios; Viewers have read-only access to all versions.
- Version-scoped reads and writes (timeline, unscheduled lots, conflicts, placement create/move/remove, earliest-slot, and ASAP proposal/commit) operate against the selected version without mutating `live`.
- The Schedule view provides a scenario switcher bar (`Live` vs. scenarios, with Create, Rename, and Delete controls gated by action flags) and an unmistakable non-live banner while editing a scenario.
- Planners and Viewers can inspect a server-computed diff comparing any scenario against `live`, showing KPI deltas (scheduled/unscheduled lot counts, late order count, conflict count), every placement delta (`Added`, `Removed`, `Moved` with old/new machine and start/end times), any publish blockers with links to affected lots, and a `live` fingerprint.
- The Scenario Diff & Publish review panel offers a guarded Publish action (with an option to delete or keep the scenario after publish), stale-diff refresh prompts on `409`, and switches back to refreshed `live` on success.

### Machine Unavailability & Lot Progress
- Planners record, edit, and delete Planned maintenance (end required) and Breakdown (optional open end) unavailabilities per machine; machine register, detail page, and timeline display derived `Down`, `Maintenance`, `Running`, or `Idle` status.
- Planners record, update, reopen, and clear `actualStart` and optional `actualEnd` (whole minutes, not in the future, `actualEnd > actualStart`) for live-placed lots of non-cancelled orders, driving lot/order/machine status and order completion percentage.

### Planner Dashboard & Status Overview
- Opening the app or signing in defaults to the dashboard, showing a top KPI summary strip (overdue orders, orders due within the next 7 plant-local days, unscheduled lots, conflicted placements, and active `Down` machines—all server-derived) linking directly to relevant views, paired with card-framed attention tables.

### Demo Sandbox, Virtual Clock & Factory Events
- When demo mode is enabled, unauthenticated visitors land straight in a private demo sandbox with full operational interactivity: Schedule timeline, drag-and-drop with live constraint preview, placement drawer, earliest-slot, ASAP proposals, scenarios (create/rename/delete/diff/publish), Orders (create/edit/cancel/progress), Machine unavailabilities, and Dashboard KPIs; Admin master-data registers (machine types, machines, products/routings, plant calendar) remain browsable read-only.
- Authenticated users continue using full persistent Planner Mode; a compact Demo Bar shows clear visual distinction from live Planner Mode with a one-click `Reset Demo` button and a `Planner Sign In` switch.
- Each sandbox maintains a server-authoritative virtual factory clock (`Pause`, `1×`, `Fast`, and `Time-lapse` speeds) with smooth interpolation of the timeline `"Now"` indicator and periodic server sync while running.
- A paced event director emits realistic factory events while the clock runs: injecting urgent rush tire orders (briefly showing the ASAP proposal preview wrapping around shifts and existing jobs before committing) and triggering sudden machine breakdowns that immediately flag R3 conflicts (`!`).
- A collapsible Live Factory Feed in the bottom-right corner narrates recent events with timestamps and clickable links to the affected order, machine, or conflicted lot.
- In the default **Interactive** mode, a breakdown that introduces conflicts automatically pauses the virtual clock and invites the visitor to choose **Fix it myself** (focusing the conflicted lot on the timeline) or **Auto-reschedule** (bounded greedy earliest-slot search per affected unstarted lot in dependency order, without global re-optimization); an **Auto-pilot** toggle in the Demo Bar briefly highlights conflicts before auto-rescheduling and continuing playback.

### Layout, Visual System & Accessibility
- Light-mode design system with tabular numerals for times, quantities, and percentages, cohesive neutral/semantic palette, and consistent buttons, forms, cards, tables, and alerts.
- Edge-to-edge header bar with clear active navigation state, user/role badge, clean sign-out, and styled Sign-in card.
- Hybrid responsive page-width system across laptop (~1280px) through wide desktop (1920px+): centered bounded containers for standard/register/detail/form views and fluid full-width containers for wide timeline canvases.
- Consistent semantic status pills and badges across order statuses, lot statuses, `Late`, machine statuses (`Down`, `Maintenance`, `Running`, `Idle`), and conflict indicators, preserving accessible labels.
- Register, detail, and editor pages (Orders, Machines, Products/Routing editor, Plant Calendar) share aligned filter toolbars, card framing, shift editor grids, holiday lists, and table overflow handling.

### Error Handling, Scale & Synthetic Data
- All API errors return RFC 9457 problem details with stable machine-readable `code`, field-level validation maps (including nested paths such as `stages`), and a `correlationId` on `500` responses; forms retain entered values and show field/detail errors, and render failures keep navigation usable.
- Deterministic synthetic plant generator (`small`, `plant`, `stress` presets) and API loader populate empty plants and optionally schedule orders via ASAP proposals.
- Under the overloaded `stress` preset (25 machines × 2 weeks), scheduling engine operations finish under 100 ms and schedule/dashboard API reads finish under 500 ms.
