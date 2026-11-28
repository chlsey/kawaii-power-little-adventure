"""Publish the completed QA-76 measurements to its report and existing changelog entry."""
import hashlib
import json
from pathlib import Path
import shutil
import sys


game=Path(__file__).resolve().parents[3]
runtime=Path(__file__).resolve().parent
destination=game/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa76-navigator3-room-scale-'+runtime.name)
campaign=json.loads((destination/'campaign.json').read_text())
results=json.loads((destination/'result.json').read_text())
assert campaign['status']==results['status']=='complete' and campaign['settings_restored']
large=results['evaluation']['large_open']; wide=results['evaluation']['medium_wide']
assert large['cases']==wide['cases']==100
audits={suite:json.loads((runtime/(suite+'-evaluation')/'navigation-audit.json').read_text())
    for suite in ['large_open','medium_wide']}
assert all(audit['cases']==100 for audit in audits.values())
for suite in audits:
    shutil.copy2(runtime/(suite+'-evaluation')/'navigation-audit.json',destination/(suite+'-evaluation')/'navigation-audit.json')
for name in ['analyze_room_scale.py','finalize_room_scale.py']:
    target=destination/'analysis'/name; target.parent.mkdir(exist_ok=True); shutil.copy2(runtime/name,target)

def cell(value):
    if value is None: return 'n/a'
    if isinstance(value,float): return f'{value:.2f}'
    return str(value)

metrics=[('Exits within 60 game seconds','exits_within_60_seconds'),
    ('Exits within 120 game seconds','exits'),('Sensor exit discoveries by 60 seconds','discoveries_within_60_seconds'),
    ('Sensor exit discoveries by 120 seconds','discoveries'),('Successful game seconds, mean','successful_seconds_mean'),
    ('All-case capped game seconds, mean','capped_seconds_mean'),('Actions','actions'),
    ('Actions without a waypoint','no_waypoint_actions'),('Actions without a waypoint, %','no_waypoint_percent'),
    ('Waypoint assignments','assignments'),('Waypoint arrivals','arrivals'),
    ('Assignments / 100 guided actions','assignments_per_100_guided_actions'),
    ('Premature interruptions','interruptions'),('Interrupted assignments, %','interruption_percent'),
    ('Low-movement guided actions','guided_low_movement_actions'),('Existing stationary/stuck windows','stuck_windows'),
    ('Cases with stationary/stuck windows','cases_with_stuck_windows'),('Recovery attempts','recovery_attempts'),
    ('Planner invocation mean, ms','planning_mean_ms'),('Planner invocation p95, ms','planning_p95_ms')]
table='\n'.join(f'| {label} | {cell(large[key])} | {cell(wide[key])} |' for label,key in metrics)
status_table='\n'.join(f"| {state} | {large['unguided_status'].get(state,0)} | {wide['unguided_status'].get(state,0)} |"
    for state in sorted(set(large['unguided_status'])|set(wide['unguided_status'])))
