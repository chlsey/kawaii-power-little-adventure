"""Write the source-backed wall-guidance findings without changing runtime code or models."""
import json
from pathlib import Path

directory=Path(__file__).resolve().parent
game=directory.parents[4]
result=json.loads((directory/'result.json').read_text())
large=result['suites']['large_open']; medium=result['suites']['medium_wide']
base='../SavedModels/qa/local-waypoint-v1/diagnostics/'+directory.name
bands=[]
for name in ['<0.5','0.5-1','1-2','2-5','>=5']:
    a=large['room_only_wall_distance_bands'][name]; b=medium['room_only_wall_distance_bands'][name]
    bands.append(f"| {name} | {a['unguided']:,}/{a['actions']:,} ({a['unguided_percent']:.2f}%) | {b['unguided']:,}/{b['actions']:,} ({b['unguided_percent']:.2f}%) |")
triggers=[]
for key in ['exploration_waypoint_arrived','progress_stalled','segment_invalid','recovery_waypoint_arrived','initial_planning','exit_waypoint_arrived']:
    a=large['room_only_triggers'].get(key,dict(actions=0,gaps=0)); b=medium['room_only_triggers'].get(key,dict(actions=0,gaps=0))
    triggers.append(f"| {key} | {a['gaps']:,} / {a['actions']:,} ({100*a['actions']/27444:.2f}%) | {b['gaps']:,} / {b['actions']:,} ({100*b['actions']/10684:.2f}%) |")
report=f'''# Missing waypoints near walls / QA-76 offline follow-up

Open-room missing guidance is concentrated along walls. In the 100x100 room, **32.67% of actions within 0.5 units of a wall had no waypoint**, compared with **8.73% at least five units away**. In the medium rooms, excluding their connecting corridor, the rates were **30.89% versus 7.61%**. Successful exploration-waypoint arrivals are the most common immediate precursor. A small number of long waits follow sensor exit discovery.

## Data and measurement

This reuses the same 200 frozen QA-76 cases and 146,519 recorded actions. There are **zero new evaluation/training episodes**, no changed navigator rules, and no model changes. The original campaign and its 140-file checksum manifest remain unchanged. Ten consumed input files, including the frozen fixture and navigator sources, are checked against that original manifest. Full results and compressed per-gap records are in [the audit]({base}/result.json).

Wall distance is measured from the **actor centre to the closest horizontal wall face at action start**, using the actual 0.2-thick fixture walls. It is not the clearance outside the player's body; the world capsule radius is 0.18. Inverse fixture rotation is applied before testing wall rectangles. A gap is a maximal consecutive sequence of `HasWaypoint == false`; one action represents 0.1 simulated seconds. All these unguided actions have zero movement commands.

The large-room comparison uses 96,859 actions. The medium-room comparison uses only the 41,142 actions in the starting/exit rooms, excluding 8,518 connector actions. Medium-room missing actions total 10,684; the full two-room suite has 13,354. Room boundaries use actor-centre x < -6.1 or x > 6.1 in unrotated fixture coordinates.

## Wall distance and missing guidance

Each cell below gives missing-waypoint actions / all actions in that distance band. These are exposure-adjusted rates, rather than just counts accumulated near walls.

| Centre-to-wall distance, world units | Huge open room | Medium rooms, corridor excluded |
| --- | ---: | ---: |
{chr(10).join(bands)}

Within two units of walls versus farther away, the huge-room rates are 31.75% / 13.14%; the medium-room rates are 28.44% / 9.22%. Restricting to cases with at least twenty actions in each of those two groups, near-wall rates are higher in **90/93 huge-room cases** and **78/80 two-room cases**. Median within-case increases are 18.27 and 16.95 percentage points. These descriptive comparisons do not isolate wall distance experimentally.

Of all huge-room missing-waypoint actions, **90.40% occur within 0.5 units of a wall**. Straight wall sections account for **23,353/27,444 (85.09%)** of all missing actions. The conditional missing-guidance rate along wall sides is 32.08%, versus 27.93% near room corners. Here, a corner means the centre is within two units of both perpendicular wall faces; the wall-side group is within two units of one wall while outside that corner group. The issue is therefore clearly present along flat walls.

The non-monotonic huge-room 2-5-unit band is explained partly by two long post-discovery waits: seeds 550026 and 550095 contribute 480 and 249 actions there. Wall proximity does not explain every long gap.

## What immediately precedes a gap

Events recorded after action s produce the navigator state used for action s+1. Categories below use events at the preceding action, with interruption events taking priority over arrival events when both exist. They describe the observed transition; internal iterator phases are not logged.

| Immediate transition | Huge room: gaps / missing actions (share) | Medium rooms only: gaps / missing actions (share) |
| --- | ---: | ---: |
{chr(10).join(triggers)}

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

Reproduce the analysis with `python SavedModels/qa/local-waypoint-v1/diagnostics/{directory.name}/analyze.py`. [Previous performance report](navigator3-room-scale-report.md), [audit result]({base}/result.json), [example traces]({base}/example-traces.json). Source hashes, analysis code, per-gap records and checksum manifest are retained in the audit folder.
'''
(game/'Training/navigator3-wall-guidance-report.md').write_bytes(report.encode('utf-8'))
main=game/'Training/navigator3-room-scale-report.md'
text=main.read_text(encoding='utf-8')
if '## Wall-guidance follow-up' not in text:
    main.write_bytes((text+'\n## Wall-guidance follow-up\n\nThe [offline wall-distance audit](navigator3-wall-guidance-report.md) reuses these 200 cases. Missing-waypoint rates within 0.5 units of a wall versus at least five units away are 32.67% / 8.73% in the huge room and 30.89% / 7.61% in medium rooms with corridor actions excluded. Exploration arrivals dominate gap onsets; rare post-discovery waits last up to 64 simulated seconds. No new runs or behavior changes.\n').encode('utf-8'))
