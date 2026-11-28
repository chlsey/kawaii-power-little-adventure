# Missing waypoints near walls / QA-76 offline follow-up

Open-room missing guidance is concentrated along walls. In the 100x100 room, **32.67% of actions within 0.5 units of a wall had no waypoint**, compared with **8.73% at least five units away**. In the medium rooms, excluding their connecting corridor, the rates were **30.89% versus 7.61%**. Successful exploration-waypoint arrivals are the most common immediate precursor. A small number of long waits follow sensor exit discovery.

## Data and measurement

This reuses the same 200 frozen QA-76 cases and 146,519 recorded actions. There are **zero new evaluation/training episodes**, no changed navigator rules, and no model changes. The original campaign and its 140-file checksum manifest remain unchanged. Ten consumed input files, including the frozen fixture and navigator sources, are checked against that original manifest. Full results and compressed per-gap records are in [the audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-wall-guidance-audit-20261117-222153/result.json).

Wall distance is measured from the **actor centre to the closest horizontal wall face at action start**, using the actual 0.2-thick fixture walls. It is not the clearance outside the player's body; the world capsule radius is 0.18. Inverse fixture rotation is applied before testing wall rectangles. A gap is a maximal consecutive sequence of `HasWaypoint == false`; one action represents 0.1 simulated seconds. All these unguided actions have zero movement commands.

The large-room comparison uses 96,859 actions. The medium-room comparison uses only the 41,142 actions in the starting/exit rooms, excluding 8,518 connector actions. Medium-room missing actions total 10,684; the full two-room suite has 13,354. Room boundaries use actor-centre x < -6.1 or x > 6.1 in unrotated fixture coordinates.

## Wall distance and missing guidance

Each cell below gives missing-waypoint actions / all actions in that distance band. These are exposure-adjusted rates, rather than just counts accumulated near walls.

| Centre-to-wall distance, world units | Huge open room | Medium rooms, corridor excluded |
| --- | ---: | ---: |
| <0.5 | 24,810/75,950 (32.67%) | 9,556/30,939 (30.89%) |
| 0.5-1 | 137/1,482 (9.24%) | 453/2,742 (16.52%) |
| 1-2 | 161/1,644 (9.79%) | 187/2,166 (8.63%) |
| 2-5 | 1,191/4,674 (25.48%) | 335/3,285 (10.20%) |
| >=5 | 1,145/13,109 (8.73%) | 153/2,010 (7.61%) |

Within two units of walls versus farther away, the huge-room rates are 31.75% / 13.14%; the medium-room rates are 28.44% / 9.22%. Restricting to cases with at least twenty actions in each of those two groups, near-wall rates are higher in **90/93 huge-room cases** and **78/80 two-room cases**. Median within-case increases are 18.27 and 16.95 percentage points. These descriptive comparisons do not isolate wall distance experimentally.

Of all huge-room missing-waypoint actions, **90.40% occur within 0.5 units of a wall**. Straight wall sections account for **23,353/27,444 (85.09%)** of all missing actions. The conditional missing-guidance rate along wall sides is 32.08%, versus 27.93% near room corners. Here, a corner means the centre is within two units of both perpendicular wall faces; the wall-side group is within two units of one wall while outside that corner group. The issue is therefore clearly present along flat walls.

The non-monotonic huge-room 2-5-unit band is explained partly by two long post-discovery waits: seeds 550026 and 550095 contribute 480 and 249 actions there. Wall proximity does not explain every long gap.

## What immediately precedes a gap

Events recorded after action s produce the navigator state used for action s+1. Categories below use events at the preceding action, with interruption events taking priority over arrival events when both exist. They describe the observed transition; internal iterator phases are not logged.

| Immediate transition | Huge room: gaps / missing actions (share) | Medium rooms only: gaps / missing actions (share) |
| --- | ---: | ---: |
| exploration_waypoint_arrived | 10,309 / 26,711 (97.33%) | 1,724 / 7,810 (73.10%) |
| progress_stalled | 78 / 508 (1.85%) | 249 / 2,159 (20.21%) |
| segment_invalid | 0 / 0 (0.00%) | 37 / 311 (2.91%) |
| recovery_waypoint_arrived | 32 / 123 (0.45%) | 93 / 299 (2.80%) |
| initial_planning | 100 / 100 (0.36%) | 100 / 105 (0.98%) |
| exit_waypoint_arrived | 1 / 2 (0.01%) | 0 / 0 (0.00%) |

