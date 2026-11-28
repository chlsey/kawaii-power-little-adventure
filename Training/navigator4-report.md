# Navigator 4 waypoint evaluation

## Fresh four-scenario evaluation

On November 18, 2026, frozen QA-50 and Navigator 4 found **379/400** initially hidden exits and entered **377/400 (94.25%)**. Every one of the **137,204 movement actions** had a waypoint. The previous Navigator 4 run also reached 377/400 on a different seed set. [Fresh results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/results.json) and [previous results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/comparisons.json)

| Scenario, 100 seeds each | Saw exit | Reached exit | Actions without a waypoint | Waypoint assignments per 100 actions | Mean seconds to reach exit¹ | Planner p95 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Generated two-room dungeons | 100 | 100 | 0 / 25,880 | 6.01 | 25.88 | 0.217 |
| Corner courses | 100 | 100 | 0 / 4,151 | 10.33 | 4.15 | 0.222 |
| Two 24 × 24 rooms with a 6 × 12 connector | 100 | 100 | 0 / 28,468 | 5.00 | 28.47 | 0.340 |
| 100 × 100 open room | 79 | 77 | 0 / 78,705 | 3.91 | 66.37 | 0.295 |

¹ Simulated seconds for successful episodes. The full batch took 27 min 22 s of wall time from the first Unity session setup through the final completion marker. The corner courses covered 150/150 required turns, and each of the five widths cleared 20/20. [Timings and fixture audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/layout-audit.json)

All 23 timeouts occurred in the large open room. In 21, the recorded player positions never came within 12 horizontal units of the exit trigger, the maximum sensing range. The other two first saw the exit with **4.0 and 2.2 simulated seconds** left before the 120-second cap. They finished 1.80 and 3.65 units from the exit center, respectively. The main remaining failure on this batch was exploring close enough to find the exit within budget. [Recorded paths and timeout distances](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/layout-audit.json)

The four suites used fresh seed blocks starting at 762000, 763000, 764000 and 765000, respectively. After normalizing rotation and comparing floor geometry, spawn and exit, one generated case and 14 corner cases reproduced layouts from QA-81. The wide and large rooms had fresh spawn and exit combinations in every case. The editor harness gained a seed-block setting. The runtime navigator and sensors matched QA-81, and all 400 episodes used the same frozen policy. The runner verified the policy tensors, optimizer counters, checkpoint hash, 41 source snapshots and 25 restored Unity settings. All four editors finished cleanly. [Run manifest](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/campaign.json), [layout audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/layout-audit.json) and [evaluation runner](evaluate_navigator4_fresh.py)

## Earlier matched Navigator 3 and Navigator 4 evaluation

Frozen QA-50 with Navigator 4 reached **377/400 exits**. The recorded Navigator 3 references reached **253/400**. Unguided actions fell from **87,336/222,012 (39.34%)** to **0/133,542 (0.00%)**. An exit counts when the player enters the Unity trigger. [Matched results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/comparisons.json) and [action audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/guidance-audit.json)

| Geometry, 100 cases each | Navigator 3 exits | Navigator 4 exits | Navigator 3 unguided actions | Navigator 4 unguided actions |
| --- | ---: | ---: | ---: | ---: |
| Generated two-room dungeons | 62 | 98 | 15,803/41,242 (38.32%) | 0/27,943 |
| Corner courses | 51 | 100 | 31,373/34,914 (89.86%) | 0/4,010 |
| Two rooms with a wide corridor | 91 | 100 | 13,369/49,586 (26.96%) | 0/29,211 |
| 100 × 100 open room | 49 | 79 | 26,791/96,270 (27.83%) | 0/72,378 |

The controlled references use the guarded Navigator 3 from QA-78. The historical generated reference uses the original Navigator 3 from QA-74. Each navigator starts with fresh perception and a hidden exit. The corner courses cover L-turns, S-bends, U-turns and wall-adjacent starts. The medium fixture has two 24 × 24 rooms joined by a 6-unit-wide, 12-unit-long connector. Large and medium fixtures allow 1,200 actions. Corners and generated two-room dungeons allow 600. Each action represents 0.1 simulated seconds. [Controlled reference](navigator3-retreat-full-report.md) and [generated reference](navigator3-report.md)

## Previously unused generated seeds

On 25 reserved seeds (761420–761444), guarded Navigator 3 reached **16/25** exits and Navigator 4 reached **24/25**. Unguided actions were **3,481/10,839** and **0/6,791**, respectively. Both used the same corrected sensor, frozen checkpoint and exact paired layouts. After normalizing translation and rotation, all 25 floor, spawn and exit layouts were distinct from one another and from the historical 100. This is a separate sample from the same two-room generator. Combat and puzzles are disabled in these evaluations. [Reserved seeds](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/fresh-generated/plan.json) and [paired results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/fresh-generated/result.json)

