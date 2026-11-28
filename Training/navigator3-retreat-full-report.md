# Full guarded-retreat evaluation / QA-78

Completed all **300 frozen matched cases** with the exact QA-77 guarded Navigator 3: 100x100 open room **46 -> 49/100**; Two 24x24 rooms, wide corridor **92 -> 91/100**; Corner fixtures **44 -> 51/100**. Interpret each layout group separately; aggregate completion can hide regressions. No algorithm, policy, reward or curriculum changes were made during this evaluation.

## Conditions

The room suites replay QA-76 seeds 550000-550099 and 551000-551099 with their original 120-second / 1,200-action cap. Geometry is one 100x100 room, or two 24x24 rooms joined by a straight 6-wide / 12-long corridor (approximately 5.8 clear). The corner suite replays QA-75 seeds 540000-540099 at its original 60-second / 600-action cap: four families, five nominal widths 0.75/1/1.25/1.5/2, 25 cases per family and 20 per width. Each suite has 25 cases per rotation. The actor, 12-unit vision, ten-unit waypoint cap, initial hidden exit, fresh observed memory and real Unity completion trigger match the baseline records.

No generator routes or oracle waypoints are supplied. These are controlled fixtures with varied placements/rotations, not 300 independent generated dungeons. The fourteen pilot cases overlap this evaluation; the 286 cases outside that pilot are reported separately. They were also present in the earlier diagnostic data, so they are not an independent holdout.

The baseline is the archived QA-75/76 replay, one recorded attempt per seed, rather than a newly repeated baseline campaign. Walls, route nodes, exits and controller metadata match exactly. Two spawn components differ by 0.0000002384 world units and match within a 0.000001-unit comparison tolerance; the other 298 layout records are exact. The affected spawns stay in the same 0.25-unit map cells. The checkpoint bytes match exactly; there are no repeated-trial uncertainty estimates. The earlier ten-scenario / 74-assertion direct verification is referenced because runtime and verifier source bytes are unchanged, rather than rerun. The actual 300 policy evaluations are new.

## Completion and missing guidance

| Layout, 100 cases each | Before | Guarded retreat | Gained / lost | Actions without waypoint |
| --- | ---: | ---: | ---: | ---: |
| 100x100 open room | 46/100 | 49/100 | 3 / 0 | 28.33% -> 27.83% |
| Two 24x24 rooms, wide corridor | 92/100 | 91/100 | 3 / 4 | 26.89% -> 26.96% |
| Corner fixtures | 44/100 | 51/100 | 7 / 0 | 93.92% -> 89.86% |

| Cases outside the fourteen-case pilot | Cases | Exits before -> after |
| --- | ---: | ---: |
| 100x100 open room | 94 | 42 -> 44 |
| Two 24x24 rooms, wide corridor | 96 | 91 -> 89 |
| Corner fixtures | 96 | 44 -> 50 |

## Turnover, movement and timing

| Metric, before -> after | Huge room | Wide corridor | Corners |
| --- | ---: | ---: | ---: |
| Actions | 96,859 -> 96,270 | 49,660 -> 49,586 | 37,082 -> 34,914 |
| Assignments / 100 guided actions | 15.40 -> 15.33 | 9.40 -> 9.79 | 23.54 -> 20.08 |
| Interrupted assignments, % | 1.38 -> 1.97 | 17.29 -> 18.92 | 1.88 -> 2.39 |
| Guided low-movement actions | 1,230 -> 1,250 | 4,320 -> 3,963 | 0 -> 0 |
| Stationary/stuck windows | 290 -> 261 | 314 -> 317 | 1,591 -> 1,361 |
| Recovery attempts | 138 -> 222 | 518 -> 596 | 0 -> 136 |
| Planner mean, ms | 3.98 -> 3.41 | 1.04 -> 0.89 | 0.04 -> 0.07 |
| Planner p95, ms | 27.96 -> 23.22 | 5.72 -> 5.03 | 0.32 -> 0.47 |

The existing stuck metric includes waiting without instructions and counts windows, not distinct wall collisions. Low movement means less than 0.02 units per action. Planner timing measures `QaNavigator3.Advance`; sensor work outside that call, policy inference, bridge/editor overhead and fixture construction are excluded. Changes in the mix of active planning and idle calls affect these timing averages, so these are not isolated CPU-optimization measurements.

| Layout | Longest unguided streak, seconds before -> after | Retreats moving >0.05 units within five actions |
| --- | ---: | ---: |
| 100x100 open room | 64.0 -> 62.6 | 78/78 |
| Two 24x24 rooms, wide corridor | 53.5 -> 99.0 | 129/129 |
| Corner fixtures | 58.8 -> 57.1 | 109/109 |

There were **316 issued no-waypoint retreats**, with **316 restoring initial movement** under the criterion above. Event outcomes are {"arrived": 152, "normal_route_preemption": 159, "segment_invalid": 2, "stalled": 3}. Initial motion does not guarantee reaching the retreat target or completing the level. All issued retreats follow ten unguided actions and target an exact previously visited position 2-4 units away. Every path uses the existing fully observed, full-capsule validation. The one-retreat guard is verified across all event histories: another retreat requires a normal route assignment.

