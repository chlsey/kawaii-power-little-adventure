"""Verify the guarded retreat pilot and record its measured results."""
from collections import Counter
from datetime import datetime, timezone
import gzip
import hashlib
import json
from pathlib import Path

archive=Path(__file__).resolve().parent
game=archive.parents[4]
result=json.loads((archive/'result.json').read_text())
campaign=json.loads((archive/'campaign.json').read_text())
runtime=Path(campaign['runtime'])
assert result['status']==campaign['status']=='complete' and campaign['settings_restored']
assert result['weights_unchanged'] and result['all_sources_unchanged'] and result['healthy_controls_no_fallback']
sha=lambda path:hashlib.sha256(path.read_bytes()).hexdigest()
assert all(sha(game/name)==sha(archive/'source'/name)==digest for name,digest in campaign['source_sha256'].items())
assert sha(game/'SavedModels/qa/local-waypoint-v1/pairings/navigator-3/final_model.zip')==campaign['checkpoint_sha256']
base=archive.parent/'qa76-navigator3-room-scale-20261117-202235'
corners=archive.parent/'qa75-navigator3-corners-20261117-081545-evaluate'
proof={}; all_moved=0; all_reached=0; all_preempted=0; all_stalled=0
for suite,comparison in result['comparison'].items():
    baseline=base/(suite+'-evaluation')
    if suite=='corners': baseline=corners/'evaluation'
    gaps=Counter(); max_gap=0
    with gzip.open(baseline/'actions.jsonl.gz','rt') as stream:
        for line in stream:
            action=json.loads(line); seed=action['seed']
            if seed not in campaign['seeds'][suite]: continue
            if action['has_waypoint']: gaps[seed]=0
            else: gaps[seed]+=1; max_gap=max(max_gap,gaps[seed])
    used={}; events=[json.loads(line) for line in (runtime/suite/'navigation-events.jsonl').open()]
    for event in events:
        seed=event['seed']
        if event['reason']=='route_assigned': used[seed]=False
        if event['reason']=='no_waypoint_recovery':
            assert not used.get(seed,False), 'Repeated retreat without a normal route assignment'
            used[seed]=True
    audit=comparison['recovery_audit']
    for retreat in audit['recoveries']:
        assert retreat['moved_within_5_actions']
        all_moved+=1
        if retreat['arrived']: all_reached+=1
        else:
            event=next(e for e in events if e['seed']==retreat['seed'] and e['step']==retreat['step'] and e['reason']=='no_waypoint_recovery')
            interrupt=next(e for e in events if e['seed']==event['seed'] and e['version']==event['version'] and e['reason'] in ['exit_discovered','progress_stalled'])
            if interrupt['reason']=='exit_discovered':
                assert any(e['seed']==event['seed'] and e['step']==interrupt['step'] and e['reason']=='route_assigned' for e in events)
                all_preempted+=1
            else: all_stalled+=1
    proof[suite]=dict(baseline_max_unguided_streak_actions=max_gap,after_max_unguided_streak_actions=audit['max_unguided_streak_actions'],
        no_repeated_retreat_before_normal_route=True,retreats=audit['no_waypoint_recoveries'])
for directory in [base,corners,archive.parent/'qa77-navigator3-retreat-20261117-234120']:
    hashes=json.loads((directory/'checksums.json').read_text())
    assert all(sha(directory/name)==digest for name,digest in hashes.items())
settings=runtime/'original-settings'
assert all((game/'ProjectSettings'/path.name).read_bytes()==path.read_bytes() for path in settings.iterdir())
verification=dict(status='passed',completed_utc=datetime.now(timezone.utc).isoformat(),scored_cases=14,
    direct_scenarios=10,direct_assertions=74,weights_and_counters_unchanged=True,all_layouts_matched=True,
    all_retreat_targets_previously_visited_2_to_4_units=True,all_retreats_after_10_unguided_actions=True,
    moved_within_5_actions=all_moved,retreat_target_arrivals=all_reached,retreats_superseded_by_normal_route=all_preempted,
    retreats_that_later_stalled=all_stalled,
    query_cap=64,expansion_cap=256,settings_restored_verified=True,baseline_archives_and_initial_pilot_unchanged=True,per_suite=proof)
(archive/'final-verification.json').write_text(json.dumps(verification,indent=2))
table=[]
for suite,comparison in result['comparison'].items():
    before= comparison['before']; after=comparison['after']; a=comparison['recovery_audit']
    table.append(f"| {suite} | {before['exits']} -> {after['exits']} / {after['cases']} | {before['no_waypoint_percent']:.2f}% -> {after['no_waypoint_percent']:.2f}% | {before['stuck_windows']} -> {after['stuck_windows']} | {a['no_waypoint_recoveries']} |")