log=game/'Training/changelog/qa-player.md'; text=log.read_text(encoding='utf-8')
marker='**QA-76 wall-guidance follow-up'
if marker not in text:
    insertion=text.index('**QA-75 /')
    paragraph=f'''**QA-76 wall-guidance follow-up / offline analysis, 2026-11-17 UTC:** reuse the same 200 frozen cases / 146,519 actions; no new evaluation/training, policy or navigator changes. Actor-centre distance to actual wall faces: huge-room missing-waypoint rates **32.67% within 0.5 units vs 8.73% at least five units away**; medium rooms, excluding 8,518 corridor actions, **30.89% vs 7.61%**. Near-wall (<2) rate is higher in 90/93 huge-room and 78/80 medium-room cases with at least twenty actions near and away. Straight wall sections account for 85.09% of huge-room missing actions. Immediate exploration arrivals precede 26,711/27,444 (97.33%) huge-room missing actions and 7,810/10,684 (73.10%) medium-room missing actions. Huge room: 10,520 gaps, 95.42% last at most two actions, but nineteen gaps >=2 seconds consume 20.51% of missing actions; all nineteen follow sensor exit discovery, sixteen start within five actions. Longest gap 64 seconds at a flat wall, seed 550072, actions 334-973, eventually completes. Discovery channels/internal search phases are not separately logged. Medium-room post-stall gaps account for 20.21% of missing actions; invalid segments 2.91%. Source confirms arrival clears the instruction before the next deferred search; wall clearance work and bounded search can yield across action ticks, but exact long-wait subroutines remain unmeasured. Original 140-file archive preserved; separate derived evidence retains input hashes and per-gap records. [Report](../navigator3-wall-guidance-report.md), [audit](../../SavedModels/qa/local-waypoint-v1/diagnostics/{directory.name}/result.json).

'''
    log.write_bytes((text[:insertion]+paragraph+text[insertion:]).encode('utf-8'))
(directory/'README.md').write_bytes(('''# QA-76 wall-guidance audit

Offline analysis of the existing 200 room-scale cases; no new episodes or runtime changes. The original campaign archive is preserved. `result.json` contains exposure-adjusted wall-distance rates, trigger counts and longest gaps; `*-gaps.jsonl.gz` contains every contiguous unguided interval. `example-traces.json` contains representative event/action boundaries. Reproduce with `python analyze.py`. See the game-owned `Training/navigator3-wall-guidance-report.md` for findings and limitations. Input hashes are included in the result; derived-file integrity is in `checksums.json`.

Missing-waypoint rates within 0.5 world units of wall faces versus at least five units away: huge room **32.67% / 8.73%**; medium rooms, excluding the corridor, **30.89% / 7.61%**. Exploration arrivals precede 97.33% / 73.10% of room missing actions, respectively. Longest huge-room wait: 64 simulated seconds beside a straight wall after sensor exit detection.

[Full report](../../../../../Training/navigator3-wall-guidance-report.md).
''').encode('utf-8'))
print(str(game/'Training/navigator3-wall-guidance-report.md'))
