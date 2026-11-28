"""Verify the completed campaign and retained traces, then record file checksums."""
from collections import Counter
import gzip
import hashlib
import json
from pathlib import Path
import shutil


runtime=Path(__file__).resolve().parent
game=runtime.parents[2]
archive=game/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa76-navigator3-room-scale-'+runtime.name)
campaign=json.loads((archive/'campaign.json').read_text())
result=json.loads((archive/'result.json').read_text())
assert campaign['status']==result['status']=='complete' and campaign['settings_restored']
assert result['frozen'] and result['weight_updates']==0 and result['all_sources_unchanged']
sha=lambda path: hashlib.sha256(path.read_bytes()).hexdigest()
assert sha(game/'SavedModels/qa/local-waypoint-v1/pairings/navigator-3/final_model.zip')==campaign['checkpoint_sha256']
for name,digest in campaign['source_sha256'].items():
    assert sha(game/name)==sha(archive/'source'/name)==digest, name
rows=lambda path:[json.loads(line) for line in path.open()]
action_counts={}; geometry_matches=0
for suite,seeds in campaign['suites'].items():
    directory=archive/(suite+'-evaluation')
    episodes=rows(directory/'episodes.jsonl'); summary=result['evaluation'][suite]
    assert [row['seed'] for row in episodes]==seeds and summary['cases']==100
    assert sum(row['completed'] for row in episodes)==summary['exits']
    assert sum(row['steps'] for row in episodes)==summary['actions']
    assert all(row['completed'] or row['steps']==1200 for row in episodes)
    assert all(row['max_queries']<=64 and row['max_expansions']<=256 for row in episodes)
    layouts={row['seed']:row for row in rows(directory/'layouts.jsonl')}
    assert not any(row['initial_exit_visible'] for row in layouts.values())
    for layout in rows(archive/(suite+'-geometry')/'layouts.jsonl'):
        assert layout==layouts[layout['seed']]; geometry_matches+=1
    counts=Counter(); status=Counter()
    with gzip.open(directory/'actions.jsonl.gz','rt') as stream:
        for line in stream:
            row=json.loads(line); counts[row['seed']]+=1
            assert row['step']==counts[row['seed']]
            if not row['has_waypoint']:
                assert row['move_x']==row['move_z']==0
                status[row['status']]+=1
    assert all(counts[row['seed']]==row['steps'] for row in episodes)
    assert dict(status)==summary['unguided_status']
    assert sum(status.values())==summary['no_waypoint_actions']
    action_counts[suite]=sum(counts.values())
sessions=[path for path in runtime.iterdir() if path.is_dir() and (path/'process.json').exists()]
assert all((path/'unity-finished.txt').exists() and not (path/'unity-failure.txt').exists() for path in sessions)
verification=dict(status='passed',scored_cases=200,scored_action_counts=action_counts,
    frozen_checkpoint_and_sources=True,zero_weights_updates=True,settings_restored_as_reported=True,
    exact_preflight_layout_matches=geometry_matches,all_action_sequences_and_unguided_masks_verified=True,
    all_sessions_finished=True,unity_pids=[json.loads((path/'process.json').read_text())['unity_pid'] for path in sessions])
(archive/'final-verification.json').write_text(json.dumps(verification,indent=2))
target=archive/'analysis/verify_room_scale.py'; shutil.copy2(Path(__file__),target)
hashes={path.relative_to(archive).as_posix():sha(path) for path in sorted(archive.rglob('*'))
    if path.is_file() and path.name!='checksums.json'}
(archive/'checksums.json').write_text(json.dumps(hashes,indent=2))
assert all(sha(archive/name)==digest for name,digest in hashes.items())
print(json.dumps(dict(**verification,verified_files=len(hashes)),indent=2))
