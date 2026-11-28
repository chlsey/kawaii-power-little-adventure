"""Verify retained QA-78 results and publish the completed matched evaluation."""
from collections import Counter, defaultdict
from datetime import datetime, timezone
import gzip
import hashlib
import json
from pathlib import Path
import shutil

runtime=Path(__file__).resolve().parent
game=runtime.parents[2]
archive=game/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa78-navigator3-retreat-full-'+runtime.name)
campaign=json.loads((archive/'campaign.json').read_text())
result=json.loads((archive/'result.json').read_text())
assert campaign['status']==result['status']=='complete' and campaign['settings_restored']
assert result['checkpoint_weights_and_counters_unchanged'] and result['all_runtime_sources_unchanged']
correction=json.loads((archive/'post-run-audit-correction.json').read_text())
sha=lambda path:hashlib.sha256(path.read_bytes()).hexdigest()
for name,digest in campaign['source_sha256'].items():
    assert sha(archive/'source'/name)==digest,name
    if name=='Training/evaluate_navigator3_retreat_full.py':
        assert sha(game/name)==correction['corrected_checker_sha256']
    else: assert sha(game/name)==digest,name
assert sha(game/'SavedModels/qa/local-waypoint-v1/pairings/navigator-3/final_model.zip')==campaign['checkpoint_sha256']
base=archive.parent/'qa76-navigator3-room-scale-20261117-202235'
corners=archive.parent/'qa75-navigator3-corners-20261117-081545-evaluate'
pilot=archive.parent/'qa77-navigator3-retreat-20261117-234957'
read=lambda path:[json.loads(line) for line in path.open()]
detail={}; total_actions=0; total_retreats=0; moved=0; outcomes=Counter(); pilot_changes=[]
for suite,comparison in result['comparison'].items():
    directory=archive/suite
    episodes={row['seed']:row for row in read(directory/'episodes.jsonl')}
    assert list(episodes)==campaign['seeds'][suite] and len(episodes)==100
    before_directory=base/(suite+'-evaluation')
    if suite=='corners': before_directory=corners/'evaluation'
    old={row['seed']:row for row in read(before_directory/'episodes.jsonl')}
    assert sum(row['completed'] for row in episodes.values())==comparison['after']['exits']
    assert comparison['gained']==[seed for seed,row in episodes.items() if row['completed'] and not old[seed]['completed']]
    assert comparison['lost']==[seed for seed,row in episodes.items() if not row['completed'] and old[seed]['completed']]
    counts=Counter(); unguided=Counter()
    with gzip.open(directory/'actions.jsonl.gz','rt') as stream:
        for line in stream:
            row=json.loads(line); counts[row['seed']]+=1
            assert row['step']==counts[row['seed']]
            if not row['has_waypoint']:
                assert row['move_x']==row['move_z']==0
                unguided[row['status']]+=1
    assert all(counts[seed]==row['steps'] for seed,row in episodes.items())
    assert dict(unguided)==comparison['after_guidance']['unguided_status']
    assert all(row['max_queries']<=64 and row['max_expansions']<=256 for row in episodes.values())
    total_actions+=sum(counts.values())
    with gzip.open(directory/'navigation-events.jsonl.gz','rt') as stream:
        events=[json.loads(line) for line in stream]
    by_version=defaultdict(list)
    for event in events: by_version[(event['seed'],event['version'])].append(event)
    for event in events:
        if event['reason']!='no_waypoint_recovery': continue
        later=by_version[(event['seed'],event['version'])]
        if any(row['reason']=='waypoint_arrived' for row in later): outcome='arrived'
        elif any(row['reason']=='exit_discovered' for row in later): outcome='normal_route_preemption'
        elif any(row['reason']=='progress_stalled' for row in later): outcome='stalled'
        elif any(row['reason']=='segment_invalid' for row in later): outcome='segment_invalid'
        elif episodes[event['seed']]['completed']: outcome='completed_before_retreat_arrival'
        else: outcome='unresolved_at_cap'
        outcomes[outcome]+=1
    audit=comparison['recovery_audit']; total_retreats+=audit['no_waypoint_recoveries']
    moved+=sum(row['moved_within_5_actions'] for row in audit['recoveries'])
    prior_pilot={row['seed']:row for row in read(pilot/suite/'episodes.jsonl')}
    for seed,row in prior_pilot.items():
        if row['completed']!=episodes[seed]['completed']: pilot_changes.append(seed)
    detail[suite]=dict(actions=sum(counts.values()),retreats=audit['no_waypoint_recoveries'],
        moved_within_5_actions=sum(row['moved_within_5_actions'] for row in audit['recoveries']),
        cases=len(episodes),gained=len(comparison['gained']),lost=len(comparison['lost']))
    if suite=='corners':
        detail[suite]['by_width']={str(width):dict(cases=sum(row['width']==width for row in episodes.values()),
            before=sum(row['width']==width and row['completed'] for row in old.values()),
            after=sum(row['width']==width and row['completed'] for row in episodes.values())) for width in sorted({row['width'] for row in episodes.values()})}
        detail[suite]['by_family']={family:dict(before=sum(row['family']==family and row['completed'] for row in old.values()),
            after=sum(row['family']==family and row['completed'] for row in episodes.values())) for family in sorted({row['family'] for row in episodes.values()})}
