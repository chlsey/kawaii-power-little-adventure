# Navigator 3 large-room and wide-corridor performance / QA-76

Frozen QA-50 + saved QA-74 Navigator 3 completed **46/100 very large open-room tests** and **92/100 two-medium-room tests with a wide corridor**. Within 60 seconds the scores were 18/100 and 76/100. Sensor exit discovery reached 55/100 and 92/100 by the full 120-second deadline. These are different fixtures, not a matched comparison with earlier generated-dungeon or corner scores.

## Conditions

The requested order was preserved: 100 large-room scored cases, then 100 wide-corridor scored cases. Both begin with fresh observed memory and a hidden exit. The normal evaluation supplies no layout coordinates or known route to the navigator or learned policy. Completion requires the real Unity exit trigger.

| Suite | Nominal geometry | Seeds | Placement |
| --- | --- | --- | --- |
| Very large open | One 100x100-unit rectangle | 550000-550099 | Random spawn/exit in the inner 94x94 area, at least 60 units apart |
| Two medium rooms | Two 24x24 rooms; straight corridor 6 wide and 12 long | 551000-551099 | Random spawn in the first room and exit in the second |

Walls are 0.2 units thick: the large room has 99.8 units clear between opposite wall faces; each medium room has approximately 23.8, and the corridor approximately 5.8 clear. Each suite has 25 cases per quarter-turn. These are seeded placements on controlled rectangular layouts, not 200 independently generated dungeons. No enemies, puzzles, keys, loot, or internal room obstacles are tested.

The controller matches prior dungeon tests: scale (0.6,1,0.6), local radius 0.3 / world radius 0.18, local height 1.6, skin width 0.08. Vision is 12 units, waypoint cap 10, and the cap is 120 game seconds / 1,200 actions. The local-waypoint-v1 contract is unchanged at 134 observations / two movement outputs. Reward is zero; there are zero new training episodes or weight updates. The runtime fixture expands the drill floor and disables its old perimeter without saving those changes to the scene.

## Results

| Metric | Large open, 100 cases | Two medium + wide corridor, 100 cases |
| --- | ---: | ---: |
| Exits within 60 game seconds | 18 | 76 |
| Exits within 120 game seconds | 46 | 92 |
| Sensor exit discoveries by 60 seconds | 24 | 82 |
| Sensor exit discoveries by 120 seconds | 55 | 92 |
| Successful game seconds, mean | 69.69 | 43.54 |
| All-case capped game seconds, mean | 96.86 | 49.66 |
| Actions | 96859 | 49660 |
| Actions without a waypoint | 27444 | 13354 |
| Actions without a waypoint, % | 28.33 | 26.89 |
| Waypoint assignments | 10687 | 3413 |
| Waypoint arrivals | 10462 | 2726 |
| Assignments / 100 guided actions | 15.40 | 9.40 |
| Premature interruptions | 148 | 590 |
| Interrupted assignments, % | 1.38 | 17.29 |
| Low-movement guided actions | 1230 | 4320 |
| Existing stationary/stuck windows | 290 | 314 |
| Cases with stationary/stuck windows | 27 | 40 |
| Recovery attempts | 138 | 518 |
| Planner invocation mean, ms | 3.98 | 1.04 |
| Planner invocation p95, ms | 27.96 | 5.72 |

"Discovery" is the first grid-ray exit hit or semantic exit-memory observation. This telemetry does not split those two channels, so a discovery is not proof that Navigator 3 has selected a semantic exit goal. The stuck metric includes stationary waiting; it is not a count of distinct physical collisions. Low movement means less than 0.02 units per action.

| Rotation | Large-room exits | Wide-corridor exits |
| --- | ---: | ---: |
| 0 degrees | 12/25 | 25/25 |
| 90 degrees | 10/25 | 20/25 |
| 180 degrees | 12/25 | 22/25 |
| 270 degrees | 12/25 | 25/25 |

These rotation groups contain different seeded placements; they are descriptive, not matched rotation ablations.

## Missing guidance and turnover

| State recorded while no waypoint was assigned | Large open actions | Wide-corridor actions |
| --- | ---: | ---: |
| blocked | 0 | 679 |
| exploring | 5351 | 3267 |
| planning | 22093 | 9408 |

All unguided actions receive zero movement in the existing adapter. The planning iterator advances once per action; waiting therefore consumes the episode deadline. An exploring label can remain while a search or waypoint handoff is pending. It does not establish that the actor has a current instruction. See the per-action and event records rather than interpreting that label as movement.