## Missing-waypoint states

| Layout | Recorded state | Before unguided actions | After unguided actions |
| --- | --- | ---: | ---: |
| 100x100 open room | exploring | 5,351 | 241 |
| 100x100 open room | planning | 22,093 | 21,483 |
| 100x100 open room | recovering | 0 | 5,067 |
| Two 24x24 rooms, wide corridor | blocked | 679 | 1,495 |
| Two 24x24 rooms, wide corridor | exploring | 3,267 | 803 |
| Two 24x24 rooms, wide corridor | planning | 9,408 | 8,713 |
| Two 24x24 rooms, wide corridor | recovering | 0 | 2,358 |
| Corner fixtures | blocked | 32,051 | 27,658 |
| Corner fixtures | exploring | 973 | 608 |
| Corner fixtures | planning | 1,802 | 2,796 |
| Corner fixtures | recovering | 0 | 311 |

`HasWaypoint` is the authoritative guidance flag. Labels can retain the last mode while a search is pending. In particular, after a retreat arrives and its retained search continues, the string can remain recovering even though the temporary recovery flag is cleared and no waypoint exists. Those counts do not mean the actor is actively moving through a recovery instruction. All recorded unguided actions have zero movement commands.

## Corner widths

| Nominal width | Baseline exits | Guarded-retreat exits |
| --- | ---: | ---: |
| 0.75 | 0/20 | 2/20 |
| 1.0 | 7/20 | 7/20 |
| 1.25 | 8/20 | 11/20 |
| 1.5 | 9/20 | 11/20 |
| 2.0 | 20/20 | 20/20 |

The original wall thickness remains 0.1, leaving approximately nominal width minus 0.1 as clear space. These groups contain distinct seeded fixtures, not matched width perturbations of the same layouts. Per-family counts are in the final verification artifact.

## Interpretation and integrity

The effect is mixed across these fixtures. Large-room completion changes 46 -> 49/100 and corners 44 -> 51/100, while the wide-room suite changes 92 -> 91/100. The wide suite loses four previously successful cases while gaining three; missing-waypoint time is essentially unchanged and its longest unguided streak increases from 53.5 to 99.0 simulated seconds. The fallback therefore remains experimental rather than a general fix for missing guidance.

A concrete wide-room regression is seed 551003: the archived baseline reaches the exit in 28.6 simulated seconds, while the retreat version times out at 120.0 seconds, never records an exit discovery and ends blocked with 1042 unguided actions. Its retreat mechanics pass the safety/history checks, so initial movement restoration alone is insufficient evidence of useful navigation. [All four wide-room regressions](../SavedModels/qa/local-waypoint-v1/diagnostics/qa78-navigator3-retreat-full-20261118-002003/wide-room-regressions.json) are retained. This comparison does not isolate the internal reason for each regression or measure a proposed repair.

This is a measured recovery fallback, not a guarantee of continuous guidance. It retains useful search work and prevents repeated retreats from resetting the same unfinished search, but leaves short handoff delays, long pending searches and frontier eligibility rules unchanged. Both gained and lost cases are retained in the results, along with per-retreat movement checks. Navigator 1 remains selected and the original Navigator 3 pairing is preserved; no automatic promotion or deployment follows from this evaluation.

All 300 case identities, complete action sequences, zero-command masks, archived input files, runtime source snapshots, budget limits and pre-run project settings verify. Pilot cases with changed completion outcomes in this replay: []. Each call respects 64 planning queries / 256 expansions. QA-50 SHA-256 is `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; checkpoint bytes, including stored 656,793 model steps / 25,610 optimizer epochs / 4,700 lineage training episodes, are unchanged. Inference-only code was used, with zero new training.

The original driver stopped during its final corner-layout comparison, after all 300 episodes had completed, because it required bit-exact spawn floats. The checker was corrected after the run to tolerate only sub-microunit spawn rounding; all other recorded geometry fields remain exact. The remaining audit was completed from saved records with no episode repeated and no gameplay changes. The original checker/source snapshot, its failure and the [post-run correction](../SavedModels/qa/local-waypoint-v1/diagnostics/qa78-navigator3-retreat-full-20261118-002003/post-run-audit-correction.json) are preserved. The final in-memory tensor/counter equality check was not reached before the driver exited; checkpoint hashes and run-source verification passed, but that missing in-memory check is not claimed as performed.

Reproduce with `python Training/evaluate_navigator3_retreat_full.py`. [Campaign](../SavedModels/qa/local-waypoint-v1/diagnostics/qa78-navigator3-retreat-full-20261118-002003/campaign.json), [results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa78-navigator3-retreat-full-20261118-002003/result.json), [verification](../SavedModels/qa/local-waypoint-v1/diagnostics/qa78-navigator3-retreat-full-20261118-002003/final-verification.json), [implementation and pilot](navigator3-retreat-report.md). Each suite retains layouts, episodes, compressed actions/events and a recovery audit. Unity logs and original settings snapshots remain local under `Logs/qa78-navigator3-retreat-full/20261118-002003/`.
