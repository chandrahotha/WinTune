# WinTune — UX / UI Review

**Method:** static reading of all four XAML views, the style sheet, the three theme dictionaries,
`MainViewModel` and the code-behind. **No UI was rendered or run** — the Linux test host cannot start WPF, so
every observation below is unverified at runtime and belongs in `docs/QA_MATRIX.md`.

---

## 1. What exists today

Four views, no `UserControl`, no menu bar, no status bar, no tray, no notification surface.

| View | Lines | Content |
|---|---|---|
| `MainWindow.xaml` | 898 | Brand header + 6 subsystem tiles + 49 operation tiles + search + 7 category filters + **6 review tabs** + splitter + activity rail + bottom tool strip |
| `AdvancedToolsWindow.xaml` | 68 | 14 allowlisted MMC consoles, OPEN/CLOSE |
| `UI/WinTuneDialog.xaml` | 54 | The single themed modal; scrolling message; OK/YES/NO |
| `App.xaml` | 13 | Theme + styles + converter |

Tabs, in order: **FINDINGS · STORAGE · STARTUP · HISTORY · LICENSE & PRO · SETTINGS** (`MainWindow.xaml:390,
437, 473, 525, 569, 614`). All six carry `AutomationProperties.Name`.

### What is already good

- **Theme system is real and complete.** 29 keys in each of Dark/Light/HighContrast; HighContrast maps to
  `SystemColors`; swap is a single dictionary replacement appended at the head of `MergedDictionaries`
  (`ThemeManager.cs:91-112`), so a live toggle does not disturb style ordering.
- **Zero literal structural colours in views and zero `StaticResource` brush references.** Every brush in
  `MainWindow.xaml`, `AdvancedToolsWindow.xaml` and `WinTuneDialog.xaml` is `DynamicResource`. The
  "themes are dynamic" invariant holds.
- **Destructive confirmations genuinely default to No** and No receives focus (`WinTuneDialog.xaml.cs:22-29`);
  every cockpit confirmation routes through `IDialogService`; the only `MessageBox` is the crash path
  (`App.xaml.cs:135-139`).
- **Empty states are written for every review list except the paid-feature list.**
- **Accessibility plumbing exists**: F5/Escape key bindings, 2 access keys, `AutomationProperties.Name` on 30+
  controls, 3 polite live regions, keyboard-focus borders on 6 of 8 button styles.
- **DPI**: PerMonitorV2 in the manifest, work-area re-fit on source-initialized **and** DPI change
  (`MainWindow.xaml.cs:123-174`), 880×480 minimum, wrapping filters and `WrapPanel` action grid.

---

## 2. Defects, with severity

### Medium — DPI gaps on secondary windows
`AdvancedToolsWindow` and `WinTuneDialog` have no `FitToWorkingArea` and no `OnDpiChanged`
(`AdvancedToolsWindow.xaml.cs:8-53`). At 200% scaling the work height is 540 DIP; the dialogs need more than
that with their margins, so the OPEN/CLOSE footer and the dialog action row can fall outside the work area.

### Medium — Duplicate cockpit tiles for the same operation
`MainViewModel.cs:374` ("SECURITY") and `:384` ("SECURITY POSTURE") are wired to `SecurityCommand` and
`SecurityPostureCommand`, which are the **same delegate** (`:309`, `:311` both construct
`new AsyncRelayCommand(SecurityAsync, …)`). Two tiles, one capability, two subtitles.

### Medium — Keyboard focus invisible in two places
`MainWindow.xaml:784-800` re-implements `ListBoxItem` for the live feed and defines **only** `IsMouseOver` and
`IsSelected` triggers — no `IsKeyboardFocused` — while nulling `FocusVisualStyle`. Because an explicit style
replaces the implicit one, keyboard users lose the focus indicator on the activity feed. `Styles.xaml:67-77`
(`SearchBox`) does the same for all three text boxes, shadowing the implicit `TextBox` focus trigger at `:463-475`.

### Medium — Accessibility coverage is thin
Only 2 access keys exist app-wide (`_REFRESH`, `_CANCEL`). Five interactive buttons have no
`AutomationProperties.Name`: `MainWindow.xaml:687, 688, 689, 690, 891`. No `AccessKey`, `TabIndex`,
`KeyboardNavigation`, `HelpText` or `LabeledBy` anywhere. No live region on any list or empty state, so a screen
reader is never told when the activity feed grows or a list empties.

