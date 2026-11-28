# Navigator 3 no-waypoint retreat / QA-77

Implemented a guarded retreat to previously reached space after sustained missing guidance. The final fourteen-case matched pilot improves **5 -> 8 exits**, with three gained and no previously successful cases lost. Both existing direct suites pass **10 scenarios / 74 assertions**. This is a deliberately targeted diagnostic sample, not a new 100-case completion estimate or evidence of generic-level reliability.

## Behavior

After ten consecutive completed unguided actions (one simulated second), Navigator 3 tries a previously visited position 2-4 units away. The entire segment must be observed and pass the normal capsule overlap/sweep checks. The lookup runs before pending search work can exhaust the 64-query budget. If no valid target exists it keeps normal planning/blocked behavior; it invents no unknown-space route.

The temporary retreat keeps discovered objects, exit knowledge, the current goal and pending search progress. Planning continues while the player moves. Retreat arrival resumes the pending search, or starts one if none is pending. Only one no-waypoint retreat is allowed until a normal route waypoint is assigned, and normal assignment clears temporary recovery state. Ordinary 0.1-0.2-second handoffs stay below the threshold; the existing guided-stall backtrack keeps its original 0.75-2-unit range.

`no_waypoint_recovery` identifies the new trigger; `escape_assigned` records the actual instruction. Neither event counts as game completion. QA-50 weights, the 134-input/two-output contract, rewards and curriculum remain unchanged. Navigator 1 stays selected; the original saved Navigator 3 pairing remains intact.

## Matched pilot

| Diagnostic subset | Actual exits | Actions without waypoint | Existing stuck windows | New retreats |
| --- | ---: | ---: | ---: | ---: |
| large_open | 4 -> 5 / 6 | 54.26% -> 48.59% | 109 -> 83 | 7 |
| medium_wide | 1 -> 2 / 4 | 33.63% -> 30.35% | 45 -> 33 | 7 |
| corners | 0 -> 1 / 4 | 98.29% -> 92.80% | 113 -> 80 | 6 |

- Large room: seeds 550001, 550005 (healthy controls), 550007, 550026, 550066, 550072 (long wall-adjacent post-detection waits); same 100x100 layout and 120-second cap as QA-76. Gain: **550026**. Both controls retain exactly 197 / 253 actions and trigger no new retreats.
- Medium rooms: seeds 551000 (healthy control), 551002, 551009, 551029 (recovery failures); same two 24x24 rooms / 6-wide, 12-long corridor and 120-second cap. Gain: **551002**.
- Narrow corners: seeds 540000, 540025, 540050, 540075, one per family at nominal width 0.75; same geometry and 60-second cap as QA-75. Gain: **540075**. Three still fail.

All layout fields from the baseline records match. No hidden geometry or oracle waypoints enter the policy or navigator. Every success uses the actual Unity exit trigger. The baselines are archived previous replays of these same seeds; the sample was declared before running the change and was selected to stress the observed failure mechanisms.

## Retreat verification and limits

All **20 new retreats** follow at least ten unguided actions, target an exact previously occupied position 2-4 units away, and restore more than 0.05 units of movement within five actions. **12 reach their retreat target; 7 are superseded by a newly available normal route; 1 later stalls again.** Restoring initial movement does not guarantee completing the retreat. No second no-waypoint retreat occurs before a normal route instruction is assigned. Every planner invocation remains within 64 queries / 256 expansions. Both existing direct suites pass, including blocked/reset behavior and bounded long-route waypoint selection.

The long planning delay remains. Maximum unguided streaks, before -> after: large room 64.0 -> 62.6 seconds; medium rooms 53.5 -> 48.0; narrow corners 58.1 -> 56.4. A retreat along a known wall does not guarantee useful new coverage or make an unfinished exit route cheap to compute. The one-retreat guard deliberately allows pending planning to finish rather than continually restarting it. Corner eligibility filters are unchanged, and a case can remain blocked after its retreat. This is a movement fallback, with partial measured benefit; it does not resolve every wall/corner failure.

## Initial iteration preserved

The initial version repeatedly cancelled the pending search after ten unguided actions. On the same fourteen cases, it produced large-room exits 4 -> 2/6, medium rooms 1 -> 3/4 and corners 0 -> 1/4, issuing 162 / 25 / 102 retreats. Its two lost large-room successes and repeated back-and-forth motion motivated the search-retention and one-retreat guard. That measured iteration is [preserved separately](../SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234120/result.json), including its sources and records; it is superseded by the implementation above.

## Integrity and reproduction

Run `python Training/evaluate_navigator3_retreat.py` to repeat this focused pilot. It runs the existing direct verifiers and fixtures, snapshots sources/settings, uses deterministic frozen QA-50 inference, compares exact recorded layouts and verifies retreat histories.

Checkpoint SHA-256 `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; unchanged 656,793 model steps / 25,610 optimizer epochs / 4,700 lineage training episodes. Zero new training or weight updates. Current/runtime snapshot source hashes match, prior QA-75/76 archives and the first pilot verify unchanged, and all project settings match their pre-run byte snapshots. Owned evaluator Unity/Python sessions have exited and the bridge listener is closed.

[Campaign](../SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234957/campaign.json), [results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234957/result.json), [final verification](../SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234957/final-verification.json), [implementation diff](../SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234957/navigator.patch). Each phase retains episode/layout records, compressed action/events and a recovery audit. Runtime Unity logs are local under `Logs/qa77-navigator3-retreat/20261117-234957/`.

## Full 300-case evaluation

The [QA-78 matched evaluation](navigator3-retreat-full-report.md) tests all 100 cases from each prior room/corner suite with this same implementation and frozen QA-50. It reports both gains and regressions, with the 286 cases outside this pilot separately. Use those full results when judging the fallback beyond the targeted fourteen cases.
