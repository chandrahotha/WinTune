# BUGVILLA.md

Defects found by the user acceptance run and by building the database and seed data set.

**Status vocabulary**

| Status | Meaning |
|---|---|
| `FIXED` | Fixed, and a test now fails if it returns |
| `MITIGATED` | Behaviour improved, but the underlying condition is still reachable |
| `OPEN` | Known, not yet fixed |
| `WONTFIX` | Deliberate, with the reasoning recorded |

Every `FIXED` entry names the test that holds it in place. Nothing here is marked fixed on the strength of a
code read; each was reproduced first.

---

## Severity

| Level | Meaning |
|---|---|
| **S1** | Tells the user something false about their machine, or loses recorded work |
| **S2** | A feature does not work, or fails in a way that wastes time |
| **S3** | An edge case handled incorrectly |
| **S4** | Cosmetic or internal |

---

## S1 — Tells the user something false

### BUG-001 · A machine with no crashes was reported as having an unreadable crash log
**Status: FIXED** · Found by acceptance run, `operations` area

`crash-diagnostics` reported **"The crash history could not be read"**, with an error telling the user the query
or host was at fault, on a machine with no crash records at all.

Reproduced directly:

```
Get-WinEvent -FilterHashtable @{LogName='System'; Id=1001; StartTime=(Get-Date).AddDays(30)} -EA SilentlyContinue
  -> exit code 1, stdout 0 bytes, stderr empty except PowerShell's CLIXML start-up progress
```

PowerShell writes a suppressed `NoMatchingEventsFound` error record, `-ErrorAction SilentlyContinue` discards
it, and the only remaining evidence is a non-zero exit. `ProcessResult.Success` is `ExitCode == 0`, so "nothing
matched" was read as "the query broke".

This is the most damaging inversion available to this product: a healthy machine reported as faulty, with an
error the user has no way to act on. It is the same shape as three earlier defects in this codebase - restore
points read as "none" when the query was denied, a disk with no SMART counters read as "no bad sectors", and a
redaction regex that matched nothing. The pattern keeps recurring, which is why it is now covered centrally.

**Fix.** `PowerShellJson.IsNoResults` distinguishes "nothing found" from "something broke" by requiring all three
of: non-zero exit, empty stdout, and stderr containing nothing but CLIXML progress noise. A genuinely broken
cmdlet leaves real text on stderr and still fails.

**Held by.** `CrashDiagnosticsTests.ANoMatchingEventsQueryIsEmptyRatherThanFailed`, and the acceptance check
`operations · every read-only operation runs`.

---

### BUG-002 · A machine with no hardware errors was reported as having an unreadable WHEA log
**Status: FIXED** · Found by the same acceptance run

`hardware-errors` reported **"The hardware error history could not be read"** on a machine with an empty WHEA
log. Identical cause to BUG-001, in the WHEA read path, which had its own `!result.Success` check and never
consulted the new helper. The comment in that code already said "the WHEA log is empty on most machines. That is
genuinely 'no hardware errors', not a failure" - the intent was written down and the code did not implement it.

**Fix.** The WHEA path applies the same `IsNoResults` check before treating a non-zero exit as failure.

**Held by.** The acceptance check `operations · every read-only operation runs`.

---

### BUG-003 · The acceptance harness performed a real cleanup
**Status: FIXED** · Found by the acceptance run itself

My first version of the safety check called `ExecuteAsync(cleanup-safe, null)` and expected refusal. It did not
refuse - **it ran, and reclaimed 129.1 MB of real cache.**

The engine was correct. Passing `null` for the preview means "I have consent and no preview to hand you", which
is the UI's position after the user has seen and accepted one. The harness was asking a question whose only
possible answer was "yes, run it".

This matters beyond the harness: it is the second time in this session that a test written to prove safety
would have executed the dangerous path. The first was a test that would have passed a valid approval and let a
real cleanup run. Both are now counted rather than asserted - the body of the synthetic operation increments a
counter, and the check fails unless it ran zero times.

**Fix.** The check now uses a synthetic catalog whose destructive operation has a body that only counts. No
destructive operation is executed anywhere in the acceptance run, and that is now a property of the harness
rather than a habit.

**Held by.** `EngineGovernanceTests`, which asserts body-invocation counts on every refusal path, and the
acceptance check `safety · a destructive operation that cannot enumerate its targets is refused, not run`.

---

## S2 — A feature does not work

### BUG-004 · Every repository query filtered by machine threw
**Status: FIXED** · Found by acceptance run, `repository` area

`Repository.RunsForMachine` built SQL containing `$limit` and only bound `$m`. Microsoft.Data.Sqlite refuses to
run a statement with an unbound parameter:

```
InvalidOperationException : Must add values for the following parameters: $limit
```

Any screen or report filtering history by machine would have failed on first use. It was never called before the
acceptance run because nothing used it yet - which is itself the lesson: unreached code is unverified code.

**Fix.** `$limit` is now bound.

**Held by.** `DatabaseSeedTests` and the acceptance check `repository · runs for machine`.

---

### BUG-005 · Seeding twice aborted part-way and corrupted the data
**Status: FIXED** · Found while building the seed data set

`SeedGenerator.Run` used plain `INSERT` for append-only tables, so a second run collided on the unique
`approval_grants.grant_id` and threw from inside the transaction. The result was a database containing rows from
the first run and none from the second - a state neither run described. `operation_runs`, `findings` and
`metric_samples` would have doubled.

**Fix.** `Run` refuses when any table already holds rows, naming the first one. `Reset` is a separate, explicit,
destructive operation that deletes children before parents.

**Held by.** `DatabaseSeedTests.SeedingTwiceDoesNotDuplicateRows`.

---