### Medium — The type scale is declared and then bypassed
`Styles.xaml:5` declares "a deliberate, small set of sizes", but `MainWindow.xaml` contains **82 hard-coded
`FontSize` values across 13 distinct sizes** (7.5 … 22) against the 5 declared values, plus 4 hard-coded font
families (`Consolas` variants at `:670, 776, 818, 867`). `FontDisplay` is unused.

### Medium — A literal structural colour in a view
`MainWindow.xaml:702` applies a `#2DD4BF` drop shadow to the footer version text — not theme-aware, wrong in
Light and High Contrast. This is the one violation of the theme-dynamic invariant the audit found.

### Medium — Styling duplication
Five near-identical button templates (`Styles.xaml:150-225, 286-356, 371-440, 494-512, 558-600`) each re-declare
the same Grid + wash + storyboard pattern with inconsistent geometry (CornerRadius 10/8/10/8/6) and
inconsistent disabled treatment (colour+opacity vs opacity-only, 0.5 vs 0.45). The 4-value tone `DataTrigger`
is copied **13 times** in `MainWindow.xaml`. 14 inline `<Style>` blocks live in the view.

### Low — Settings consistency
`ToggleThemeCommand` (`MainViewModel.cs:341`) has no `CanExecute`, so the header theme button works during an
operation while the equivalent SETTINGS buttons are disabled. The pipe-capture checkbox is refused while busy
but is not visually disabled.

### Low — Dead UI surface
`ConsoleLines` is maintained (`MainViewModel.cs:847, 981, 989`, trimmed at `:878`) and **bound nowhere**;
`HasConsoleLines`, `HasHistory`, `SystemDrive`, `UptimeLabel`, `StatusBand`, `StatusReport`, `LicenseTone`,
`ActionItem.ElevationBadge`, and unused styles `CardInteractive`, `ConsoleLineText`, `SectionLabel`,
`FontDisplay`, `GridLine` are all unbound or unused.

### Low — Window geometry is not persisted
`UiPreferences` carries theme, pipe and reports only (`ThemeManager.cs:37-52`), so every launch resets to
1560×960 and the user re-drags the splitter.

### Low — Non-actionable lists
All six review lists are selectable `ListBox`es with **no `SelectedItem` binding anywhere** — rows look
interactive but clicking does nothing.

### Low — Stale UI documentation
`docs/KNOWN_LIMITATIONS.md:30-32` still says "there is still no general settings screen" and "the only
persisted UI preference is the theme", both now false.

---

## 3. Recommended visual direction

The current direction is right: a calm telemetry header, subsystem tiles, a dense 49-tile action grid, a
splitter-isolated activity rail, and tabs for review. It reads as a system-administration console, not a PC
cleaner. Keep it.

**Four changes would make it unmistakably professional:**

1. **Make the tabs the primary navigation and give them access keys.** Six tabs with `_FINDINGS`–`_SETTINGS`
   and `Ctrl+Tab`, so keyboard users can navigate without the mouse. This is the cheapest high-value a11y win.
2. **Consolidate the controls into three chrome archetypes**: primary, subtle and destructive — built once from
   one template with a `Chrome` attached property. Removes ~300 lines of copy-paste and the disabled-state drift.
3. **Promote the operational record to a first-class surface.** The activity rail is currently a log nobody can
   reason about; the history tab is a list. A "what happened, what changed, was it verified" summary per run is
   the product's identity made visible.
4. **Add the evidence surface** the audit found unreachable (see [FEATURE_GAP_ANALYSIS.md](FEATURE_GAP_ANALYSIS.md)
   §2) inside FINDINGS as a collapsible panel rather than as a seventh tab — the architecture can absorb it
   without new navigation.

**Do not add** a wizard per operation, a dashboard score, or a "one-click fix everything" affordance. All three
contradict the product promise.

---

## 4. UI work that must precede any visual claim

`docs/QA_MATRIX.md` carries **50 unchecked items**. Of those, these are UI-blocking and none can be verified on
Linux:

- [ ] themes at 100/150/200% DPI and across monitors, including light and high-contrast
- [ ] 880×480 minimum: every tile reachable by scrolling, filters wrap
- [ ] focus visible on every control, including the activity feed and search boxes
- [ ] screen-reader announcement of operation status and result
- [ ] every destructive confirmation uses the themed dialog, defaults to No
- [ ] Escape cancels, F5 refreshes, access keys work
- [ ] the two secondary windows fit their work area at 200%
- [ ] `AdvancedToolsWindow` and `WinTuneDialog` fit logic (currently absent)

Until those run on physical Windows 10 and 11, no UI statement in `PROJECT_STATUS.md` or `README.md` may be
described as desktop-verified.
