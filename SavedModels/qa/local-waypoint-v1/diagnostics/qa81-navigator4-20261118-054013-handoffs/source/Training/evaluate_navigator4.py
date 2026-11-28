"""Compare Navigator 4 with recorded Navigator 3 episodes using the same frozen QA-50 policy."""
import argparse
from collections import Counter
from datetime import datetime, timezone
import gzip
import json
import shutil

from run_local_movement import GAME, checkpoint_hash, save
import torch
from stable_baselines3 import PPO
from run_waypoint_chain import records
from evaluate_navigator3 import SHA256, audit as generated_summary
from evaluate_navigator3_corners import phase as corners_phase, summary as corners_summary
from evaluate_navigator3_room_scale import phase as rooms_phase, summary as rooms_summary
from evaluate_navigator3_retreat import CHECKPOINT, verify
from evaluate_navigator3_retreat_full import matched_layout
from evaluate_navigation_clearance import geometry_key, retain_phase
from evaluate_two_room_navigation import phase as generated_phase

DIAGNOSTICS = GAME / 'SavedModels/qa/local-waypoint-v1/diagnostics'
GUARDED = DIAGNOSTICS / 'qa78-navigator3-retreat-full-20261118-002003'
GENERATED = DIAGNOSTICS / 'qa74-navigator3-20261117-031929-evaluate/evaluation'
PREVIOUS = DIAGNOSTICS / 'qa80-navigator4-20261118-050224-full'
FIRST = dict(generated=530000, corners=540000, medium_wide=551000, large_open=550000)
WIDE_STALLS = [11, 25, 41, 49, 53, 57, 59, 61, 74, 83, 89]
PILOT = dict(corners=[0, 1, 4, 25, 50, 75],
             medium_wide=sorted([2, 3, 9, 27, *WIDE_STALLS]),
             large_open=[1, 5, 7, 26, 66, 72], generated=[0, 1, 2, 3, 5, 9, 15])


def guidance(path, generated, seeds, current=False):
    reasons = Counter()
    phases = Counter()
    streaks = Counter()
    actions = Counter()
    longest = 0
    with gzip.open(path, 'rt') as stream:
        for line in stream:
            row = json.loads(line)
            seed = row['seed']
            if seed not in seeds:
                continue
            actions[seed] += 1
            assert row['step'] == actions[seed]
            if current:
                assert row['queries'] <= 64 and row['expansions'] <= 256
            if row['has_waypoint']:
                streaks[seed] = 0
                continue
            movement = row['action'] if generated else [row['move_x'], row['move_z']]
            assert all(value == 0 for value in movement)
            reasons[row['navigation_status' if generated else 'status']] += 1
            if current:
                phases[row['search_phase']] += 1
            streaks[seed] += 1
            longest = max(longest, streaks[seed])
    return dict(actions=sum(actions.values()), missing=sum(reasons.values()), longest_actions=longest,
                missing_by_status=dict(reasons), missing_by_search_phase=dict(phases))