for directory in [base,corners,pilot]:
    hashes=json.loads((directory/'checksums.json').read_text())
    assert all(sha(directory/name)==digest for name,digest in hashes.items())
assert all((game/'ProjectSettings'/path.name).read_bytes()==path.read_bytes() for path in (runtime/'original-settings').iterdir())
assert all((runtime/suite/'unity-finished.txt').exists() for suite in result['comparison'])
verification=dict(status='passed',completed_utc=datetime.now(timezone.utc).isoformat(),scored_cases=300,
    actions=total_actions,retreats=total_retreats,moved_within_5_actions=moved,retreat_outcomes=dict(outcomes),
    checkpoint_and_runtime_sources_unchanged=True,original_archives_unchanged=True,all_action_sequences_and_masks_verified=True,
    all_layouts_and_retreat_targets_verified=True,query_cap=64,expansion_cap=256,settings_restored_verified=True,
    layout_exact_records=298,spawn_comparison_tolerance=1e-6,max_spawn_difference=max(row['max_delta'] for row in correction['roundoff']),
    completed_from_saved_records=True,in_memory_final_equality_check_performed=False,
    pilot_outcome_changes=pilot_changes,details=detail)
roundoff_seeds=[row['seed'] for row in correction['roundoff']]
old_corner={row['seed']:row for row in read(corners/'evaluation/episodes.jsonl')}
new_corner={row['seed']:row for row in read(archive/'corners/episodes.jsonl')}
assert all(old_corner[seed]['completed']==new_corner[seed]['completed'] for seed in roundoff_seeds)
verification['roundoff_cases_completion_unchanged']=True
(archive/'final-verification.json').write_text(json.dumps(verification,indent=2))

comparison=result['comparison']; labels={'large_open':'100x100 open room','medium_wide':'Two 24x24 rooms, wide corridor','corners':'Corner fixtures'}
table=[]; outside=[]
for suite,entry in comparison.items():
    before=entry['before']; after=entry['after']; audit=entry['recovery_audit']
    table.append(f"| {labels[suite]} | {before['exits']}/100 | {after['exits']}/100 | {len(entry['gained'])} / {len(entry['lost'])} | {before['no_waypoint_percent']:.2f}% -> {after['no_waypoint_percent']:.2f}% |")
    b=entry['outside_pilot']['before']; a=entry['outside_pilot']['after']
    outside.append(f"| {labels[suite]} | {a['cases']} | {b['exits']} -> {a['exits']} |")
