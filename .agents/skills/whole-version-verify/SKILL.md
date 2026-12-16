---
name: whole-version-verify
description: >-
  Run a Stage 3 whole-version adversarial audit across the entire repo after all slices are complete.
  Use ONLY when the user explicitly requests a whole-version verification in a fresh session—never after a single slice.
---

# Whole-Version Adversarial Verification

## Trigger
Run **only** when explicitly requested by the user in a fresh top-level session after all planned slices for the version are complete. Never use this for single-slice verification (use `adversarial-verify` instead).

## Phase 1: Read-Only Audit (Stop Before Fixing)
Do **not** edit production code during this phase.

1. Read `REQUIREMENTS.md` (including **Non-Goals**) and `AGENTS.md`.
2. Confirm zero `[ ]` items remain in `REQUIREMENTS.md`. Report any remaining unchecked items as findings.
3. Run the repo's `X-Ray` command from `AGENTS.md` to flag dead code and orphan files. Defer non-blocking structural refactors to Stage 1 of the next version.
4. Audit the entire app for:
   - Missing or partially met requirements and Non-Goal scope creep.
   - Cross-slice interaction bugs, state/ordering/timing bugs, and edge cases.
   - Weak or white-box tests (testing internals or mocks instead of observable behavior).
   - Broken repo tooling (`Verify`, `X-Ray`, `Diagrams`, `Play`).
5. Prove every behavioral bug with an exact reproduction or a failing black-box test in a temporary scratch path (clean up temporary files or clearly list them so production code stays untouched). Ignore style nitpicks.
6. If a missing tool or environment prevents verification, report `BLOCKED` with what is missing.
7. Return findings ranked by severity (`Critical`, `High`, `Medium`, `Low`), then **stop and wait for the user to triage**.

## Phase 2: Fix Confirmed Findings (After User Triage)
Once the user tells you which findings to fix:
1. For each confirmed bug or gap, add a permanent black-box regression test reproducing it and fix the root cause (never weaken existing tests).
2. Remove confirmed dead code / orphan files and repair any confirmed tooling gaps.
3. Run the repo's `Verify` command from `AGENTS.md` and report actual output confirming exit `0`.
