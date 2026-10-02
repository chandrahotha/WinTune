# 001 — Motion and visual polish pass for the WinTune UI (both windows)

- **Status**: DONE (executed in the same session, from the working tree at commit d97a3b6, which already carried uncommitted UI edits)
- **Commit**: d97a3b6
- **Severity**: HIGH (button motion), MEDIUM (window entrances, health pill, tooltips), LOW (type scale, focus ring, carding)
- **Category**: Physicality & origin, Missed opportunities, Cohesion & tokens, Accessibility
- **Source**: `improve-animations` audit (Emil Kowalski's motion philosophy)

## Problem (each finding confirmed at its file:line before this plan was written)

| # | Severity | Location | Finding |
|---|----------|----------|---------|
| 1 | HIGH | `src/WinTune/Resources/Styles.xaml` — all 3 button templates | Hover/press feedback were instant property swaps in `ControlTemplate.Triggers`. No transition, no press motion — every button hard-jumps state. |
| 2 | MEDIUM | `MainWindow.xaml:1`, `AdvancedToolsWindow.xaml:1` | Windows pop open with no entrance transition. |
| 3 | MEDIUM | `Styles.xaml` — `Pill` style | Green tint hardcoded regardless of `HealthTone`; Warning/Bad health rendered amber/red text on a green pill. |
| 4 | MEDIUM | `Styles.xaml` — no `ToolTip` style | Tooltips rendered stock light chrome — the last bright unthemed surface. |
| 5 | LOW | `MainWindow.xaml` | Tile titles at `FontMeta` (11px) inside 68px action tiles; panel heading hardcoded `FontSize="16"`, off the published type scale. |
| 6 | LOW | `Styles.xaml` — implicit `TextBox` style | No keyboard-focus indicator. |
| 7 | LOW | `AdvancedToolsWindow.xaml` — tools list | List floated bare while every other panel is carded. |

## Target values

- **Easing**: `CubicEase EasingMode="EaseOut"` everywhere (WPF's closest to a strong ease-out).
- **Durations**: hover wash 120ms in / 150ms out; press wash 80ms in / 120ms out (press snaps faster than it releases); window fade 220ms.
- **Washes**: hover `#14FFFFFF` (~8% white), press `#19FFFFFF` (~10%, stacks with hover on press). Driven by `DoubleAnimation` on `UIElement.Opacity` — always animatable, GPU-composited, retargets mid-motion (SnapshotAndReplace), so spamming never restarts from zero.
- **Windows**: `Opacity="0"` in XAML + `Loaded` EventTrigger → 0→1 over 220ms.
- **Pill**: background `#1A2439`, border `CardBorderHover`; tone stays in the text colour via the existing `HealthTone` triggers.
- **ToolTip**: `#1A2439` background, `CardBorderHover` border, `TextPrimary` foreground, `FontMeta` size, padding `10,6`, `CornerRadius="8"`.
- **Type**: tile titles → `FontHeading` (14); heading → `FontTitle` (18). SYSTEM DRIVE / UPTIME value margins `0,4`→`0,6` for spacing consistency.
- **TextBox**: accent border on `IsKeyboardFocused`.

## Steps taken

1. `Styles.xaml` — `Pill` neutralised.
2. `Styles.xaml` — `ActionButton`: template root wrapped in a `Grid`; `HoverWash`/`PressWash` borders (`Opacity="0"`, `IsHitTestVisible="False"`); triggers keep their `Setter`s and gain Enter/Exit actions animating the washes. Disabled/keyboard-focus triggers unchanged.
3. `Styles.xaml` — `SubtleButton`: same washes (`CornerRadius="8"`); hover keeps Foreground/Border setters, background setters dropped.
4. `Styles.xaml` — `CancelButton`: same washes (`CornerRadius="10"`); background setters dropped.
5. `Styles.xaml` — dark `ToolTip` style; `TextBox` keyboard-focus trigger.
6. `MainWindow.xaml` — fade-in trigger + type-scale fixes + margin consistency.
7. `AdvancedToolsWindow.xaml` — fade-in trigger + tools list wrapped in a `Card`.

## Boundaries

- No code-behind or service changes — chrome and motion only.
- NOT animated (motion audit frequency rules call for instant responses): console auto-scroll (high-frequency appends), ListBox hover/selection, busy bar (3px state indicator).
- No new dependencies; no layout changes beyond the card wrap and template-root wrappers named above.

## Verification

- **Mechanical**: `scripts/build.ps1` exits 0 (restore + build + test); `scripts/publish.ps1` produces `artifacts\publish\win-x64\WinTune.exe`. Locked-exe conditions checked for and resolved before building (stop any running WinTune process first).
- **Feel check** (needs human eyes on the exe): hover lightens smoothly (~120ms), press sinks to a clearly stronger wash, spamming hover/press never restarts from zero, both windows fade in over ~220ms, the header pill no longer reads green at Warning/Bad, tooltips render dark and rounded.
- **Done when**: build and tests pass and the rebuilt exe launches.
