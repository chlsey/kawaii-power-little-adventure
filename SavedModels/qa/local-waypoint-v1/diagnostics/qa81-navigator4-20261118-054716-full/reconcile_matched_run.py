"""Finish the matched audit from closed episode streams after the final Unity editor timed out on shutdown."""
from collections import Counter
from pathlib import Path
import gzip
import json
import shutil
import sys

HERE = Path(__file__).resolve().parent
GAME = next(p for p in HERE.parents if (p / 'Training/evaluate_navigator4.py').is_file())
sys.path.insert(0, str(GAME / 'Training'))
from stable_baselines3 import PPO
from evaluate_navigator4 import (CHECKPOINT, GENERATED, GUARDED, SHA256, corners_summary, generated_summary,
                                 geometry_key, guidance, matched_layout, rooms_summary)
from run_local_movement import checkpoint_hash, save
from run_waypoint_chain import records


def run():
    failure = HERE / 'shutdown'
    failure.mkdir(exist_ok=True)
    initial = failure / 'original-campaign.json'
    if not initial.is_file():
        shutil.copy2(HERE / 'campaign.json', initial)
    original = json.loads(initial.read_text())
    assert original['status'] == 'failed' and 'TimeoutExpired' in original['error']
    assert original['mode'] == 'full' and original['settings_restored']
    runtime = Path(original['runtime'])
    last = runtime / 'large_open'
    assert not (last / 'unity-failure.txt').exists()
    for name in ('session-finished.txt', 'unity-finished.txt', 'unity.log'):
        shutil.copy2(last / name, failure / name)
    assert (last / 'unity-finished.txt').read_text().strip() == 'Corner evaluation complete'
    shutil.copy2(GAME / 'Logs/qa81-launch/full-error.log', failure / 'evaluator-traceback.txt')
    raw_checked = []
    for raw in list(last.glob('*.jsonl')) + list(last.glob('terminal-map-*.json')):
        target = HERE / 'large_open' / raw.name
        if target.is_file():
            assert raw.read_bytes() == target.read_bytes()
        else:
            with gzip.open(str(target) + '.gz', 'rb') as compressed:
                assert compressed.read() == raw.read_bytes(), raw.name
        raw_checked.append(raw.name)
    assert all((GAME / 'ProjectSettings' / p.name).read_bytes() == p.read_bytes()
               for p in (runtime / 'original-settings').iterdir())
    assert all(checkpoint_hash(GAME / name) == checkpoint_hash(HERE / 'source' / name) == digest
               for name, digest in original['source_sha256'].items())
    assert checkpoint_hash(CHECKPOINT) == SHA256 == original['checkpoint_sha256']
    stored = PPO.load(CHECKPOINT, device='cpu')
    assert (stored.num_timesteps, stored._n_updates) == (original['model_steps'], original['optimizer_epochs'])
    existing = json.loads((HERE / 'comparisons.json').read_text())
    rebuilt = {}
    for suite, seeds in original['seeds'].items():
        generated = suite == 'generated'
        baseline = GENERATED if generated else GUARDED / suite
        old = {r['seed']: r for r in records(baseline / 'episodes.jsonl')}
        prior = [old[s] for s in seeds]
        rows = records(HERE / suite / 'episodes.jsonl')
        layouts = records(HERE / suite / 'layouts.jsonl')
        expected = {r['seed']: r for r in records(baseline / 'layouts.jsonl')}
        assert seeds == [r['seed'] for r in rows] == [r['seed'] for r in layouts]
        assert len(set(seeds)) == len(seeds) == 100
        assert not any(r['initial_exit_visible'] for r in layouts)
        for layout in layouts:
            before = expected[layout['seed']]
            if generated:
                assert geometry_key(layout) == geometry_key(before)
                assert all(layout[key] == before[key] for key in
                           ('seed', 'orientation', 'spawn', 'exit', 'rooms', 'room_centers', 'initial_exit_visible'))
            else:
                assert matched_layout(layout, before)
        summarize = generated_summary if generated else corners_summary if suite == 'corners' else rooms_summary
        before = guidance(baseline / 'actions.jsonl.gz', generated, set(seeds))
        after = guidance(HERE / suite / 'actions.jsonl.gz', generated, set(seeds), current=True)
        for data, runs in ((before, prior), (after, rows)):
            assert data['actions'] == sum(r['steps'] for r in runs)
            assert data['missing'] == sum(r['no_waypoint_actions'] for r in runs)
        rebuilt[suite] = dict(before=summarize(prior), after=summarize(rows),
            guidance_before=before, guidance_after=after,
            gained=[r['seed'] for r in rows if r['completed'] and not old[r['seed']]['completed']],
            lost=[r['seed'] for r in rows if not r['completed'] and old[r['seed']]['completed']])
        if suite in existing:
            assert rebuilt[suite] == existing[suite], suite
        if suite == 'large_open':
            yes, no = Counter(), Counter()
            with gzip.open(HERE / suite / 'actions.jsonl.gz', 'rt') as stream:
                for line in stream:
                    a = json.loads(line)
                    (yes if a['has_waypoint'] else no)[a['status']] += 1
            assert sum(yes.values()) + sum(no.values()) == after['actions']
            result = dict(rebuilt[suite]['after'], unguided_status=dict(no), guided_status=dict(yes))
            save(HERE / suite / 'result.json', result)
    save(HERE / 'comparisons.json', rebuilt)
    direct = json.loads((HERE / 'direct/verification.json').read_text())
    checks = original['previous_navigator_checks']
    assert all(r['status'] == 'passed' for r in [direct, *checks])
    assert sum(r['assertions'] for r in [direct, *checks]) == 93
    status = dict(original)
    status.pop('error')
    status.update(status='complete', scored_episodes=sum(len(s) for s in original['seeds'].values()),
        layouts_matched=True, direct=direct, settings_restored=True, completion_from_verified_records=True,
        checkpoint_bytes_and_stored_counters_verified=True, source_hashes_verified=True,
        weights_and_counters_verified=False,
        original_process_final_tensor_comparison='Not reached after the editor shutdown timeout.',
        shutdown_evidence='shutdown/original-campaign.json', raw_final_phase_files_compared=len(raw_checked))
    save(HERE / 'campaign.json', status)
    print('Reconciled all 400 scored cases, 93 direct assertions and', len(raw_checked), 'final-phase streams.')


if __name__ == '__main__':
    run()