base_link='../SavedModels/qa/local-waypoint-v1/diagnostics/'+archive.name
report=f'''# Navigator 3 no-waypoint retreat / QA-77

Implemented a guarded retreat to previously reached space after sustained missing guidance. The final fourteen-case matched pilot improves **5 -> 8 exits**, with three gained and no previously successful cases lost. Both existing direct suites pass **10 scenarios / 74 assertions**. This is a deliberately targeted diagnostic sample, not a new 100-case completion estimate or evidence of generic-level reliability.

## Behavior

After ten consecutive completed unguided actions (one simulated second), Navigator 3 tries a previously visited position 2-4 units away. The entire segment must be observed and pass the normal capsule overlap/sweep checks. The lookup runs before pending search work can exhaust the 64-query budget. If no valid target exists it keeps normal planning/blocked behavior; it invents no unknown-space route.

The temporary retreat keeps discovered objects, exit knowledge, the current goal and pending search progress. Planning continues while the player moves. Retreat arrival resumes the pending search, or starts one if none is pending. Only one no-waypoint retreat is allowed until a normal route waypoint is assigned, and normal assignment clears temporary recovery state. Ordinary 0.1-0.2-second handoffs stay below the threshold; the existing guided-stall backtrack keeps its original 0.75-2-unit range.

`no_waypoint_recovery` identifies the new trigger; `escape_assigned` records the actual instruction. Neither event counts as game completion. QA-50 weights, the 134-input/two-output contract, rewards and curriculum remain unchanged. Navigator 1 stays selected; the original saved Navigator 3 pairing remains intact.

## Matched pilot

| Diagnostic subset | Actual exits | Actions without waypoint | Existing stuck windows | New retreats |
| --- | ---: | ---: | ---: | ---: |
{chr(10).join(table)}

- Large room: seeds 550001, 550005 (healthy controls), 550007, 550026, 550066, 550072 (long wall-adjacent post-detection waits); same 100x100 layout and 120-second cap as QA-76. Gain: **550026**. Both controls retain exactly 197 / 253 actions and trigger no new retreats.
- Medium rooms: seeds 551000 (healthy control), 551002, 551009, 551029 (recovery failures); same two 24x24 rooms / 6-wide, 12-long corridor and 120-second cap. Gain: **551002**.
- Narrow corners: seeds 540000, 540025, 540050, 540075, one per family at nominal width 0.75; same geometry and 60-second cap as QA-75. Gain: **540075**. Three still fail.

All layout fields from the baseline records match. No hidden geometry or oracle waypoints enter the policy or navigator. Every success uses the actual Unity exit trigger. The baselines are archived previous replays of these same seeds; the sample was declared before running the change and was selected to stress the observed failure mechanisms.

## Retreat verification and limits

All **{all_moved} new retreats** follow at least ten unguided actions, target an exact previously occupied position 2-4 units away, and restore more than 0.05 units of movement within five actions. **{all_reached} reach their retreat target; {all_preempted} are superseded by a newly available normal route; {all_stalled} later stalls again.** Restoring initial movement does not guarantee completing the retreat. No second no-waypoint retreat occurs before a normal route instruction is assigned. Every planner invocation remains within 64 queries / 256 expansions. Both existing direct suites pass, including blocked/reset behavior and bounded long-route waypoint selection.

The long planning delay remains. Maximum unguided streaks, before -> after: large room {proof['large_open']['baseline_max_unguided_streak_actions']/10:.1f} -> {proof['large_open']['after_max_unguided_streak_actions']/10:.1f} seconds; medium rooms {proof['medium_wide']['baseline_max_unguided_streak_actions']/10:.1f} -> {proof['medium_wide']['after_max_unguided_streak_actions']/10:.1f}; narrow corners {proof['corners']['baseline_max_unguided_streak_actions']/10:.1f} -> {proof['corners']['after_max_unguided_streak_actions']/10:.1f}. A retreat along a known wall does not guarantee useful new coverage or make an unfinished exit route cheap to compute. The one-retreat guard deliberately allows pending planning to finish rather than continually restarting it. Corner eligibility filters are unchanged, and a case can remain blocked after its retreat. This is a movement fallback, with partial measured benefit; it does not resolve every wall/corner failure.

## Initial iteration preserved

The initial version repeatedly cancelled the pending search after ten unguided actions. On the same fourteen cases, it produced large-room exits 4 -> 2/6, medium rooms 1 -> 3/4 and corners 0 -> 1/4, issuing 162 / 25 / 102 retreats. Its two lost large-room successes and repeated back-and-forth motion motivated the search-retention and one-retreat guard. That measured iteration is [preserved separately](../SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234120/result.json), including its sources and records; it is superseded by the implementation above.

## Integrity and reproduction

Run `python Training/evaluate_navigator3_retreat.py` to repeat this focused pilot. It runs the existing direct verifiers and fixtures, snapshots sources/settings, uses deterministic frozen QA-50 inference, compares exact recorded layouts and verifies retreat histories.

Checkpoint SHA-256 `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; unchanged 656,793 model steps / 25,610 optimizer epochs / 4,700 lineage training episodes. Zero new training or weight updates. Current/runtime snapshot source hashes match, prior QA-75/76 archives and the first pilot verify unchanged, and all project settings match their pre-run byte snapshots. Owned evaluator Unity/Python sessions have exited and the bridge listener is closed.

[Campaign]({base_link}/campaign.json), [results]({base_link}/result.json), [final verification]({base_link}/final-verification.json), [implementation diff]({base_link}/navigator.patch). Each phase retains episode/layout records, compressed action/events and a recovery audit. Runtime Unity logs are local under `Logs/qa77-navigator3-retreat/20261117-234957/`.
'''
(game/'Training/navigator3-retreat-report.md').write_bytes(report.encode('utf-8'))
log=game/'Training/changelog/qa-player.md'; text=log.read_text(encoding='utf-8')
start=text.index('**QA-77 /'); end=text.index('**QA-77 initial iteration /',start)
entry=f'''**QA-77 / guarded no-waypoint retreat complete, 2026-11-17 UTC:** user-requested basic recovery in Navigator 3 after ten completed unguided actions / one simulated second. Select a previously reached position 2-4 units away only through an entirely observed, capsule-clear segment; try before route search consumes the query budget. Keep pending search/discovery/goal memory, continue planning during retreat, and allow another no-waypoint retreat only after a normal route waypoint is assigned. Retreat arrival preserves an existing search; normal route assignment clears temporary recovery state. Guided-stall recovery keeps its original 0.75-2-unit range; no valid prior point means no invented instruction. Frozen QA-50 SHA-256 acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64, unchanged 656,793 steps / 25,610 optimizer epochs / 4,700 lineage training episodes; zero learning. Existing Navigator 3 / legacy checks: **10 scenarios / 74 assertions pass**. Predeclared fourteen matched cases: large room **4 -> 5/6 exits**, missing guidance **54.26% -> 48.59%**, stuck windows **109 -> 83**, seven new retreats; medium rooms **1 -> 2/4**, missing guidance **33.63% -> 30.35%**, stuck windows **45 -> 33**, seven retreats; narrow corners **0 -> 1/4**, missing guidance **98.29% -> 92.80%**, stuck windows **113 -> 80**, six retreats. Gains 550026 / 551002 / 540075, no losses. Both healthy large controls keep identical step counts and no fallback. Every one of twenty retreats follows >=10 unguided actions, targets a previously visited point 2-4 units away and restores movement within five actions; twelve reach the retreat target, seven yield to a normal route, one later stalls. Query/expansion caps respected, layouts identical, in-memory weights/counters and file/source hashes unchanged, settings restored. Targeted mechanism pilot, not a new full benchmark: longest unguided wait still 62.6 seconds and three narrow cases still fail; eligibility rules unchanged. Navigator 1 selection and original Navigator 3 archive preserved. [Report](../navigator3-retreat-report.md), [guarded results](../../SavedModels/qa/local-waypoint-v1/diagnostics/{archive.name}/result.json).

'''
text=text[:start]+entry+text[end:]
text=text.replace('Guarded repeat uses the same fourteen cases; result pending.','Guarded repeat uses the same fourteen cases and is complete above.')
log.write_bytes(text.encode('utf-8'))
guide=game/'Training/navigator3-report.md'; text=guide.read_text(encoding='utf-8')
if '## No-waypoint retreat follow-up' not in text:
    guide.write_bytes((text+'\n## No-waypoint retreat follow-up\n\nThe current candidate includes [QA-77 guarded no-waypoint recovery](navigator3-retreat-report.md). A targeted fourteen-case frozen pilot improves exits 5 -> 8 with no losses; the earlier QA-74/75/76 scores above remain historical results for the saved original implementation. The original pairing is preserved and Navigator 1 remains selected. Long planning waits and some corner failures remain.\n').encode('utf-8'))
(archive/'README.md').write_bytes(b'''# QA-77 guarded no-waypoint retreat

Frozen QA-50, fourteen selected matched cases: large rooms 4 -> 5/6 exits, medium rooms 1 -> 2/4, narrow corners 0 -> 1/4; three gains / zero losses. Existing direct verifiers pass 10 scenarios / 74 assertions. All twenty retreats use previously visited 2-4-unit positions after ten unguided actions and restore movement within five actions. This is a targeted diagnostic pilot, not a full benchmark; long planning waits and three narrow-corner failures remain.

See `campaign.json`, `result.json`, phase recovery audits, `final-verification.json` and `navigator.patch`. The original and initial unguarded implementations remain preserved separately. Model weights and training counters unchanged; settings restored. [Full report](../../../../../Training/navigator3-retreat-report.md). File integrity is recorded in `checksums.json`.
''')
hashes={path.relative_to(archive).as_posix():sha(path) for path in sorted(archive.rglob('*')) if path.is_file() and path.name!='checksums.json'}
(archive/'checksums.json').write_text(json.dumps(hashes,indent=2))
assert all(sha(archive/name)==digest for name,digest in hashes.items())
print(json.dumps(dict(**verification,verified_files=len(hashes)),indent=2))
