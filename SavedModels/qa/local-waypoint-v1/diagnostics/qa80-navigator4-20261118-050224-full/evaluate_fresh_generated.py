"""Replay both frozen navigators on the independently reserved generated two-room seeds."""
import json
import sys
from pathlib import Path

ARCHIVE = Path(__file__).resolve().parent
GAME = next(root for root in ARCHIVE.parents if (root / 'Training/evaluate_navigator4.py').is_file())
sys.path.insert(0, str(GAME / 'Training'))

import torch
from stable_baselines3 import PPO
from evaluate_navigator4 import CHECKPOINT, SHA256, generated_phase, generated_summary, geometry_key, guidance
from evaluate_navigation_clearance import retain_phase
from run_local_movement import checkpoint_hash, save
from run_waypoint_chain import records


def run():
    parent = json.loads((ARCHIVE / 'campaign.json').read_text())
    assert parent['status'] == 'complete'
    archive = ARCHIVE / 'fresh-generated'
    plan = json.loads((archive / 'plan.json').read_text())
    seeds = list(range(plan['first_seed'], plan['last_seed'] + 1))
    assert not set(seeds).intersection(parent['seeds']['generated'])
    runtime = GAME / 'Logs' / ARCHIVE.name / 'fresh-generated'
    runtime.mkdir()
    settings = {p: p.read_bytes() for p in (GAME / 'ProjectSettings').iterdir() if p.is_file()}
    backup = runtime / 'original-settings'
    backup.mkdir()
    for p, contents in settings.items():
        (backup / p.name).write_bytes(contents)
    assert checkpoint_hash(CHECKPOINT) == SHA256
    torch.set_num_threads(1)
    model = PPO.load(CHECKPOINT, device='cpu')
    model.policy.set_training_mode(False)
    counters = model.num_timesteps, model._n_updates
    weights = {k: v.clone() for k, v in model.policy.state_dict().items()}
    assert model.observation_contract == 'local-waypoint-v1'
    assert all(checkpoint_hash(GAME / p) == digest for p, digest in parent['source_sha256'].items())
    result = dict(status='running', parent=ARCHIVE.name, seeds=seeds, checkpoint_sha256=SHA256,
                  model_steps=counters[0], optimizer_epochs=counters[1],
                  evaluator_sha256=checkpoint_hash(Path(__file__)), new_training_episodes=0)
    save(archive / 'result.json', result)
    try:
        outcomes = {}
        layouts = {}
        for name in ('guarded-navigator3', 'navigator4'):
            current = name == 'navigator4'
            rows = generated_phase(runtime, name, seeds, model=model, observed=True,
                                   navigator3=not current, navigator4=current)
            retain_phase(runtime, archive, name)
            outcomes[name] = {r['seed']: r['completed'] for r in rows}
            layouts[name] = records(archive / name / 'layouts.jsonl')
            audit = guidance(archive / name / 'actions.jsonl.gz', True, set(seeds), current=current)
            summary = generated_summary(rows)
            assert audit['actions'] == summary['actions'] and audit['missing'] == summary['no_waypoint_actions']
            result[name] = dict(summary=summary, guidance=audit)
            save(archive / 'result.json', result)
        for a, b in zip(layouts['guarded-navigator3'], layouts['navigator4'], strict=True):
            assert geometry_key(a) == geometry_key(b)
            for field in ('seed', 'orientation', 'spawn', 'exit', 'rooms', 'room_centers', 'initial_exit_visible'):
                assert a[field] == b[field], (a['seed'], field)
        before, after = outcomes['guarded-navigator3'], outcomes['navigator4']
        historical = ARCHIVE.parent / parent['baseline']['generated'] / 'evaluation/layouts.jsonl'
        historical_shapes = {geometry_key(layout) for layout in records(historical)}
        fresh_shapes = [geometry_key(layout) for layout in layouts['navigator4']]
        assert checkpoint_hash(CHECKPOINT) == SHA256 and counters == (model.num_timesteps, model._n_updates)
        assert all(torch.equal(value, model.policy.state_dict()[key]) for key, value in weights.items())
        assert all(checkpoint_hash(GAME / p) == digest for p, digest in parent['source_sha256'].items())
        result.update(status='complete', scored_layouts=len(seeds), scored_episodes=2 * len(seeds),
                      distinct_canonical_layouts=len(set(fresh_shapes)),
                      layouts_absent_from_historical_100=sum(shape not in historical_shapes for shape in fresh_shapes),
                      gained=[s for s in seeds if after[s] and not before[s]],
                      lost=[s for s in seeds if before[s] and not after[s]],
                      layouts_matched=True, weights_and_counters_verified=True, sources_verified=True)
    except BaseException as error:
        result.update(status='failed', error=repr(error))
        raise
    finally:
        for p, contents in settings.items():
            if p.read_bytes() != contents:
                p.write_bytes(contents)
        result['settings_restored'] = all(p.read_bytes() == contents for p, contents in settings.items())
        save(archive / 'result.json', result)


if __name__ == '__main__':
    run()