## Why the old navigator lost guidance

Navigator 3 cleared the current waypoint on arrival. Its new search iterator could first advance on a later action. While the navigator had no waypoint, the adapter issued zero movement. In the original large-room audit, gaps immediately following exploration arrivals accounted for 97.33% of all unguided actions. The share was 73.10% inside the medium rooms with the connector excluded. In the large room, 32.67% of actions within 0.5 units of a wall lacked guidance, versus 8.73% at least five units away. The original logs establish the triggering event. Their detail is insufficient to attribute each long wait to a specific search step. [Wall and handoff audit](navigator3-wall-guidance-report.md)

Corners exposed a separate problem. All 56 original corner timeouts still had exploration candidates. The minimum player distance rejected 207 of 248 remaining cells, and the exclusion radius around deferred targets rejected the other 41. The failure was cached while the stationary player received no new observations. A retreat to visited floor briefly restored movement, but guarded Navigator 3 still left 89.86% of corner actions unguided. [Corner diagnosis](navigator3-corners-report.md) and [guarded-retreat results](navigator3-retreat-full-report.md)

## What Navigator 4 does

- Retains a physically clear waypoint while the player is making progress. On arrival it can publish the next checked leg in the same update.
- Explores a real boundary between observed floor and unknown space. Short moves can reveal corners. If the local room is already mapped, the navigator can route to a remembered frontier. A detected exit takes priority.
- Checks the entire observed segment and the player's scaled capsule before issuing each waypoint. A long map search can supply a checked first leg while work continues. If the player's body starts inside a blocking wall, the navigator reports that condition and resumes when the origin clears.
- After 20 actions without 0.05 units of improvement, chooses a clear different approach and retains useful map progress. On recovery arrival it starts unfinished frontier work from the new position when there is no ready route and the old search started in another cell.

