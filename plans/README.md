# Plans

| # | Title | Severity | Status |
|---|-------|----------|--------|
| 001 | Motion and visual polish pass for the WinTune UI (both windows) | HIGH | DONE |
| 002 | WinTune Pro tier (features 36–55) | HIGH | DONE — shipped in `0e51e49` |
| 003 | WinTune Enterprise tier (features 56–90) | LOW | DESIGN ONLY — not built, by decision |

## Execution order

001 is self-contained. 002 (Pro) is implemented and wired into the cockpit under the **AUTOMATION** category. 003
(Enterprise) is a design document; it starts when the first organisation asks and pays, and it carries an explicit
list of features that should *not* be built.

## Notes

- Produced by the `improve-animations` audit (Emil Kowalski's animation philosophy) and executed in
  the same session per the user's explicit request to overhaul the UI and rebuild the exe.
- Plan 001 is the record of the values that shipped.
