# Audit

Reviews of the code. The first was done on 2026-11-18 after task M2-7 and the second on 2026-11-18 after task M3-6, both for maintainability and code practice only. The third, on 2026-11-24 after task M5-3, looked at maintainability and, for the first time, at correctness: behaviour that breaks a rule, criterion or decision. Findings keep their number for good: completed findings are listed first, open findings are numbered by impact, highest first, maintainability before correctness. Each open finding says what the problem is, where it is, why it matters, what to do about it, and the task that fixes it (TASKS.md); a finding moves to Completed when its task is Done.

## Completed

Each completed finding was fixed by a task; the decision it names gives the reasons and the resulting rules.

| Item | Finding | Fixed by |
|---|---|---|
| 1 | Row locks and transactions were hand-written per class, and M3 needed them across modules | Task M2-8, DEC-33 |
| 2 | Order, operation and lot fields were copied by hand through many types, as positional records | Task M2-9, DEC-34 |
| 3 | Request validation had to be switched on by hand for every endpoint | Task M2-10, DEC-35 |
| 4 | Frontend cache refreshes were decided separately in every form | Task M2-11, DEC-36 |
| 5 | The frontend endpoint list was written by hand, so the method and response type of a call were not checked against the OpenAPI document | Task M2-12, DEC-37 |
| 6 | API test data builders lived in test classes and were copied between them | Task M2-13, DEC-38 |
| 7 | The engine had no rule check a search could call per candidate | Task M3-7, DEC-47 |
| 8 | Each caller of the snapshot loader had its own hand-written loading scope | Task M3-8, DEC-48 |
| 9 | Queries readers loaded every order and every machine to look up a few lots and machine names | Task M3-10, DEC-50 |
| 10 | Master data was turned into engine calendars in two layers, and the placement and unavailability projections were copied | Task M3-9, DEC-49 |
| 11 | The timeline chart took the page's filter state and repeated its filter rule | Task M3-11, DEC-51 |
| 12 | The schedule page component held every piece of page state | Task M4-2, DEC-57 |
| 13 | Backend test classes copied the readers of answers and their factory setup | Task M3-13, DEC-53 |
| 14 | The plant time zone was read in two ways with different failure behaviour, and passed down as a prop | Task M4-4 |
| 15 | Every frontend form repeated the same save frame | Task M4-2, DEC-57 |
| 16 | The schedule page treated a conflict list that had not loaded as an empty one, and two selects fell back to "no choice" for a value they never offer | Task M3-12, DEC-52 |
| 17 | The whole-minute check of request times was written twice | Task M3-14, DEC-54 |
| 18 | Test plant figures were implicit and test times were written in several ways | Task M3-13, DEC-53 |
| 19 | The engine had no mapping from a generated plant to a `ScheduleSnapshot` for the property tests | Task M4-1, DEC-56 |
| 20 | Each rule violation named its rule twice, as a bare string and inside its code | Task M3-14, DEC-54 |
| 21 | The generator's load figure added shift minutes itself instead of using the engine's working periods, so it ignored daylight saving time | Task M4-5 |
| 22 | The progress fakes and failing stubs were spread over the test classes | Task M3-13, DEC-53 |
| 23 | The lot title, the day length and the date locale were each written in several frontend files | Task M3-15 |
| 24 | Frontend tests found table rows and sent bodies through casts | Task M3-15 |
| 25 | The unchecked cast of `response.json()` in `request.ts` had to say why; the comment was already in place when M3-15 started | Task M3-15 |
| 26 | `check_docs.py` required a criteria section only for the M1 and M2 features | Task M3-16 |
| 27 | The architecture test took its module list as typed in, so a new module folder escaped every dependency rule | Task M5-4 |
| 28 | The frontend decided which lot actions to offer from the status, against the rule that it repeats no business rule | Task M5-20, DEC-70 |
| 29 | Response fields were copied in two places where DEC-34 asks for one mapping | Task M5-11 |
| 30 | The routing was read by two copies of the same queries | Task M5-11 |
| 31 | The priority select fell back silently to Normal and `TimelineToolbar` had an unexplained cast | Task M5-14 |
| 32 | API tests read the field names of a 400 answer with a copied expression | Task M5-5 |
| 33 | The schedule page read the browser clock directly instead of using `useNow` | Task M5-14 |
| 34 | The plant generator hid its draw-order seed contract and built a whole snapshot to read one calendar | Task M5-12 |
| 35 | Deleting a product or machine type could race an order create, a routing save or a machine write | Task M5-7, DEC-66 |
| 36 | Only the R2 race had a lock test | Task M5-6 |
| 37 | Parallel wrong passwords were counted once and answered 500 | Task M5-9, DEC-68 |
| 38 | A time field the parser rejected could throw during render or fail silently with no error boundary | Task M5-15 |
| 39 | Lot durations and routing stage counts had no upper bound | Task M5-10, DEC-69 |
| 40 | A holiday or shift save, and a second unavailability write, could answer 500 when a delete ran at the same moment | Task M5-8 |
| 41 | An order list page past the last page said there were no orders and hid the pager | Task M5-17 |
| 42 | Saving a form without editing a time in the repeated autumn hour shifted it by one hour | Task M5-16 |
| 43 | The plant loader could crash on timeouts, non-JSON responses or generation errors, and accepted repeated machine name prefixes | Task M5-13 |
| 44 | The proposal review allowed committing after changing not-before, and start fields lacked the 15-minute step | Tasks M5-18 and M5-19 |

