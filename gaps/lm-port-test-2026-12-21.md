# LM port test, 2026-12-21

Purpose: find where the framework stands by building the original Logic Module (LM) scripts with the ForeSite adapter.

## Which system each original targets

All five distinct originals are ForeSite Edge ACL Python scripts (`well_service.get_setpoint_data` / `send_setpoint_data`, `Quantity.*`, `RPOC_BASIC_SP` and VSD control groups). None targets CygNet.

| Original | Built here | Result |
|---|---|---|
| `tgt_fillage_phaseone` (SPM) | Yes, from scratch | Logic matches the original; live setpoint reads fail (gap 42) |
| `vsd_tgt_fillage_phaseone` (Hz) | No | Needs Hz setpoints and sheave-ratio math |
| `unico_tgt_fillage_phaseone` | No | Needs the UMIN/UMAX/TPMPFIL group and the Gibbs method |
| `rodbuckling` | No | Needs enum setpoints and the Lufkin speed-config group |
| `rotaflex_tgt_fillage_phasetwo` | No | Needs lookup table, alarm input, device-type attribute input, STA setpoints, watch-and-revert loop |

The three assessed-only rows come from the earlier analysis, not from an authoring attempt.

## SPM build

Authored through the authoring API on a scratch draft: 7 inputs (two history averages, two optional current inputs, three setpoints), 1 audit, 9 calculations (3 bool), 14 rules, a MinFillage alarm and `clearAlarms`. It saves with no validation errors.

Differential test: 3,000 generated cases run through `rules-preview` and through a line-for-line port of the original decision logic. Result: 2,860 matched, 140 differed, 0 run errors. All 140 differences come from one bug in the original: `allowed != -1 & toggle == False` is parsed by Python as a chained comparison, so the cycles and run-time sanity checks are silently skipped when `allowed` is 0 with the toggle off, or when `allowed` is 1 with the toggle on. The module applies the check in those cases. No other differences.

Other deviations from the original, all in the shipped sample `vsd-target-fillage` and not in the original: a once-a-day guard, a span-floor clamp on the cycles and run-time reductions, and `value > 0` on the SPM history.

Original behaviours a port has to decide on: a missing history average or missing yesterday value crashes the SPM original (TypeError); run time yesterday arrives from ForeSite in seconds while the original compares hours.

## Live ForeSite reads (via the app, read-only)

- Quantity discovery (`CurrentValues`) lists `CurrentSPM`, `PumpFillage`, `AveragePumpFillage`, `AverageSPM`, `CyclesYesterday`, `RunTimeYesterday`, `IdleTimeYesterday`.
- RPOC-00007: fillage 99.6%, SPM 11.48 (83 samples), 12 cycles, run time 24,540 s.
- AEPOC2: PumpFillage history empty.
- `Points` capability: not supported. `WellTrend` discovery returned 400 without whole-second times; not retried.
- All three setpoint inputs fail on all three wells with `FORESITE_SETPOINTS_ERROR`. Cause not confirmed. Likely the unit does not serve setpoints (see gap 14) or the `SetPoints` group name does not match the controller type. The ForeSite error text is cut off in the app.

## Not done

- `rules-submit` was not run on any draft, and no live preview succeeded (gap 42).
- A differential test against the original logic exists only for SPM. VSD Hz, Rotaflex phase 2 and the others have scenario checks only.
- The test harness (generator, comparer) stays outside the repo because it re-implements customer script logic.

## The other four originals (update)

All five originals are ForeSite Edge scripts; none targets CygNet.

| Original | Rebuild | Scenarios | Notes |
|---|---|---|---|
| SPM (`tgt_fillage_phaseone`) | from scratch | 6 of 6, 3,000-case differential | See above. |
| VSD Hz (`vsd_tgt_fillage_phaseone`) | from scratch | 8 of 8 | Same precedence bug as SPM. Sheave math as calculations (`PuMaxSpeed`, `AvgFreq`). Element names `VFDMinFrq`/`VFDMaxFrq`/`IdealPF` picked from the original's fallback lists (gap 49). |
| UNICO | shipped sample `unico-target-fillage` | 33 of 33 | Multi-setpoint action groups with invariants. Gibbs method is a text setting (gap 52). Not rebuilt from scratch. |
| Rod buckling | shipped sample `rod-buckling-downstroke-speed` | 20 of 20 | Original not yet compared line by line against the sample. |
| Rotaflex phase 2 | from scratch | 12 of 12 | Substitutes: unit speed table (gap 50), active alarm count (gap 51), controller type (gap 52) as settings; yesterday's mean speed in run state (gap 53); the in-run watch loop becomes a revert on the next run (gap 54). 7-member action group for the STA write. |

Live preview of SPM, VSD Hz, UNICO and Rod buckling: every one stops at the setpoint inputs (gap 42). History and current reads work.
## Corrections to earlier notes

Setpoints are no longer a fixed catalogue. Since #849 a setpoint is declared as `Group:Element` (or `Group#Ordinal:Element`) with a unit, and a missing group or element fails with `EXECUTION_INPUT_SETPOINT_MISSING`. A blank unit fails with `FORESITE_SETPOINT_UNIT_MISSING`. Values are always quality `Uncertain`, timestamped at retrieval.