The model receives its existing 134 observations and produces the same two movement outputs. The implementation bounds each update to 64 navigation physics queries and 256 map expansions. Search uses observed floor and attempt-local semantic memory. [Navigator source](../Assets/PCGDungeon/Scripts/QA/QaNavigator4.cs), [clearance checks](../Assets/PCGDungeon/Scripts/QA/QaWaypointClearance.cs), [observed-map search](../Assets/PCGDungeon/Scripts/QA/QaWaypointMapSearch.cs) and [integration guide](PCG-system-design.md#navigator-4-candidate)

## Churn, walls and remaining failures

| Geometry | Assignments per 100 guided actions, N3 → N4 | Planner p95 in ms, N3 → N4 | Stuck windows, N3 → N4 |
| --- | ---: | ---: | ---: |
| Generated two-room dungeons | 16.34 → 5.94 | 3.51 → 0.56 | 227 → 3 |
| Corner courses | 20.08 → 9.80 | 0.47 → 0.21 | 1,361 → 0 |
| Two rooms with a wide corridor | 9.79 → 4.76 | 5.03 → 0.33 | 317 → 2 |
| 100 × 100 open room | 15.33 → 3.93 | 23.22 → 0.29 | 261 → 2 |

Within 0.5 units of a wall, unguided actions changed from **24,876/75,988 to 0/3,761** in the large room and from **8,178/28,921 to 0/4,427** inside the medium rooms. The narrowest corner width (0.75 units nominal) improved from **2/20 to 20/20** exits. Navigator 4 passed 150/150 required turns. Planner timings cover the navigator update. Sensor acquisition, policy inference and the Unity bridge are timed separately. [Geometry and event audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/guidance-audit.json)

In the generated dungeons, 2 timed out before seeing the exit and 0 timed out after discovery. In the open rooms those counts were 20 and 1. Across the 21 unsuccessful large-room attempts, 20 never brought the player within 12 horizontal units of the exit trigger, measured offline from the recorded positions. In corners, the share of assignments interrupted rose from 2.39% to 37.40%. Of 147 interruptions, 89 switched to a newly usable exit approach. [Action and failure audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/guidance-audit.json)

## Planner and report timing

On 25 matched generated dungeons, Navigator 4 averaged **0.158 ms per planner update**, down from **0.786 ms** for guarded Navigator 3. The 95th percentile fell from **4.016 to 0.792 ms**. Navigator 4 had a lower mean on every seed (two-sided paired sign test, p = 0.000000060). Both used the same sensor build, QA-50 checkpoint and layouts. The timed interval covers Unity waypoint planning. [Matched episodes](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/fresh-generated/result.json) and [per-seed timing comparison](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/reporting-performance.json)

The offline QA report took a median **4.22 seconds** with the new checks and **4.28 seconds** with the previous checks. Both readers processed the same 400 archived episodes and 133,542 actions and agreed on all outcome counts. The new pass was slower in 4 of 10 paired rounds. Its median paired difference was **0.06 seconds faster (1.4%)**. Each reader had one warm-up pass, their order alternated, and the Unity evaluation was running on the same machine. These timings measure reading and validating recorded results after play. [Benchmark and raw rounds](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/reporting-performance.json) and [benchmark script](../SavedModels/qa/local-waypoint-v1/diagnostics/qa82-navigator4-20261118-070142-fresh-four/benchmark_reporting.py)

## What the recovery experiments changed

The first Navigator 4 pilot reached all 18 controlled exits but just 1/4 generated exits. Treating long clear rays as novel repeatedly sent the bot across mapped floor. Requiring real frontier cells brought the next pilot to 22/22. A full run also exposed a shared sensor defect. A near-diagonal ray could step a grid coordinate past its endpoint. The captured ray and its mirror now have direct regression checks. Replaying the failing seed reached the exit in 348 actions. [First pilot](../SavedModels/qa/local-waypoint-v1/diagnostics/qa79-navigator4-20261118-033004-pilot/comparisons.json), [second pilot](../SavedModels/qa/local-waypoint-v1/diagnostics/qa79-navigator4-20261118-034041-pilot/comparisons.json) and [sensor reproduction](../SavedModels/qa/local-waypoint-v1/diagnostics/qa79-navigator4-20261118-034830-full/reproduction/after-fix.json)

The first complete version, QA-79, reached 355/400 exits with continuous guidance. All 11 wide-room timeouts repeatedly received similar approaches and together recorded 548 stall interruptions. Checking the actual clipped endpoint and selecting a physically clear different heading fixed those cases. An early implementation kept the failed-heading restriction after recovery arrival and introduced two long idle intervals. Releasing that restriction on arrival brought all 11 wide-room stalls to an exit within 60 seconds. [QA-79 audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa79-navigator4-20261118-040749-full/guidance-audit.json), [superseded pilot](../SavedModels/qa/local-waypoint-v1/diagnostics/qa80-navigator4-20261118-044939-pilot/comparisons.json) and [stall replay](../SavedModels/qa/local-waypoint-v1/diagnostics/qa80-navigator4-20261118-045900-stalls/comparisons.json)

QA-80 reached 377/400 exits but still spent 311 actions across 15 post-retreat gaps searching from the old position. The final recovery change removed those gaps in the focused replay. In the eight generated pilot cases, both versions reached 6/8 exits. Seed 530089 gained an exit and 530015 lost one. Assignments increased from 247 to 338 and interruptions from 127 to 197 on that subset. Compared with QA-80, 393/400 cases reproduced their entire action, waypoint and pose sequences on the final build. [QA-80 traces](../SavedModels/qa/local-waypoint-v1/diagnostics/qa80-navigator4-20261118-050224-full/guidance-audit.json), [21-case pilot](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054013-handoffs/comparisons.json) and [final action comparison](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/handoff-comparison.json)

## Verification and use

QA-50 stayed frozen at 656,793 model steps, 25,610 optimizer epochs and 4,700 lineage training episodes. All 400 matched episodes were recorded before the final Unity editor exceeded its 45-second shutdown deadline. Both completion markers and the raw streams survived. The offline reconciliation reproduced the three already-scored suites, matched the last 100 layouts and actions, and verified the on-disk checkpoint, stored counters, source hashes and original project settings. The 400-case process exited before its final in-memory tensor comparison. The 21-case pilot and separate 50-episode head-to-head run both completed their in-memory tensor and counter comparisons. [Shutdown evidence and original campaign status](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/shutdown/original-campaign.json) and [record reconciliation](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/reconcile_matched_run.py)

The direct Unity checks passed 93 assertions across Navigator 4, Navigator 3 and legacy navigation. Select `navigator4` together with waypoint navigation in the scene, or run `python Training/evaluate_navigator4.py --mode full` from the game checkout. Navigator 1 remains the selected pairing. [Verification](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/final-verification.json), [campaign and runtime sources](../SavedModels/qa/local-waypoint-v1/diagnostics/qa81-navigator4-20261118-054716-full/campaign.json), [selection manifest](qa-player-selected-checkpoint.json) and [QA training history](changelog/qa-player.md)