## Second audit

The code was reviewed in four parts: the API project, the engine with the plant generator and loader, the backend tests, and the frontend. Every location below was checked by hand.

The M3 code follows the rules the first audit set up. Records use named required properties, transactions and locks go through `RequestTransaction` and the lock ports, modules talk only through ports, no code reads the system clock, every frontend read uses `queryKeys` and the generated endpoints, the frontend decides no rule, and there are no unexplained escape hatches. The open findings are about what M4 and M5 will build on: the engine's entry points, how engine inputs and lot context are loaded, the schedule page, and the test setup that every new test class copies.

### Looked at and left out

- `PlannedEndRecompute` and the conflict list read every placement of every version. This is a matter of performance rather than maintainability, and today there is only the live version (A41); look at it again when scenarios add versions.
- Tests that check part of an error message, and the one long placement test that covers three criteria: tolerable at today's size.
- The mapping between `StartedLotState` and the engine's `LotProgressState`: two states, and the parallel types are what DEC-16 asks for.

## Third audit

Eight reviewers looked at the code after M5, four for maintainability and four for correctness, in the same four parts as before: the API project, the engine with the plant generator and loader, the backend tests, and the frontend. Two more reviewers then checked every finding against the code and the docs; only the findings they confirmed are listed. Every check passed at the time (540 backend and 131 frontend tests).

The rules of the first two audits still hold: no system clock reads, no hand-written locks, no stored statuses, named required records, and modules talk through ports. The engine rules R1 to R8, the earliest-slot search, the derived statuses and the late flag held up under the correctness review. Every finding from this audit (items 27 to 44) is now in Completed above.

### Looked at and left out

- Sign-in answering faster for an unknown email: the lockout of AC-3 already tells existing emails apart, so a fixed-time check would not hide them.
- Progress times checked before the lot is looked up: intended (TASKS.md section "Handover"); AC-209 could say that the field check comes first.
- The loader's empty-plant check and its shift replacement: as AC-158 and A31 ask.
- Readers that expect every placed lot to exist, and the lot status inputs gathered per reader: true while only the live version exists (A41); look again when scenarios are planned.
- The proposal search building a snapshot per lot (DEC-47), the candidate starts kept beside the rules (guarded by the AC-115 and AC-116 property tests), the `PlacementRules` wrapper, the loader's copies of API names and paths, the parameter checks, the shift record names, the version id naming, a shared field error collector and the plant time zone on `IMasterDataReader`: each change is wanted only by a later feature.
- The routing defaults in `RoutingRegister`: documented in AC-34.
- Raw JSON reads in the API tests: they check the names on the wire; long test files: tolerable at today's size, as before.
- The order list query copy, the timeline chart's size and the two `PlantTime` instant functions: small and well tested; tidy them when the code is next changed.