orientation_table='\n'.join(f"| {orientation} degrees | {audits['large_open']['by_orientation'][str(orientation)]['exits']}/25 | {audits['medium_wide']['by_orientation'][str(orientation)]['exits']}/25 |" for orientation in [0,90,180,270])
control_table='\n'.join(f"| {suite} | {control['result']['exits']}/{control['result']['cases']} | {', '.join(str(seed) for seed in control['seeds'])} |" for suite,control in results['failure_controls'].items())
base='../SavedModels/qa/local-waypoint-v1/diagnostics/'+destination.name
report=f'''# Navigator 3 large-room and wide-corridor performance / QA-76

Frozen QA-50 + saved QA-74 Navigator 3 completed **{large['exits']}/100 very large open-room tests** and **{wide['exits']}/100 two-medium-room tests with a wide corridor**. Within 60 seconds the scores were {large['exits_within_60_seconds']}/100 and {wide['exits_within_60_seconds']}/100. Sensor exit discovery reached {large['discoveries']}/100 and {wide['discoveries']}/100 by the full 120-second deadline. These are different fixtures, not a matched comparison with earlier generated-dungeon or corner scores.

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
{table}

"Discovery" is the first grid-ray exit hit or semantic exit-memory observation. This telemetry does not split those two channels, so a discovery is not proof that Navigator 3 has selected a semantic exit goal. The stuck metric includes stationary waiting; it is not a count of distinct physical collisions. Low movement means less than 0.02 units per action.

| Rotation | Large-room exits | Wide-corridor exits |
| --- | ---: | ---: |
{orientation_table}

These rotation groups contain different seeded placements; they are descriptive, not matched rotation ablations.

## Missing guidance and turnover

| State recorded while no waypoint was assigned | Large open actions | Wide-corridor actions |
| --- | ---: | ---: |
{status_table}

All unguided actions receive zero movement in the existing adapter. The planning iterator advances once per action; waiting therefore consumes the episode deadline. An exploring label can remain while a search or waypoint handoff is pending. It does not establish that the actor has a current instruction. See the per-action and event records rather than interpreting that label as movement.

In large rooms, median assigned waypoint distance was **{audits['large_open']['assigned_waypoint_distance_median']:.2f} units**, with median **{audits['large_open']['assigned_instruction_guided_actions_median']:.0f} guided actions per waypoint version**. The wide-corridor equivalents were **{audits['medium_wide']['assigned_waypoint_distance_median']:.2f} units** and **{audits['medium_wide']['assigned_instruction_guided_actions_median']:.0f} actions**. Active terminal instructions are included in the latter measure. Frequent assignments should be read alongside actual arrivals and premature interruptions: finishing a short waypoint is different from discarding a valid one.

## Where attempts fail

Large rooms: **{audits['large_open']['failed_before_discovery']} failures before sensor exit discovery and {audits['large_open']['failed_after_discovery']} after discovery**. Failed terminal states were {json.dumps(audits['large_open']['failures_by_final_status'],sort_keys=True)}. Cases with a persistent blocked tail: {audits['large_open']['failures_with_blocked_tail']}. Failed attempts travelled a mean {audits['large_open']['failed_path_length_mean']:.2f} units. Across all large-room actions, **{audits['large_open']['actions_within_2_units_of_outer_wall_centerline_percent']:.2f}%** ended within two units of an outer wall centreline; among failed cases this was **{audits['large_open']['failed_actions_near_outer_wall_percent']:.2f}%**. This is evidence of perimeter-heavy exploration, not a direct measurement of full area coverage. Successful path length averaged {audits['large_open']['successful_path_over_direct_distance_mean']:.2f} times the straight spawn-to-exit distance.

Wide corridor: **{audits['medium_wide']['entered_corridor']}/100 entered the connecting region and {audits['medium_wide']['entered_exit_room']}/100 entered the far room**. A crossing means the actor centre reached the corresponding doorway plane, using a 0.1-unit boundary tolerance. Failures ended in {json.dumps(audits['medium_wide']['failure_final_zone'],sort_keys=True)}. Failures before/after sensor discovery were {audits['medium_wide']['failed_before_discovery']}/{audits['medium_wide']['failed_after_discovery']}; failed terminal states were {json.dumps(audits['medium_wide']['failures_by_final_status'],sort_keys=True)}. Persistent blocked tails occurred in {audits['medium_wide']['failures_with_blocked_tail']} cases. Per-case distances, statuses, raw terminal frontiers and post-discovery state counts are retained in the navigation audits. A raw frontier count alone does not prove physical reachability or candidate eligibility.

The large-room traces point to exploration coverage as the main next target: frequent short goals mostly end in arrival, but the actor spends most actions near the perimeter and often times out before detecting the exit. The wide connecting passage itself was crossed by every attempt that entered it ({audits['medium_wide']['entered_exit_room']}/{audits['medium_wide']['entered_corridor']}); the remaining failures occur in rooms. Its {wide['interruption_percent']:.2f}% premature interruption rate and {wide['guided_low_movement_actions']} low-movement guided actions still show substantial recovery work despite high completion. These observations do not isolate navigator choices from learned steering; the controls below validate physical routes, while the scored runs measure the combined system.

## Controls, timing and integrity

Before scoring, separate known-route controls passed **4/4 per suite**, covering four rotations. These controls use explicit layout waypoints with capped direct steering to validate the floor, controller, corridor and real exit trigger; their successes are not counted in the 200 Navigator 3 cases. After both scored batches, the first failed seed per rotation was replayed in that same explicit known-route mode. Layout records match their scored counterparts exactly. The full control counts are in [results]({base}/result.json).

| Selected failure controls | Known-route completions | Seeds |
| --- | ---: | --- |
{control_table}

Planner timing measures `QaNavigator3.Advance`, including its knowledge update. It excludes sensor capture outside that call, PPO inference, bridge/editor overhead and fixture construction. Largest observed calls were {audits['large_open']['planning_max_ms']:.2f} ms in large rooms and {audits['medium_wide']['planning_max_ms']:.2f} ms in the wide-corridor suite. Every call stayed within 64 planning queries / 256 expansions. Those counters do not by themselves bound all CPU work.

QA-50 SHA-256: `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; 656,793 model steps / 25,610 optimizer epochs / 4,700 training lineage episodes. In-memory weights, counters, checkpoint bytes and all run-owned source hashes verified unchanged. Project settings were restored. Navigator 1 remains selected; this task does not select or deploy a new pairing.

Reproduce with `python Training/evaluate_navigator3_room_scale.py`. [Campaign]({base}/campaign.json), [results]({base}/result.json), [large-room audit]({base}/large_open-evaluation/navigation-audit.json), [wide-corridor audit]({base}/medium_wide-evaluation/navigation-audit.json). Run-owned C# / Python sources, layouts, episodes, compressed action/event traces and terminal maps are retained beside them. Runtime Unity logs remain local under `Logs/qa76-navigator3-room-scale/{runtime.name}/`.
'''
(game/'Training/navigator3-room-scale-report.md').write_bytes(report.encode('utf-8'))
log=game/'Training/changelog/qa-player.md'
content=log.read_text(encoding='utf-8')
start=content.index('**QA-76 /'); end=content.index('**QA-75 /',start)
entry=f'''**QA-76 / Navigator 3 room-scale evaluation complete, 2026-11-17 UTC:** frozen saved QA-74 Navigator 3 + QA-50, SHA-256 acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64, unchanged 656,793 steps / 25,610 optimizer epochs / 4,700 training lineage episodes. Run exactly 100 large 100x100 open-room tests (seeds 550000-550099, random spawn/exit at least 60 units apart), then 100 two-medium-room tests (seeds 551000-551099, two 24x24 rooms with a straight 6-wide / 12-long corridor, about 5.8 clear). Each suite has 25 cases per quarter-turn; fresh observed memory, hidden exit, real exit trigger, dungeon-matched controller, vision 12 / waypoint cap 10, zero reward, no learning. Budget 120 seconds / 1,200 actions. Large exits **{large['exits']}/100**, by 60 seconds **{large['exits_within_60_seconds']}/100**, sensor discoveries **{large['discoveries']}/100**; missing guidance **{large['no_waypoint_percent']:.2f}%**, {large['assignments_per_100_guided_actions']:.2f} assignments/100 guided actions, {large['interruptions']} premature interruptions, {large['guided_low_movement_actions']} low-movement guided actions, planner mean/p95 {large['planning_mean_ms']:.2f}/{large['planning_p95_ms']:.2f} ms. Wide-corridor exits **{wide['exits']}/100**, by 60 seconds **{wide['exits_within_60_seconds']}/100**, discoveries **{wide['discoveries']}/100**; missing guidance **{wide['no_waypoint_percent']:.2f}%**, {wide['assignments_per_100_guided_actions']:.2f} assignments/100 guided actions, {wide['interruptions']} interruptions, {wide['guided_low_movement_actions']} low-movement guided actions, planner mean/p95 {wide['planning_mean_ms']:.2f}/{wide['planning_p95_ms']:.2f} ms. Large failures before/after sensor discovery {audits['large_open']['failed_before_discovery']}/{audits['large_open']['failed_after_discovery']}, wide failures {audits['medium_wide']['failed_before_discovery']}/{audits['medium_wide']['failed_after_discovery']}; discovery combines grid and semantic channels. Large-room perimeter-heavy exploration: {audits['large_open']['actions_within_2_units_of_outer_wall_centerline_percent']:.2f}% of actions within two units of outer wall centreline; wide corridor/far-room entries {audits['medium_wide']['entered_corridor']}/{audits['medium_wide']['entered_exit_room']} out of 100. Known-route geometry controls 4/4 per suite; separate first-failure-per-rotation controls and matched layouts retained. Controlled seeded fixtures, not generated-dungeon generalization or a matched comparison to QA-74/75. Weights/counters/sources unchanged, query/expansion bounds respected, settings restored. Navigator 1 stays selected; no new training, curriculum advancement or deployment. [Report](../navigator3-room-scale-report.md), [campaign](../../SavedModels/qa/local-waypoint-v1/diagnostics/{destination.name}/campaign.json).

'''
log.write_bytes((content[:start]+entry+content[end:]).encode('utf-8'))
guide=game/'Training/navigator3-report.md'; content=guide.read_text(encoding='utf-8')
section='''\n## Room-scale follow-up\n\nThe separate [QA-76 room-scale evaluation](navigator3-room-scale-report.md) tests 100 very large open rooms and 100 two-medium-room layouts joined by a wide corridor, with frozen QA-50 and unchanged Navigator 3. It reports both 60-second and 120-second scores, discovery, guidance states, waypoint turnover and spatial progress. These fixtures differ from the earlier generated two-room benchmark.\n'''
assert '## Room-scale follow-up' not in content
guide.write_bytes((content+section).encode('utf-8'))
readme=f'''# QA-76 / frozen Navigator 3 room-scale evaluation

Large open room: **{large['exits']}/100 exits**, {large['discoveries']}/100 discoveries; two medium rooms and wide corridor: **{wide['exits']}/100 exits**, {wide['discoveries']}/100 discoveries. At 60 seconds: {large['exits_within_60_seconds']}/100 and {wide['exits_within_60_seconds']}/100. Full budget 120 seconds / 1,200 actions.

See the game-owned `Training/navigator3-room-scale-report.md`, `campaign.json`, `result.json` and both evaluation navigation audits. The 200 scored cases are separate from explicit known-route geometry/failure controls. Sources and all scored records are retained; large action/event/map files are gzip-compressed. Analysis scripts are under `analysis/`. Frozen QA-50; zero new learning; Navigator 1 remains selected. File integrity is recorded in `checksums.json`.
'''
(destination/'README.md').write_bytes(readme.encode('utf-8'))
print(json.dumps(dict(report=str(game/'Training/navigator3-room-scale-report.md'),large_exits=large['exits'],wide_exits=wide['exits'])))