metrics=[]
for label,key in [('Actions','actions'),('Assignments / 100 guided actions','assignments_per_100_guided_actions'),
    ('Interrupted assignments, %','interruption_percent'),('Guided low-movement actions','guided_low_movement_actions'),
    ('Stationary/stuck windows','stuck_windows'),('Recovery attempts','recovery_attempts'),
    ('Planner mean, ms','planning_mean_ms'),('Planner p95, ms','planning_p95_ms')]:
    cells=[]
    for entry in comparison.values():
        b=entry['before'][key]; a=entry['after'][key]
        cells.append(f'{b:.2f} -> {a:.2f}' if isinstance(b,float) else f'{b:,} -> {a:,}')
    metrics.append('| '+label+' | '+' | '.join(cells)+' |')
gaps=[]; statuses=[]
for suite,entry in comparison.items():
    b=entry['baseline_guidance']; a=entry['after_guidance']
    gaps.append(f"| {labels[suite]} | {b['max_unguided_streak_actions']/10:.1f} -> {a['max_unguided_streak_actions']/10:.1f} | {detail[suite]['moved_within_5_actions']}/{detail[suite]['retreats']} |")
    for state in sorted(set(b['unguided_status'])|set(a['unguided_status'])):
        statuses.append(f"| {labels[suite]} | {state} | {b['unguided_status'].get(state,0):,} | {a['unguided_status'].get(state,0):,} |")
widths=[]
for width,row in detail['corners']['by_width'].items():
    widths.append(f"| {width} | {row['before']}/{row['cases']} | {row['after']}/{row['cases']} |")
