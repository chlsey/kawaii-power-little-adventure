"""Evaluate the frozen QA-81 Navigator 4 and QA-50 on four reserved 100-seed blocks."""
from collections import Counter
from datetime import datetime, timezone
import gzip
import json
import math
from pathlib import Path
import shutil
from subprocess import TimeoutExpired

import torch
from stable_baselines3 import PPO

from evaluate_navigator3_room_scale import retain
from evaluate_navigator4 import (CHECKPOINT, DIAGNOSTICS, SHA256, corners_phase, corners_summary,
                                 generated_phase, generated_summary, rooms_phase, rooms_summary)
from run_local_movement import GAME, checkpoint_hash, save
from run_waypoint_chain import records

PARENT = DIAGNOSTICS / 'qa81-navigator4-20261118-054716-full'
FIRST = dict(generated=762000, corners=763000, medium_wide=764000, large_open=765000)
CAP = dict(generated=600, corners=600, medium_wide=1200, large_open=1200)
FIXTURE_CHANGES = {'Assets/Editor/QaCornerNavigationSession.cs',
                   'Training/evaluate_navigator3_corners.py', 'Training/evaluate_navigator3_room_scale.py'}


def audit(directory, suite, seeds):
    rows = records(directory / 'episodes.jsonl')
    layouts = records(directory / 'layouts.jsonl')
    assert seeds == [r['seed'] for r in rows] == [r['seed'] for r in layouts]
    assert len(set(seeds)) == 100 and not any(r['initial_exit_visible'] for r in layouts)
    assert Counter(r['orientation'] for r in layouts) == {i: 25 for i in range(4)}
    if suite == 'generated':
        assert all(r['rooms'] == 2 for r in layouts)
    elif suite == 'corners':
        assert Counter(r['family'] for r in layouts) == {k: 25 for k in ('L_turn', 'S_bend', 'U_turn', 'wall_adjacent_L')}
        assert Counter(r['width'] for r in layouts) == {w: 20 for w in (0.75, 1, 1.25, 1.5, 2)}
    elif suite == 'medium_wide':
        assert all((r['room_count'], r['room_size'], r['width'], r['corridor_length']) == (2, 24, 6, 12) for r in layouts)
    else:
        assert all((r['room_count'], r['room_size']) == (1, 100) and
                   math.hypot(r['spawn']['x']-r['exit']['x'], r['spawn']['z']-r['exit']['z']) >= 59.9999 for r in layouts)

    steps, missing, streaks, reasons = Counter(), Counter(), Counter(), Counter()
    longest = max_queries = max_expansions = 0
    with gzip.open(directory / 'actions.jsonl.gz', 'rt', encoding='utf-8') as stream:
        for line in stream:
            r = json.loads(line)
            seed = r['seed']
            steps[seed] += 1
            assert r['step'] == steps[seed]
            max_queries = max(max_queries, r['queries'])
            max_expansions = max(max_expansions, r['expansions'])
            if r['has_waypoint']:
                distance = math.hypot(r['waypoint']['x']-r['position']['x'], r['waypoint']['z']-r['position']['z'])
                assert distance <= 10.0011, (seed, r['step'], distance)
                streaks[seed] = 0
            else:
                movement = r['action'] if suite == 'generated' else [r['move_x'], r['move_z']]
                assert all(value == 0 for value in movement)
                missing[seed] += 1
                streaks[seed] += 1
                longest = max(longest, streaks[seed])
                reasons[r['search_phase']] += 1
    assert max_queries <= 64 and max_expansions <= 256
    assert steps == {r['seed']: r['steps'] for r in rows}
    assert all(missing[r['seed']] == r['no_waypoint_actions'] for r in rows)
    assert all(0 < r['steps'] <= CAP[suite] and (r['completed'] or r['steps'] == CAP[suite]) for r in rows)
    summary = {'generated': generated_summary, 'corners': corners_summary}.get(suite, rooms_summary)(rows)
    return dict(cases=len(rows), exits=sum(r['completed'] for r in rows), discoveries=sum(r['exit_discovered'] for r in rows),
                timeouts=sum(not r['completed'] for r in rows),
                timeout_before_discovery=sum(not r['completed'] and not r['exit_discovered'] for r in rows),
                timeout_after_discovery=sum(not r['completed'] and r['exit_discovered'] for r in rows),
                actions=sum(steps.values()), missing_waypoint_actions=sum(missing.values()),
                cases_with_missing=len(missing), longest_gap_actions=longest, missing_by_search_phase=dict(reasons),
                timed_out_seeds=[r['seed'] for r in rows if not r['completed']], summary=summary)


