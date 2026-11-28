"""Resume this interrupted QA-79 campaign from complete, action-verified episodes."""
import gzip
import json
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
import shutil
import sys

ARCHIVE = Path(__file__).resolve().parent
GAME = ARCHIVE.parents[4]
sys.path.insert(0, str(GAME / 'Training'))
import evaluate_navigator4 as evaluate
from run_local_movement import save, checkpoint_hash
import torch
from stable_baselines3 import PPO

RUN = GAME / 'Logs' / ARCHIVE.name
TEMP = RUN / 'segment-archives'


def rows(directory, filename):
    path = directory / filename
    if not path.exists():
        path = directory / (filename + '.gz')
    opener = gzip.open if path.suffix == '.gz' else open
    with opener(path, 'rt', encoding='utf-8') as stream:
        for line in stream:
            if line.endswith('\n') or line.rstrip().endswith('}'):
                yield json.loads(line)


def verified_segments(suite):
    prefixes = [RUN / suite] + sorted(RUN.glob(suite + '-continuation-*'))
    valid = {}
    for segment in prefixes:
        if not (segment / 'episodes.jsonl').exists():
            continue
        episodes = {r['seed']: r for r in rows(segment, 'episodes.jsonl')}
        assert len(episodes) == sum(1 for _ in rows(segment, 'episodes.jsonl'))
        assert json.loads((segment / 'session.json').read_text())['navigator4']
        steps = Counter()
        missing = Counter()
        for action in rows(segment, 'actions.jsonl'):
            seed = action['seed']
            if seed not in episodes:
                continue
            steps[seed] += 1
            assert action['step'] == steps[seed]
            missing[seed] += int(not action['has_waypoint'])
        for seed, row in episodes.items():
            if steps[seed] != row['steps']:
                continue
            assert row['no_waypoint_actions'] == missing[seed]
            assert seed not in valid
            valid[seed] = segment
    return valid


def retain_suite(suite, seeds, owners):
    target = ARCHIVE / suite
    target.mkdir(exist_ok=True)
    segments = list(dict.fromkeys(owners[s] for s in seeds))
    for filename in ['episodes.jsonl', 'layouts.jsonl', 'actions.jsonl', 'navigation-events.jsonl']:
        compressed = filename in ('actions.jsonl', 'navigation-events.jsonl')
        path = target / (filename + '.gz' if compressed else filename)
        tmp = path.with_suffix(path.suffix + '.partial')
        opener = gzip.open if compressed else open
        with opener(tmp, 'wt', encoding='utf-8', newline='\n') as out:
            for segment in segments:
                for row in rows(segment, filename):
                    if owners.get(row['seed']) == segment:
                        out.write(json.dumps(row, separators=(',', ':'), allow_nan=False) + '\n')
        tmp.replace(path)
    for seed in seeds:
        for pattern in (f'blocked-{seed}-*.json', f'terminal-map-{seed}.json'):
            for path in owners[seed].glob(pattern):
                with path.open('rb') as inp, gzip.open(target / (path.name + '.gz'), 'wb') as out:
                    shutil.copyfileobj(inp, out)
    save(target / 'segments.json', {s.name: [seed for seed in seeds if owners[seed] == s] for s in segments})
    for segment in segments:
        shutil.copy2(segment / 'session.json', target / (segment.name + '-session.json'))


def compare(suite, seeds):
    generated = suite == 'generated'
    previous = evaluate.GENERATED if generated else evaluate.GUARDED / suite
    current = ARCHIVE / suite
    old = {r['seed']: r for r in rows(previous, 'episodes.jsonl')}
    old_layouts = {r['seed']: r for r in rows(previous, 'layouts.jsonl')}
    layouts = list(rows(current, 'layouts.jsonl'))
    assert [r['seed'] for r in layouts] == seeds
    for layout in layouts:
        prior = old_layouts[layout['seed']]
        if generated:
            assert evaluate.geometry_key(layout) == evaluate.geometry_key(prior)
            for key in ['seed','orientation','spawn','exit','rooms','room_centers','initial_exit_visible']:
                assert layout[key] == prior[key], (layout['seed'],key)
        else:
            assert evaluate.matched_layout(layout, prior), layout['seed']
    before = [old[s] for s in seeds]
    after = list(rows(current, 'episodes.jsonl'))
    assert [r['seed'] for r in after] == seeds
    summarize = evaluate.rooms_summary
    if generated:
        summarize = evaluate.generated_summary
    if suite == 'corners':
        summarize = evaluate.corners_summary
    guidance = []
    for segment, episodes in [(previous, before), (current, after)]:
        g = evaluate.guidance(segment / 'actions.jsonl.gz', generated, set(seeds), current=segment == current)
        assert g['actions'] == sum(r['steps'] for r in episodes)
        assert g['missing'] == sum(r['no_waypoint_actions'] for r in episodes)
        guidance.append(g)
    return dict(before=summarize(before), after=summarize(after), guidance_before=guidance[0], guidance_after=guidance[1],
                gained=[r['seed'] for r in after if r['completed'] and not old[r['seed']]['completed']],
                lost=[r['seed'] for r in after if not r['completed'] and old[r['seed']]['completed']])