base_link='../SavedModels/qa/local-waypoint-v1/diagnostics/'+archive.name
headline='; '.join(f"{labels[suite]} **{entry['before']['exits']} -> {entry['after']['exits']}/100**" for suite,entry in comparison.items())
report=f'''# Full guarded-retreat evaluation / QA-78

Completed all **300 frozen matched cases** with the exact QA-77 guarded Navigator 3: {headline}. Interpret each layout group separately; aggregate completion can hide regressions. No algorithm, policy, reward or curriculum changes were made during this evaluation.

## Conditions

The room suites replay QA-76 seeds 550000-550099 and 551000-551099 with their original 120-second / 1,200-action cap. Geometry is one 100x100 room, or two 24x24 rooms joined by a straight 6-wide / 12-long corridor (approximately 5.8 clear). The corner suite replays QA-75 seeds 540000-540099 at its original 60-second / 600-action cap: four families, five nominal widths 0.75/1/1.25/1.5/2, 25 cases per family and 20 per width. Each suite has 25 cases per rotation. The actor, 12-unit vision, ten-unit waypoint cap, initial hidden exit, fresh observed memory and real Unity completion trigger match the baseline records.

No generator routes or oracle waypoints are supplied. These are controlled fixtures with varied placements/rotations, not 300 independent generated dungeons. The fourteen pilot cases overlap this evaluation; the 286 cases outside that pilot are reported separately. They were also present in the earlier diagnostic data, so they are not an independent holdout.

The baseline is the archived QA-75/76 replay, one recorded attempt per seed, rather than a newly repeated baseline campaign. Walls, route nodes, exits and controller metadata match exactly. Two spawn components differ by 0.0000002384 world units and match within a 0.000001-unit comparison tolerance; the other 298 layout records are exact. The affected spawns stay in the same 0.25-unit map cells. The checkpoint bytes match exactly; there are no repeated-trial uncertainty estimates. The earlier ten-scenario / 74-assertion direct verification is referenced because runtime and verifier source bytes are unchanged, rather than rerun. The actual 300 policy evaluations are new.

## Completion and missing guidance

| Layout, 100 cases each | Before | Guarded retreat | Gained / lost | Actions without waypoint |
| --- | ---: | ---: | ---: | ---: |
{chr(10).join(table)}

| Cases outside the fourteen-case pilot | Cases | Exits before -> after |
| --- | ---: | ---: |
{chr(10).join(outside)}

## Turnover, movement and timing

| Metric, before -> after | Huge room | Wide corridor | Corners |
| --- | ---: | ---: | ---: |
{chr(10).join(metrics)}

The existing stuck metric includes waiting without instructions and counts windows, not distinct wall collisions. Low movement means less than 0.02 units per action. Planner timing measures `QaNavigator3.Advance`; sensor work outside that call, policy inference, bridge/editor overhead and fixture construction are excluded. Changes in the mix of active planning and idle calls affect these timing averages, so these are not isolated CPU-optimization measurements.

| Layout | Longest unguided streak, seconds before -> after | Retreats moving >0.05 units within five actions |
| --- | ---: | ---: |
{chr(10).join(gaps)}

There were **{total_retreats} issued no-waypoint retreats**, with **{moved} restoring initial movement** under the criterion above. Event outcomes are {json.dumps(dict(outcomes),sort_keys=True)}. Initial motion does not guarantee reaching the retreat target or completing the level. All issued retreats follow ten unguided actions and target an exact previously visited position 2-4 units away. Every path uses the existing fully observed, full-capsule validation. The one-retreat guard is verified across all event histories: another retreat requires a normal route assignment.

## Missing-waypoint states

| Layout | Recorded state | Before unguided actions | After unguided actions |
| --- | --- | ---: | ---: |
{chr(10).join(statuses)}

`HasWaypoint` is the authoritative guidance flag. Labels can retain the last mode while a search is pending. In particular, after a retreat arrives and its retained search continues, the string can remain recovering even though the temporary recovery flag is cleared and no waypoint exists. Those counts do not mean the actor is actively moving through a recovery instruction. All recorded unguided actions have zero movement commands.

## Corner widths

| Nominal width | Baseline exits | Guarded-retreat exits |
| --- | ---: | ---: |
{chr(10).join(widths)}

The original wall thickness remains 0.1, leaving approximately nominal width minus 0.1 as clear space. These groups contain distinct seeded fixtures, not matched width perturbations of the same layouts. Per-family counts are in the final verification artifact.

## Interpretation and integrity

This is a measured recovery fallback, not a guarantee of continuous guidance. It retains useful search work and prevents repeated retreats from resetting the same unfinished search, but leaves short handoff delays, long pending searches and frontier eligibility rules unchanged. Both gained and lost cases are retained in the results, along with per-retreat movement checks. Navigator 1 remains selected and the original Navigator 3 pairing is preserved; no automatic promotion or deployment follows from this evaluation.

All 300 case identities, complete action sequences, zero-command masks, archived input files, runtime source snapshots, budget limits and pre-run project settings verify. Pilot cases with changed completion outcomes in this replay: {json.dumps(pilot_changes)}. Each call respects 64 planning queries / 256 expansions. QA-50 SHA-256 is `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; checkpoint bytes, including stored 656,793 model steps / 25,610 optimizer epochs / 4,700 lineage training episodes, are unchanged. Inference-only code was used, with zero new training.

The original driver stopped during its final corner-layout comparison, after all 300 episodes had completed, because it required bit-exact spawn floats. The checker was corrected after the run to tolerate only sub-microunit spawn rounding; all other recorded geometry fields remain exact. The remaining audit was completed from saved records with no episode repeated and no gameplay changes. The original checker/source snapshot, its failure and the [post-run correction]({base_link}/post-run-audit-correction.json) are preserved. The final in-memory tensor/counter equality check was not reached before the driver exited; checkpoint hashes and run-source verification passed, but that missing in-memory check is not claimed as performed.

Reproduce with `python Training/evaluate_navigator3_retreat_full.py`. [Campaign]({base_link}/campaign.json), [results]({base_link}/result.json), [verification]({base_link}/final-verification.json), [implementation and pilot](navigator3-retreat-report.md). Each suite retains layouts, episodes, compressed actions/events and a recovery audit. Unity logs and original settings snapshots remain local under `Logs/qa78-navigator3-retreat-full/{runtime.name}/`.
'''
(game/'Training/navigator3-retreat-full-report.md').write_bytes(report.encode('utf-8'))
wide_before={row['seed']:row for row in read(base/'medium_wide-evaluation/episodes.jsonl')}
wide_after={row['seed']:row for row in read(archive/'medium_wide/episodes.jsonl')}
regressions=[]
for seed in comparison['medium_wide']['lost']:
    regressions.append(dict(seed=seed,before={key:wide_before[seed][key] for key in ['steps','completed','exit_discovered','final_status','no_waypoint_actions','final_exit_distance']},
        after={key:wide_after[seed][key] for key in ['steps','completed','exit_discovered','final_status','no_waypoint_actions','final_exit_distance']}))
