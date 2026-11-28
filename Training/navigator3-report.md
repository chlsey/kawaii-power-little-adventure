# Navigator 3 implementation and evaluation

Navigator 3 explores observed space, remembers discovered objects, and prioritizes a reachable exit. It is deterministic; QA-50 remains the unchanged local movement policy. The corrected QA-74 policy evaluation completed **62/100 exits**, compared with **49/100** for saved Navigator 1. Navigator 1 remains selected; Navigator 3 is saved as a separate candidate.

## Matched two-room results

All 100 seeds (530000-530099) use two real generated 20x20 rooms in a 100x100 area, four quarter-turn orientations (25 cases each), a 60-second/600-action cap, no enemies/puzzles/loot, zero reward, and deterministic frozen QA-50 inference. Spawn, exit, orientation and every generated floor position match the baseline to millimetre precision. These are reused diagnostic layouts.

| Metric | Navigator 1 / QA-67 | Navigator 3 / QA-74 |
| --- | ---: | ---: |
| Actual exit completions | 49/100 | 62/100 |
| Exit discoveries | 51/100 | 67/100 |
| Completion after discovery | 96.08% | 92.54% |
| Assignments / 100 guided actions | 24.83 | 16.34 |
| Premature interruptions / assignments | 2,784/5,601 (49.71%) | 1,206/4,156 (29.02%) |
| Actions without guidance | 44.73% | 38.32% |
| Stuck windows | 504 | 227 |
| Planner invocation time, mean | 10.21 ms | 0.80 ms |
| Planner invocation time, p95 | Not recorded | 3.51 ms |
| Shared successful cases, mean game time | 19.46 s | 29.95 s |

There are **33 gained exits and 20 lost exits**. The descriptive exact paired two-sided test gives p=0.098; this reused set does not establish an improvement on unseen generic levels. On the 29 cases both versions complete, Navigator 3 takes longer despite its faster planner. Planner timing includes map maintenance and diagnostic callbacks, and excludes sensing, policy inference and bridge overhead.

## Churn and remaining failures

The navigator issued 4,082 route instructions and 74 backtracks. It recorded 2,839 route arrivals and 30 backtrack arrivals. Every assignment is accounted for as an arrival, interruption or active instruction at episode end.

Most remaining interruptions are `segment_invalid` (977/1,206, 81.0%), followed by 228 progress stalls and one exit discovery. Four routes with no usable waypoint entered bounded recovery. There were no below-floor terminal positions. All planning calls respected 256 expansions and 64 planning physics queries; sensing is outside that query count.

Missing guidance remains substantial: 13,839 actions carry the planning label, 1,269 the exploring label and 695 blocked. Status labels can persist during a retained search/waypoint handoff; they do not alone identify the cause of every wait. The cursor regression verifies that long waypoint scans retain progress across action boundaries.

Direct waypoint steering clears **30/38** policy failures; eight still fail with the same observed-only navigator. Reference layouts also match their original cases. This suggests local movement remains a bottleneck, alongside unresolved perception/planning/controller interactions; a failed reference is not proof of a single cause.

## Verification and preservation

Five new direct scenarios / 17 assertions pass: semantic memory and instruction retention, wall-adjacent scaled start, blocked/reset state, exploration around a partition to a hidden exit trigger, and a long remembered winding route requiring multiple waypoint-scan batches. Direct fixtures simulate object markers and prior map knowledge where stated. The generated-dungeon benchmark counts only the game's completion event.

The five existing Navigator 1 regression scenarios also pass (57 assertions). Combined direct verification: **10 scenarios / 74 assertions**. Final model weights, optimizer/timestep counters and run-owned source hashes are unchanged; project settings are restored and owned Unity processes have ended.