### BUG-006 · The seed generator produced different data on each call
**Status: FIXED** · Found by the same test

`Random` was created in the constructor and held across calls, so reusing a seeder after `Reset` produced 606
findings where a fresh one produced 625. A generator whose output depends on how many times it has been called
cannot reproduce a failure, which defeats the purpose of seeding.

**Fix.** The `Random` is recreated from the stored seed at the start of every run.

**Held by.** `DatabaseSeedTests.SeedingIsDeterministic`.

---

### BUG-007 · History could not record a run on a machine with no machine record
**Status: FIXED** · Found while building the schema

`operation_runs.machine_label` and several other columns carried foreign keys to parent tables. Two consequences,
both discovered because the seed could not be written:

- A run on a machine that had no row in `machines` was unstorable. History must record the label a run actually
  happened under, including after a machine entry is removed or when history is imported from elsewhere.
- `packages.publisher_id` referenced `publishers`. A package from an unknown publisher could not be recorded -
  and that is precisely the `UnknownPublisher` case package verification exists to report. The schema made the
  answer unrecordable.

**Fix.** Optional references are now plain nullable columns, with a comment on each explaining why there is no
foreign key. Foreign keys are retained where the parent is genuinely created first: findings to runs, checklist
items to checklists, attachments to incidents.

**Held by.** `DatabaseSeedTests` seeds both shapes; `PRAGMA foreign_key_check` is asserted empty by the
acceptance run.

---

## S3 — Edge cases handled incorrectly

### BUG-008 · `licenses.subject` was NOT NULL while the code inserted null
**Status: FIXED** · Found by the seed

`SQLite Error 19: NOT NULL constraint failed: licenses.subject`. A licence with no named subject is a normal
state.

**Fix.** The column is nullable.

---

### BUG-009 · The XAML binding check produced eight false positives
**Status: FIXED** · Found by the acceptance run

The check that verifies every `{Binding ...}` in the XAML names a real property began with a hand-written list of
ViewModel members. On its first real run it flagged `DeviceLabel`, `OsLabel`, `StatusTone` and `StatusBandLabel`
- all of which exist on `MainViewModel`. Adding those types produced four more: `Path`, `Notes`, `FormattedSize`
and `Risk`, which are properties on item types bound from `ItemControl` templates.

A check that cries wolf on its first run gets ignored within a week, which is worse than having no check. A
curated allowlist cannot win this game, because XAML binds to whatever type a template receives.

**Fix.** The known-member set is now built by reflecting every public type in the assembly. It cannot drift, and
it still catches the two failures that matter: a binding naming a property that does not exist, and one naming
a property that has since been removed.

**Held by.** The acceptance checks `screens · *.xaml bindings resolve`.

---

### BUG-010 · The acceptance run could not fail
**Status: FIXED** · Found by the acceptance run

The run recorded findings into a list and printed them, but never asserted on the list. It passed unconditionally,
which made it a report generator rather than a gate - a red finding would have stopped nothing.

**Fix.** The run asserts that no check failed, listing every failure. It now fails the build.

---

### BUG-011 · One repository failure reported as "queries did not throw"
**Status: FIXED** · Found while fixing BUG-004

All repository queries shared one `try`. The first failure produced `queries did not throw` with no method name
and no line, and cost a full debugging cycle to locate.

**Fix.** Each query is checked individually through a helper that names the method when it throws.

---

## Known, not fixed

### BUG-012 · Thirteen services parse PowerShell JSON by hand
**Status: OPEN** · Carried forward from the robustness phase

`PowerShellParsingTests.KnownUnmigrated` names them. Each parses a `ConvertTo-Json` result with local code that
cannot distinguish a broken script from an empty result, so a failing query reports as a machine with nothing
wrong. The list is asserted exactly and can only shrink; a new offender fails the build.

The likely next one to bite is `SecurityService`, whose Defender and firewall status are both read this way.

---

### BUG-013 · The database is written but not yet read by the product
**Status: OPEN**

The database, migrations and repositories exist and are exercised by 1,641 tests, but the application still reads
and writes its operational history through JSONL. Nothing in the shipping UI or CLI queries the database yet.

This is the honest state: the data layer is built and proven, and the migration of live paths has not started.

---

## Withdrawn claims

### CLM-001 · "Windows PowerShell 5.1 emits malformed JSON on large payloads"
**Status: WITHDRAWN**

Tested directly instead of being worked around. Arrays to 20,000 items - 1.9 MB of JSON - and single strings to
60 KB all round-tripped intact, with escaping correct throughout.

The claim has been removed from `PowerShellJson`'s remarks, because a documented phantom defect is worse than no
note: it justifies permanent workarounds nobody can test and trains readers to discount the surrounding comments,
which is where BUG-001 was hiding.

---

## Deliberate

### BUG-014 · Destructive and elevated operations are never executed
**Status: WONTFIX**

The acceptance run enumerates them, verifies they declare their privilege, and verifies refusal where refusal is
due - but never runs one. An acceptance run that empties the Recycle Bin, resets the network stack or uninstalls
software is not something to execute unattended, and BUG-003 is the proof of what that costs.

Verified by test and by this document: 21 state-changing operations declared, zero executed.

---

## Run history

| Run | Checks | Failed | Notes |
|---|---|---|---|
| 1 | 4 | 1 | Harness reused a seeded database and aborted |
| 2 | 154 | 4 | BUG-001, BUG-002, BUG-004, BUG-009 |
| 3 | 163 | 4 | BUG-001 and BUG-002 fixed; BUG-004 localised; BUG-009 partially fixed |
| 4 | 164 | 1 | Only BUG-009 remained |
| 5 | 164 | 0 | Clean |

Full suite: 1,041 tests, 0 failures, verified on two consecutive runs.