def run():
    campaign_path = ARCHIVE / 'campaign.json'
    c = json.loads(campaign_path.read_text())
    assert c['status'] != 'complete'
    assert all(checkpoint_hash(GAME / p) == v == checkpoint_hash(ARCHIVE / 'source' / p) for p,v in c['source_sha256'].items())
    assert checkpoint_hash(evaluate.CHECKPOINT) == c['checkpoint_sha256'] == evaluate.SHA256
    settings = {p:p.read_bytes() for p in (GAME / 'ProjectSettings').iterdir() if p.is_file()}
    saved_settings = RUN / 'recovery-settings'
    if not saved_settings.exists():
        saved_settings.mkdir()
        for path, data in settings.items():
            (saved_settings / path.name).write_bytes(data)
    torch.set_num_threads(1)
    model = PPO.load(evaluate.CHECKPOINT, device='cpu')
    model.policy.set_training_mode(False)
    assert model.observation_contract == 'local-waypoint-v1'
    weights = {k:v.clone() for k,v in model.policy.state_dict().items()}
    counters = model.num_timesteps, model._n_updates
    assert counters == (c['model_steps'], c['optimizer_epochs'])
    c['original_segment_in_memory_postcheck_performed'] = False
    c['interruption'] = 'Tool server restarted after 63 completed generated cases. These episodes and all their actions verified before resuming.'
    c['status'] = 'running'
    stamp = datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    TEMP.mkdir(exist_ok=True)
    comparisons_path = ARCHIVE / 'comparisons.json'
    comparisons = json.loads(comparisons_path.read_text()) if comparisons_path.exists() else {}
    started = {}
    try:
        save(campaign_path,c)
        for suite, seeds in c['seeds'].items():
            owners = verified_segments(suite)
            missing = [s for s in seeds if s not in owners]
            if missing:
                name = suite + '-continuation-' + stamp
                started[suite] = dict(segment=name, from_seed=missing[0], count=len(missing))
                save(ARCHIVE / ('resume-' + stamp + '.json'), started)
                print('Resuming', suite, len(owners), 'verified,', len(missing), 'remaining', flush=True)
                if suite == 'generated':
                    evaluate.generated_phase(RUN,name,missing,model=model,observed=True,navigator4=True)
                elif suite == 'corners':
                    evaluate.corners_phase(RUN,TEMP,name,missing,model,navigator4=True)
                else:
                    evaluate.rooms_phase(RUN,TEMP,name,suite,missing,model,navigator4=True)
                assert counters == (model.num_timesteps,model._n_updates)
                assert all(torch.equal(v,model.policy.state_dict()[k]) for k,v in weights.items())
            owners = verified_segments(suite)
            assert set(owners) == set(seeds), suite
            retain_suite(suite,seeds,owners)
            comparisons[suite] = compare(suite,seeds)
            save(comparisons_path,comparisons)
            print('Verified suite',suite,flush=True)
        assert checkpoint_hash(evaluate.CHECKPOINT) == evaluate.SHA256
        assert all(checkpoint_hash(GAME / p) == v for p,v in c['source_sha256'].items())
        c.update(status='complete',scored_episodes=sum(map(len,c['seeds'].values())),layouts_matched=True,
                 checkpoint_bytes_and_stored_counters_verified=True, resumed_in_memory_weights_and_counters_verified=True,
                 direct=json.loads((ARCHIVE/'direct/verification.json').read_text()),
                 previous_navigator_checks=[json.loads((ARCHIVE / name / 'verification.json').read_text())
                                            for name in ['navigator3-check','legacy-check']])
        c.pop('error', None)
    except BaseException as err:
        c.update(status='failed', error=repr(err))
        raise
    finally:
        for path in saved_settings.iterdir():
            destination=GAME/'ProjectSettings'/path.name
            if destination.read_bytes()!=path.read_bytes(): destination.write_bytes(path.read_bytes())
        c['settings_restored']=all((GAME/'ProjectSettings'/p.name).read_bytes()==p.read_bytes() for p in saved_settings.iterdir())
        save(campaign_path,c)


if __name__ == '__main__':
    run()