**The routine case is completing a short exploration instruction and waiting for the next one.** The huge room has 10,520 distinct gaps: 10,038 (95.42%) last one or two actions, representing 18,767/27,444 (68.38%) of missing actions. Its gap median and p95 are both two actions / 0.2 simulated seconds. Newly assigned waypoint distance has median 1.96 units when the actor is within 0.5 of a wall, versus 3.97 units when at least five units away. Repeated short legs make even a small handoff delay expensive.

**Rare long waits contribute a substantial tail.** Nineteen huge-room gaps last at least twenty actions / two seconds; together they account for 5,630 missing actions (20.51%). All nineteen occur after sensor exit discovery, and sixteen begin within five actions / 0.5 simulated seconds of first detection. Seventeen occur within 0.5 units of a wall. Many remain labelled exploring despite having no waypoint. The full two-room suite has 28 gaps of at least two seconds, accounting for 4,515/13,354 (33.81%) of its missing actions; fifteen occur after discovery, nine starting within five actions. This is a temporal association, not proof that every wait is a semantic exit-route search: discovery telemetry combines grid-ray and semantic-memory channels.

**Recovery is a smaller contributor in the huge room and a larger one in the medium rooms.** Progress-stall interruption and recovery-waypoint arrival together contribute 631 missing huge-room actions (2.30%). In medium rooms, progress-stall interruption alone contributes 2,159/10,684 (20.21%), with another 311 (2.91%) after invalid-segment interruption. All 2,217 post-stall missing actions in the full two-room suite are within two units of a wall. The huge room has zero blocked-labelled missing actions; the two-room suite has 679 in two persistent terminal gaps.

## Concrete cases

- **Routine flat-wall handoff, seed 550000:** the exploration waypoint arrives at step 106; steps 107-108 are unguided/planning; guidance resumes at 109. The actor centre is 0.214 units from a flat wall and more than eight units from the closest room corner. Gap: 0.2 simulated seconds.
- **Long flat-wall wait, seed 550072:** first sensor exit discovery and an exploration arrival occur at step 333. Steps 334-973 have no waypoint at a position 0.208 units from the wall. Gap: **640 actions / 64 simulated seconds**; the case eventually resumes guidance and completes. This is an open room with no corridor and no blocked-labelled interval.
- **Persistent recovery failure in a room, seed 551009:** progress stalls and exploration reports blocked at step 665. Steps 666-1200 remain blocked without a waypoint, 0.227 units from a wall in the starting room. Gap: 53.5 simulated seconds, censored by the episode cap.

The audit's example traces preserve actions around each boundary and all events during each gap. Longest-gap records include seed, exact action range, wall distance, position, discovery timing, status counts and whether the gap reaches the episode deadline.

## Code path and next target

The frozen navigator accepts an arrival, increments the arrival count and clears `HasWaypoint` (`QaNavigator3.cs`, line 166). When a normal exploration route ends it defers that goal; the bottom of `AdvanceCore` starts the next search. `StartSearch` creates an iterator, while `MoveNext` is called earlier in the update. The next search can therefore wait for a subsequent action tick before doing work. The adapter masks movement to zero while no waypoint exists.

Near-wall route checks add capsule overlap/sweep work; ambiguous near-wall connections can use the finer grid. Search yields at 64 planning queries or 256 expansions, and assignment scans also yield on the query budget. In this evaluation loop the navigator advances once per action, so yielded work consumes additional simulated time. These code paths explain how a wall-adjacent handoff can remain unguided. The existing traces do not capture per-action query counts, expansion counts, internal search phase or semantic-vs-grid detection separately, so they cannot identify the exact subroutine consuming each long wait.

The highest-priority follow-up is preparing/assigning the next instruction without the repeated arrival pause, then instrumenting the long wall-adjacent post-discovery searches. Recovery near room walls is another measured issue in the two-room setup. These are investigation/fix targets; this task implements no navigation changes and measures no proposed fix benefit.

Reproduce the analysis with `python SavedModels/qa/local-waypoint-v1/diagnostics/qa76-wall-guidance-audit-20261117-222153/analyze.py`. [Previous performance report](navigator3-room-scale-report.md), [audit result](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-wall-guidance-audit-20261117-222153/result.json), [example traces](../SavedModels/qa/local-waypoint-v1/diagnostics/qa76-wall-guidance-audit-20261117-222153/example-traces.json). Source hashes, analysis code, per-gap records and checksum manifest are retained in the audit folder.
