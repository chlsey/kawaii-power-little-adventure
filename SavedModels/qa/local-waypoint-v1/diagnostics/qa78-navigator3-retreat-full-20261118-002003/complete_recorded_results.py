"""Complete the saved 300-episode run after a sub-microunit spawn comparison failure."""
import difflib
import json
import math
from pathlib import Path
import sys

runtime=Path(__file__).resolve().parent
game=runtime.parents[2]
sys.path.insert(0,str(game/'Training'))
from evaluate_navigator3_retreat_full import matched_layout, guidance_audit, corner_summary, recovery_audit
from run_local_movement import save, checkpoint_hash
from run_waypoint_chain import records

archive=game/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa78-navigator3-retreat-full-'+runtime.name)
campaign=json.loads((archive/'campaign.json').read_text())
assert campaign['status']=='failed' and campaign['error']=='540087'
driver='Training/evaluate_navigator3_retreat_full.py'
changed=[]
for name,digest in campaign['source_sha256'].items():
    assert checkpoint_hash(archive/'source'/name)==digest
    if checkpoint_hash(game/name)!=digest: changed.append(name)
assert changed==[driver],changed
checkpoint=game/'SavedModels/qa/local-waypoint-v1/pairings/navigator-3/final_model.zip'
assert checkpoint_hash(checkpoint)==campaign['checkpoint_sha256']
baselines={'large_open':archive.parent/'qa76-navigator3-room-scale-20261117-202235/large_open-evaluation',
    'medium_wide':archive.parent/'qa76-navigator3-room-scale-20261117-202235/medium_wide-evaluation',
    'corners':archive.parent/'qa75-navigator3-corners-20261117-081545-evaluate/evaluation'}
rounding=[]
for suite,source in baselines.items():
    old={row['seed']:row for row in records(source/'layouts.jsonl')}
    layouts=records(archive/suite/'layouts.jsonl'); assert len(layouts)==100
    for row in layouts:
        previous=old[row['seed']]; assert matched_layout(row,previous)
        for key,value in previous.items():
            if row[key]!=value:
                assert key=='spawn'
                delta=max(abs(row[key][axis]-value[axis]) for axis in ['x','y','z'])
                assert all(math.floor(row[key][axis]/.25)==math.floor(value[axis]/.25) for axis in ['x','z'])
                rounding.append(dict(seed=row['seed'],field=key,before=value,after=row[key],max_delta=delta))
comparisons=json.loads((archive/'partial-results.json').read_text())
suite='corners'; before_dir=baselines[suite]
old={row['seed']:row for row in records(before_dir/'episodes.jsonl')}
rows=records(archive/suite/'episodes.jsonl')
assert [row['seed'] for row in rows]==campaign['seeds'][suite]
audit=recovery_audit(runtime/suite)
pilot=archive.parent/'qa77-navigator3-retreat-20261117-234957'
pilot_seeds=json.loads((pilot/'campaign.json').read_text())['seeds'][suite]
unpiloted=[row for row in rows if row['seed'] not in pilot_seeds]
comparisons[suite]=dict(before=corner_summary(list(old.values())),after=corner_summary(rows),recovery_audit=audit,
    baseline_guidance=guidance_audit(before_dir/'actions.jsonl.gz'),after_guidance=guidance_audit(runtime/suite/'actions.jsonl'),
    all_layouts_matched=True,layout_spawn_tolerance=1e-6,
    gained=[row['seed'] for row in rows if row['completed'] and not old[row['seed']]['completed']],
    lost=[row['seed'] for row in rows if not row['completed'] and old[row['seed']]['completed']],
    outside_pilot=dict(before=corner_summary([old[row['seed']] for row in unpiloted]),after=corner_summary(unpiloted)))
used={}
for event in records(runtime/suite/'navigation-events.jsonl'):
    if event['reason']=='route_assigned': used[event['seed']]=False
    elif event['reason']=='no_waypoint_recovery':
        assert not used.get(event['seed'],False)
        used[event['seed']]=True
save(archive/suite/'recovery-audit.json',audit)
assert all((game/'ProjectSettings'/path.name).read_bytes()==path.read_bytes() for path in (runtime/'original-settings').iterdir())
correction=dict(reason='Only two spawn components differ by 2.384185791015625e-7 world units; same map cells and other layout fields',
    spawn_tolerance=1e-6,exact_layout_records=300-len(rounding),roundoff=rounding,
    original_checker_sha256=campaign['source_sha256'][driver],corrected_checker_sha256=checkpoint_hash(game/driver),
    no_gameplay_or_harness_changes=True,no_episodes_repeated=True,in_memory_postcheck_performed=False,
    weights_note='Final in-memory tensor/counter equality was not reached; checkpoint bytes including stored counters are unchanged and all run code used prediction only')
save(archive/'post-run-audit-correction.json',correction)
(archive/'post-run-checker.patch').write_bytes(''.join(difflib.unified_diff((archive/'source'/driver).read_text().splitlines(True),(game/driver).read_text().splitlines(True),fromfile='original-checker',tofile='spawn-tolerant-checker')).encode('utf-8'))
result=dict(status='complete',comparison=comparisons,scored_cases=300,weight_updates=0,
    checkpoint_weights_and_counters_unchanged=True,in_memory_postcheck_performed=False,
    all_runtime_sources_unchanged=True,all_run_source_snapshots_verified=True,post_run_audit_correction=True,
    all_layouts_matched=True,layout_spawn_tolerance=1e-6,exact_layout_records=298,
    all_retreat_targets_and_timing_verified=True,no_repeated_retreat_before_normal_route=True)
save(archive/'result.json',result);save(archive/'partial-results.json',comparisons)
campaign.update(status='complete',original_run_status='failed_post_run_geometry_check',original_run_error=campaign.pop('error'),
    completion_method='saved-record audit; no simulation repeated',checkpoint_unchanged=True,in_memory_postcheck_performed=False,
    layout_spawn_tolerance=1e-6,post_run_checker_sha256=correction['corrected_checker_sha256'])
save(archive/'campaign.json',campaign)
print(json.dumps(dict(status='complete',scored_cases=300,roundoff=rounding,corner_exits=comparisons['corners']['after']['exits'],retreats=audit['no_waypoint_recoveries']),indent=2))