(archive/'wide-room-regressions.json').write_text(json.dumps(regressions,indent=2))
example=wide_after[551003]; old_example=wide_before[551003]
interpretation=f'''The effect is mixed across these fixtures. Large-room completion changes {comparison['large_open']['before']['exits']} -> {comparison['large_open']['after']['exits']}/100 and corners {comparison['corners']['before']['exits']} -> {comparison['corners']['after']['exits']}/100, while the wide-room suite changes {comparison['medium_wide']['before']['exits']} -> {comparison['medium_wide']['after']['exits']}/100. The wide suite loses four previously successful cases while gaining three; missing-waypoint time is essentially unchanged and its longest unguided streak increases from 53.5 to 99.0 simulated seconds. The fallback therefore remains experimental rather than a general fix for missing guidance.

A concrete wide-room regression is seed 551003: the archived baseline reaches the exit in {old_example['steps']/10:.1f} simulated seconds, while the retreat version times out at {example['steps']/10:.1f} seconds, never records an exit discovery and ends {example['final_status']} with {example['no_waypoint_actions']} unguided actions. Its retreat mechanics pass the safety/history checks, so initial movement restoration alone is insufficient evidence of useful navigation. [All four wide-room regressions]({base_link}/wide-room-regressions.json) are retained. This comparison does not isolate the internal reason for each regression or measure a proposed repair.

'''
report=report.replace('## Interpretation and integrity\n\n','## Interpretation and integrity\n\n'+interpretation)
(game/'Training/navigator3-retreat-full-report.md').write_bytes(report.encode('utf-8'))
log=game/'Training/changelog/qa-player.md'; text=log.read_text(encoding='utf-8')
start=text.index('**QA-78 /'); end=text.index('**QA-77 /',start)
parts=[]
for suite,entry in comparison.items():
    b=entry['before']; a=entry['after']
    parts.append(f"{labels[suite]} exits **{b['exits']} -> {a['exits']}/100**, gained/lost {len(entry['gained'])}/{len(entry['lost'])}, missing guidance **{b['no_waypoint_percent']:.2f}% -> {a['no_waypoint_percent']:.2f}%**, interrupted assignments {b['interruption_percent']:.2f}% -> {a['interruption_percent']:.2f}%, stuck windows {b['stuck_windows']} -> {a['stuck_windows']}, retreats {detail[suite]['retreats']}")
