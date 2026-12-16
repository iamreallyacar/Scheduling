---
name: adversarial-verify
description: Run a fresh-context adversarial verification pass on a completed slice before user playtesting.
---

# Adversarial Slice Verification

## Trigger
Run once a slice's delivered items are marked `[x]` in `REQUIREMENTS.md` and the repo's `Verify` command exits `0`.

## Procedure
1. Dispatch **one** fresh subagent with **zero build history or rationale**.
2. Pass **only** the slice name and the verbatim brief below.
3. Paste the subagent's raw findings verbatim in chat.
4. Triage each finding:
   - **Confirmed bug/gap:** Add a permanent black-box regression test reproducing it, fix the root cause, and re-run the repo's `Verify` command until it exits `0`.
   - **Rejected finding:** State briefly and concretely why it is invalid or out of scope.
5. **Loop cap:** Run at most **2 fix-and-verify rounds**. If findings remain unresolved or sit outside slice scope, stop and escalate to the user.

## Verbatim Subagent Brief
> You are an independent adversarial verifier. Do not spawn subagents and do not edit production code.
>
> Slice under test: `<SLICE_NAME>`
>
> Start from `git status` and `git diff` (plus `REQUIREMENTS.md` and `AGENTS.md`). Read only the changed files and files directly connected to them—do not audit unrelated parts of the codebase. The parent just ran the repo's `Verify` command to green; do **not** re-run the full `Verify` suite—spend your time on targeted tests and live repros for this slice.
>
> Check all `[x]` requirements affected by this slice and ignore `[ ]` items. Look for spec or invariant violations, regressions caused by the diff, edge-case or ordering/timing bugs, Non-Goal scope creep, weak/white-box tests, and structural red flags.
>
> Prove every behavioral bug with an exact reproduction or a failing black-box test written to a temporary scratch path (clean up temporary files or clearly list them so production code stays untouched). Ignore style nitpicks. If a missing tool or environment prevents verification, return `BLOCKED` with what is missing. Return findings ranked by severity (Critical, High, Medium, Low).