# frozen policy -> replay hidden layouts -> compare real exits, gaps and cost -> verify weights and sources
def run(mode):
    torch.set_num_threads(1)
    assert checkpoint_hash(CHECKPOINT) == SHA256
    model = PPO.load(CHECKPOINT, device='cpu')
    model.policy.set_training_mode(False)
    assert model.observation_contract == 'local-waypoint-v1'
    weights = {key: tensor.clone() for key, tensor in model.policy.state_dict().items()}
    counters = model.num_timesteps, model._n_updates
    stamp = datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    name = f'qa81-navigator4-{stamp}-{mode}'
    directory = GAME / 'Logs' / name
    archive = DIAGNOSTICS / name
    directory.mkdir(parents=True)
    archive.mkdir()
    settings = {p: p.read_bytes() for p in (GAME / 'ProjectSettings').iterdir() if p.is_file()}
    saved_settings = directory / 'original-settings'
    saved_settings.mkdir()
    for path, data in settings.items():
        (saved_settings / path.name).write_bytes(data)
    seeds = {suite: [base + offset for offset in (PILOT[suite] if mode == 'pilot' else range(100))]
             for suite, base in FIRST.items()}
    if mode == 'stalls':
        seeds = {'medium_wide': [FIRST['medium_wide'] + offset for offset in WIDE_STALLS]}
    if mode == 'handoffs':
        controls = dict(generated=[530000], corners=[540000], large_open=[550000],
                        medium_wide=[FIRST['medium_wide'] + offset for offset in WIDE_STALLS])
        for suite, healthy in controls.items():
            missing = {r['seed'] for r in records(PREVIOUS / suite / 'episodes.jsonl') if r['no_waypoint_actions']}
            seeds[suite] = sorted(missing.union(healthy))
    parent = json.loads((GUARDED / 'campaign.json').read_text())
    generated_parent = json.loads((GENERATED.parent / 'campaign.json').read_text())
    sources = set(parent['source_sha256']) | set(generated_parent['source_sha256'])
    sources.update('Assets/PCGDungeon/Scripts/QA/' + file + '.cs' for file in
                   ['QaNavigator4', 'QaWaypointMapSearch', 'QaWaypointClearance'])
    sources.update(['Training/evaluate_navigator4.py', 'Assets/Editor/QaNavigator4Verification.cs'])
    hashes = {path: checkpoint_hash(GAME / path) for path in sorted(sources)}
    for path in hashes:
        target = archive / 'source' / path
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(GAME / path, target)
    campaign = dict(status='running', mode=mode, seeds=seeds, navigator='Navigator 4', checkpoint='QA-50',
                    qa_id='QA-81', navigator4_parent=PREVIOUS.name,
                    checkpoint_sha256=SHA256, model_steps=counters[0], optimizer_epochs=counters[1],
                    new_training_episodes=0, source_sha256=hashes, runtime=str(directory),
                    baseline=dict(fixtures=GUARDED.name, generated=GENERATED.parent.name))
    save(archive / 'campaign.json', campaign)
    print(archive, flush=True)
    try:
        direct = verify(directory, archive, 'direct', 'QaNavigator4Verification.Run')
        if mode == 'full':
            campaign['previous_navigator_checks'] = [
                verify(directory, archive, 'navigator3-check', 'QaNavigator3Verification.Run'),
                verify(directory, archive, 'legacy-check', 'QaNavigationVerification.Run')]
        comparisons = {}
        for suite, group in seeds.items():
            generated = suite == 'generated'
            baseline = GENERATED if generated else GUARDED / suite
            old = {r['seed']: r for r in records(baseline / 'episodes.jsonl')}
            layouts = {r['seed']: r for r in records(baseline / 'layouts.jsonl')}
            if generated:
                rows = generated_phase(directory, suite, group, model=model, observed=True, navigator4=True)
                retain_phase(directory, archive, suite)
                summarize = generated_summary
            elif suite == 'corners':
                rows = corners_phase(directory, archive, suite, group, model, navigator4=True)
                summarize = corners_summary
            else:
                rows, _ = rooms_phase(directory, archive, suite, suite, group, model, navigator4=True)
                summarize = rooms_summary
            assert [r['seed'] for r in rows] == group
            new_layouts = records(directory / suite / 'layouts.jsonl')
            assert [r['seed'] for r in new_layouts] == group
            for layout in new_layouts:
                previous = layouts[layout['seed']]
                if generated:
                    assert geometry_key(layout) == geometry_key(previous), layout['seed']
                    for field in ['seed', 'orientation', 'spawn', 'exit', 'rooms', 'room_centers', 'initial_exit_visible']:
                        assert layout[field] == previous[field], (layout['seed'], field)
                else:
                    assert matched_layout(layout, previous), layout['seed']
            prior = [old[seed] for seed in group]
            before = guidance(baseline / 'actions.jsonl.gz', generated, set(group))
            after = guidance(archive / suite / 'actions.jsonl.gz', generated, set(group), current=True)
            for audit, episodes in [(before, prior), (after, rows)]:
                assert audit['missing'] == sum(r['no_waypoint_actions'] for r in episodes)
                assert audit['actions'] == sum(r['steps'] for r in episodes)
            comparisons[suite] = dict(before=summarize(prior), after=summarize(rows),
                guidance_before=before, guidance_after=after,
                gained=[r['seed'] for r in rows if r['completed'] and not old[r['seed']]['completed']],
                lost=[r['seed'] for r in rows if not r['completed'] and old[r['seed']]['completed']])
            save(archive / 'comparisons.json', comparisons)
        assert all(torch.equal(value, model.policy.state_dict()[key]) for key, value in weights.items())
        assert (model.num_timesteps, model._n_updates) == counters and checkpoint_hash(CHECKPOINT) == SHA256
        assert all(checkpoint_hash(GAME / path) == digest for path, digest in hashes.items())
        campaign.update(status='complete', weights_and_counters_verified=True, layouts_matched=True,
                        scored_episodes=sum(map(len, seeds.values())), direct=direct)
    except BaseException as error:
        campaign.update(status='failed', error=repr(error))
        raise
    finally:
        for path, data in settings.items():
            if path.read_bytes() != data:
                path.write_bytes(data)
        campaign['settings_restored'] = all(p.read_bytes() == data for p, data in settings.items())
        save(archive / 'campaign.json', campaign)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode', choices=['pilot', 'stalls', 'handoffs', 'full'], default='pilot')
    run(parser.parse_args().mode)