In large rooms, median assigned waypoint distance was **1.99 units**, with median **5 guided actions per waypoint version**. The wide-corridor equivalents were **2.17 units** and **6 actions**. Active terminal instructions are included in the latter measure. Frequent assignments should be read alongside actual arrivals and premature interruptions: finishing a short waypoint is different from discarding a valid one.

## Where attempts fail

Large rooms: **45 failures before sensor exit discovery and 9 after discovery**. Failed terminal states were {"exit": 1, "exploring": 36, "planning": 16, "recovering": 1}. Cases with a persistent blocked tail: 0. Failed attempts travelled a mean 285.52 units. Across all large-room actions, **81.51%** ended within two units of an outer wall centreline; among failed cases this was **84.66%**. This is evidence of perimeter-heavy exploration, not a direct measurement of full area coverage. Successful path length averaged 2.23 times the straight spawn-to-exit distance.

Wide corridor: **96/100 entered the connecting region and 96/100 entered the far room**. A crossing means the actor centre reached the corresponding doorway plane, using a 0.1-unit boundary tolerance. Failures ended in {"exit_room": 4, "starting_room": 4}. Failures before/after sensor discovery were 8/0; failed terminal states were {"blocked": 2, "exploring": 4, "planning": 1, "recovering": 1}. Persistent blocked tails occurred in 2 cases. Per-case distances, statuses, raw terminal frontiers and post-discovery state counts are retained in the navigation audits. A raw frontier count alone does not prove physical reachability or candidate eligibility.

The large-room traces point to exploration coverage as the main next target: frequent short goals mostly end in arrival, but the actor spends most actions near the perimeter and often times out before detecting the exit. The wide connecting passage itself was crossed by every attempt that entered it (96/96); the remaining failures occur in rooms. Its 17.29% premature interruption rate and 4320 low-movement guided actions still show substantial recovery work despite high completion. These observations do not isolate navigator choices from learned steering; the controls below validate physical routes, while the scored runs measure the combined system.

## Controls, timing and integrity

Before scoring, separate known-route controls passed **4/4 per suite**, covering four rotations. These controls use explicit layout waypoints with capped direct steering to validate the floor, controller, corridor and real exit trigger; their successes are not counted in the 200 Navigator 3 cases. After both scored batches, the first failed seed per rotation was replayed in that same explicit known-route mode. Layout records match their scored counterparts exactly. The full control counts are in [results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-navigator3-room-scale-20261117-202235/result.json).

| Selected failure controls | Known-route completions | Seeds |
| --- | ---: | --- |
| large_open | 4/4 | 550000, 550003, 550006, 550021 |
| medium_wide | 2/2 | 551002, 551009 |

Planner timing measures `QaNavigator3.Advance`, including its knowledge update. It excludes sensor capture outside that call, PPO inference, bridge/editor overhead and fixture construction. Largest observed calls were 106.92 ms in large rooms and 45.80 ms in the wide-corridor suite. Every call stayed within 64 planning queries / 256 expansions. Those counters do not by themselves bound all CPU work.

QA-50 SHA-256: `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; 656,793 model steps / 25,610 optimizer epochs / 4,700 training lineage episodes. In-memory weights, counters, checkpoint bytes and all run-owned source hashes verified unchanged. Project settings were restored. Navigator 1 remains selected; this task does not select or deploy a new pairing.

Reproduce with `python Training/evaluate_navigator3_room_scale.py`. [Campaign](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-navigator3-room-scale-20261117-202235/campaign.json), [results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-navigator3-room-scale-20261117-202235/result.json), [large-room audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-navigator3-room-scale-20261117-202235/large_open-evaluation/navigation-audit.json), [wide-corridor audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-navigator3-room-scale-20261117-202235/medium_wide-evaluation/navigation-audit.json). Run-owned C# / Python sources, layouts, episodes, compressed action/event traces and terminal maps are retained beside them. Runtime Unity logs remain local under `Logs/qa76-navigator3-room-scale/20261117-202235/`.

## Wall-guidance follow-up

The [offline wall-distance audit](navigator3-wall-guidance-report.md) reuses these 200 cases. Missing-waypoint rates within 0.5 units of a wall versus at least five units away are 32.67% / 8.73% in the huge room and 30.89% / 7.61% in medium rooms with corridor actions excluded. Exploration arrivals dominate gap onsets; rare post-discovery waits last up to 64 simulated seconds. No new runs or behavior changes.