The [candidate archive](../SavedModels/qa/local-waypoint-v1/pairings/navigator-3/pairing.json) retains a separate QA-50 checkpoint copy, source snapshots, hashes and evidence. [Navigator 1 and Navigator 2](../SavedModels/qa/local-waypoint-v1/pairings/README.md) remain preserved. Full [campaign](../SavedModels/qa/local-waypoint-v1/diagnostics/qa74-navigator3-20261117-031929-evaluate/campaign.json), [results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa74-navigator3-20261117-031929-evaluate/result.json) and [assignment audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa74-navigator3-20261117-031929-evaluate/navigation-audit.json) are retained alongside the sources.

## Earlier iterations

- [Initial halted evaluation](../SavedModels/qa/local-waypoint-v1/diagnostics/qa73-navigator3-20261117-022518-evaluate/campaign.json): two timeouts exposed excessive fine-grid work near walls. Restrict refinement to ambiguous connections and cache physical edge checks.
- [Four-case pilot](../SavedModels/qa/local-waypoint-v1/diagnostics/qa73-navigator3-20261117-022930-verify/result.json): 0/4 exits (Navigator 1 also 0/4), 1/4 direct-steering exits. Floor-level exit centres were occluded by the floor in semantic sensing; target the closest collider surface instead.
- [QA-73 full policy pass](../SavedModels/qa/local-waypoint-v1/diagnostics/qa73-navigator3-20261117-023837-evaluate/campaign.json): 50/100 exits, 63 discoveries, 16.20 assignments/100 guided actions and 44.47% missing guidance. Stop failure replays after 27 completed cases when the audit exposes restarted waypoint scans. QA-74 retains scan progress, bounds recovery from unusable routes, invalidates failed-search caching on observed object/body changes, and checks nearby semantic props physically. These changes are measured together.

## Use and limits

Run `python Training/evaluate_navigator3.py --mode evaluate`. Current output lives under `SavedModels/qa/local-waypoint-v1/diagnostics/qa74-navigator3-*`. In the single-room waypoint environment enable both `waypointNavigation` and `navigator3`; the two-room session accepts `observed_navigation: true` and `navigator3: true`. The [system design](PCG-system-design.md#navigator-3-candidate) describes the interfaces and lifecycle.

Memory is attempt-local. Keys and chests need `QaSemanticTarget` annotations; this version remembers them without collecting items or solving puzzles. It assumes flat generated dungeons and walk-in exits. Semantic sensing can discover exits between historical policy rays, so this comparison measures the sensing/navigation combination. There is no new training, curriculum advancement, automatic selection or game-demo model deployment.

## Corner follow-up

The separate [QA-75 corner evaluation](navigator3-corners-report.md) completes 44/100 controlled fixtures. All 56 failures stop before exit discovery after nearby raw frontiers are excluded; the 0.75-unit width group completes 0/20, while the 2-unit group completes 20/20. This exposes a frontier-selection limitation despite the earlier two-room result. Navigator 3 and QA-50 remain unchanged.

## Room-scale follow-up

The separate [QA-76 room-scale evaluation](navigator3-room-scale-report.md) tests 100 very large open rooms and 100 two-medium-room layouts joined by a wide corridor, with frozen QA-50 and unchanged Navigator 3. It reports both 60-second and 120-second scores, discovery, guidance states, waypoint turnover and spatial progress. These fixtures differ from the earlier generated two-room benchmark.

## No-waypoint retreat follow-up

The current candidate includes [QA-77 guarded no-waypoint recovery](navigator3-retreat-report.md). A targeted fourteen-case frozen pilot improves exits 5 -> 8 with no losses; the earlier QA-74/75/76 scores above remain historical results for the saved original implementation. The original pairing is preserved and Navigator 1 remains selected. Long planning waits and some corner failures remain.

## Full retreat benchmark

The [QA-78 full recovery evaluation](navigator3-retreat-full-report.md) compares the unchanged guarded retreat with the original Navigator 3 on all 300 controlled QA-75/76 cases. Completion, missing guidance, regressions and cases outside the targeted pilot are recorded separately. This adds no training or automatic model/navigator selection.