# fresh hidden layouts -> frozen policy follows navigator 4 -> check real exit, every action and unchanged weights
def run():
    parent = json.loads((PARENT / 'campaign.json').read_text())
    old_fresh = json.loads((PARENT / 'fresh-generated/result.json').read_text())
    assert parent['status'] == old_fresh['status'] == 'complete'
    seeds = {suite: list(range(base, base+100)) for suite,base in FIRST.items()}
    requested = {s for group in seeds.values() for s in group}
    archived = {s for group in parent['seeds'].values() for s in group} | set(old_fresh['seeds'])
    assert len(requested) == 400 and not requested.intersection(archived)
    source_reference = dict(parent['source_sha256'])
    source_reference.update(json.loads((PARENT / 'integration-snapshot.json').read_text())['source_sha256'])
    hashes = {name: checkpoint_hash(GAME/name) for name in source_reference}
    changed = {name for name in hashes if hashes[name] != source_reference[name]}
    assert changed <= FIXTURE_CHANGES, changed
    runner = Path(__file__).resolve().relative_to(GAME).as_posix()
    hashes[runner] = checkpoint_hash(GAME/runner)
    assert checkpoint_hash(CHECKPOINT) == SHA256
    torch.set_num_threads(1)
    model = PPO.load(CHECKPOINT, device='cpu')
    model.policy.set_training_mode(False)
    assert model.observation_contract == 'local-waypoint-v1'
    counters = model.num_timesteps, model._n_updates
    assert counters == (parent['model_steps'], parent['optimizer_epochs'])
    weights = {key: tensor.clone() for key, tensor in model.policy.state_dict().items()}

    name = 'qa82-navigator4-' + datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S') + '-fresh-four'
    archive, runtime = DIAGNOSTICS/name, GAME/'Logs'/name
    archive.mkdir(); runtime.mkdir()
    for src in hashes:
        target = archive/'source'/src
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(GAME/src, target)
    settings = {p: p.read_bytes() for p in (GAME/'ProjectSettings').iterdir() if p.is_file()}
    backup = runtime/'original-settings'; backup.mkdir()
    for p,data in settings.items():
        (backup/p.name).write_bytes(data)
    campaign = dict(status='running', qa_id='QA-82', parent=PARENT.name, navigator='Navigator 4', checkpoint='QA-50',
                    checkpoint_sha256=SHA256, model_steps=counters[0], optimizer_epochs=counters[1],
                    lineage_training_episodes=4700, new_training_episodes=0, action_seconds=0.1, action_caps=CAP,
                    reward=0, deterministic=True, runtime=str(runtime), seeds=seeds, source_sha256=hashes,
                    fixture_only_source_changes=sorted(changed), editor_shutdown_timeouts=[])
    save(archive/'campaign.json', campaign)
    print(archive, flush=True)
    results = {}
    try:
        for suite, group in seeds.items():
            try:
                if suite == 'generated':
                    generated_phase(runtime, suite, group, model=model, observed=True, navigator4=True)
                elif suite == 'corners':
                    corners_phase(runtime, archive, suite, group, model=model, navigator4=True, first_seed=group[0])
                else:
                    rooms_phase(runtime, archive, suite, suite, group, model=model, navigator4=True, first_seed=group[0])
            except TimeoutExpired:
                # A finished editor can hang during shutdown. Score only a closed, fully verified episode stream.
                last = runtime/suite
                if not all((last/marker).is_file() for marker in ('session-finished.txt', 'unity-finished.txt')):
                    raise
                campaign['editor_shutdown_timeouts'].append(suite)
                for marker in ('session-finished.txt', 'unity-finished.txt'):
                    (archive/suite).mkdir(exist_ok=True)
                    shutil.copy2(last/marker, archive/suite/marker)
            if suite == 'generated':
                retain(runtime/suite, archive/suite)
            results[suite] = audit(archive/suite, suite, group)
            save(archive/'results.json', results)
            print(json.dumps(dict(verified=suite, exits=results[suite]['exits'],
                                  missing=results[suite]['missing_waypoint_actions'])), flush=True)
        assert (model.num_timesteps, model._n_updates) == counters and checkpoint_hash(CHECKPOINT) == SHA256
        assert all(torch.equal(value, model.policy.state_dict()[key]) for key,value in weights.items())
        assert all(checkpoint_hash(GAME/src) == checkpoint_hash(archive/'source'/src) == sha for src,sha in hashes.items())
        campaign.update(status='complete', scored_episodes=sum(r['cases'] for r in results.values()),
                        weights_and_counters_verified=True, sources_verified=True)
    except BaseException as error:
        campaign.update(status='failed', error=repr(error))
        raise
    finally:
        for p,data in settings.items():
            if p.read_bytes() != data:
                p.write_bytes(data)
        campaign['settings_restored'] = all(p.read_bytes() == data for p,data in settings.items())
        save(archive/'campaign.json', campaign)


if __name__ == '__main__':
    run()