entry=f'''**QA-78 / full guarded-retreat evaluation complete, 2026-11-18 UTC:** user-requested broader test, with exact QA-77 guarded Navigator 3 and frozen QA-50 SHA-256 acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64, unchanged 656,793 steps / 25,610 optimizer epochs / 4,700 lineage training episodes. Replay all 300 original fixtures: large 100x100 rooms, seeds 550000-550099; two 24x24 rooms with 6-wide / 12-long corridor, seeds 551000-551099; four corner families / five widths 0.75-2, seeds 540000-540099. Room cap 120 seconds / 1,200 actions, corners 60 seconds / 600 actions; vision 12, waypoint cap 10, hidden exits / fresh observed memory, real completion trigger, zero reward and no oracle guidance. {'; '.join(parts)}. All {total_retreats} retreat targets and timing satisfy the guard; {moved} restore movement within five actions. Longest unguided streaks before/after, seconds: {', '.join(suite+' '+str(e['baseline_guidance']['max_unguided_streak_actions']/10)+'/'+str(e['after_guidance']['max_unguided_streak_actions']/10) for suite,e in comparison.items())}. Report the 286 cases outside the fourteen-case pilot separately; these are reused diagnostics, not independent generalization. Existing 74-assertion direct verification is referenced because code bytes are identical, not rerun. Layout matching: 298 exact records plus two spawn components within 0.000001 units (maximum 0.0000002384), with unchanged map cells and all other geometry fields exact. The final corner comparison originally stopped after all 300 episodes; the audit was completed from saved records after correcting only the comparator. Runtime sources, checkpoint bytes/stored counters, action sequences, budget caps, old archive checksums and original settings verify. Final in-memory tensor/counter equality was not reached and is not claimed. No algorithm changes during testing, no training, selection change or deployment. [Report](../navigator3-retreat-full-report.md), [results](../../SavedModels/qa/local-waypoint-v1/diagnostics/{archive.name}/result.json).

'''
log.write_bytes((text[:start]+entry+text[end:]).encode('utf-8'))
prior=game/'Training/navigator3-retreat-report.md'; text=prior.read_text(encoding='utf-8')
if '## Full 300-case evaluation' not in text:
    prior.write_bytes((text+'\n## Full 300-case evaluation\n\nThe [QA-78 matched evaluation](navigator3-retreat-full-report.md) tests all 100 cases from each prior room/corner suite with this same implementation and frozen QA-50. It reports both gains and regressions, with the 286 cases outside this pilot separately. Use those full results when judging the fallback beyond the targeted fourteen cases.\n').encode('utf-8'))
guide=game/'Training/navigator3-report.md'; text=guide.read_text(encoding='utf-8')
if '## Full retreat benchmark' not in text:
    guide.write_bytes((text+'\n## Full retreat benchmark\n\nThe [QA-78 full recovery evaluation](navigator3-retreat-full-report.md) compares the unchanged guarded retreat with the original Navigator 3 on all 300 controlled QA-75/76 cases. Completion, missing guidance, regressions and cases outside the targeted pilot are recorded separately. This adds no training or automatic model/navigator selection.\n').encode('utf-8'))
(archive/'README.md').write_bytes((f'''# QA-78 / full guarded-retreat evaluation

Completed all 300 matched frozen-policy cases. {headline}.

The guarded QA-77 source and QA-50 weights are unchanged. Source snapshots, per-suite episodes/layouts, compressed action/events, retreat audits, gains/losses and the 286 cases outside the pilot are retained here. See `result.json` and `final-verification.json`. The earlier 74-assertion verification is referenced through byte-identical source; those checks were not rerun. No new training or automatic selection/deployment. The baseline uses archived single replays of the same controlled fixtures; it is not independent generated-dungeon generalization.

[Full report](../../../../../Training/navigator3-retreat-full-report.md). File hashes are recorded in `checksums.json`.
''').encode('utf-8'))
assert sum(outcomes.values())==total_retreats
shutil.copy2(Path(__file__),archive/'finalize.py')
shutil.copy2(runtime/'complete_recorded_results.py',archive/'complete_recorded_results.py')
hashes={path.relative_to(archive).as_posix():sha(path) for path in sorted(archive.rglob('*')) if path.is_file() and path.name!='checksums.json'}
(archive/'checksums.json').write_text(json.dumps(hashes,indent=2))
assert all(sha(archive/name)==digest for name,digest in hashes.items())
print(json.dumps(dict(**verification,verified_files=len(hashes)),indent=2))
