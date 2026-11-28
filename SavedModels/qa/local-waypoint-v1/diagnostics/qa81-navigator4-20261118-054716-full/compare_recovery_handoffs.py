"""Compare the recovery-handoff revision against its frozen Navigator 4 parent at action level."""
import gzip
import hashlib
import json
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent


def records(path):
    opener = gzip.open if path.suffix == '.gz' else open
    with opener(path, 'rt', encoding='utf-8') as stream:
        yield from map(json.loads, stream)


def inspect(directory):
    episodes = {r['seed']: r for r in records(directory / 'episodes.jsonl')}
    arrivals = set()
    adjusted = Counter()
    for event in records(directory / 'navigation-events.jsonl.gz'):
        seed, step = event['seed'], event['step']
        if event['reason'] == 'waypoint_arrived' and event.get('status') == 'recovering':
            arrivals.add((seed, step))
        if event['reason'] == 'frontier_search_reanchored':
            adjusted[seed] += 1
    signatures = {seed: hashlib.sha256() for seed in episodes}
    pending = Counter()
    for a in records(directory / 'actions.jsonl.gz'):
        seed, step = a['seed'], a['step']
        if (seed, step) in arrivals and a['search_phase'] == 'frontier_route':
            pending[seed] += 1
        movement = a['action'] if 'action' in a else [a['move_x'], a['move_z']]
        frame = [step, movement, a['has_waypoint'], a['waypoint_version'], a['waypoint'],
                 a['position'], a['after'], a.get('navigation_status') or a.get('status'),
                 a['search_phase'], a['expansions'], a['queries'], a['candidate_cursor']]
        encoded = json.dumps(frame, sort_keys=True, separators=(',', ':')).encode()
        signatures[seed].update(encoded + b'\n')
    return episodes, pending, adjusted, {seed: h.hexdigest() for seed, h in signatures.items()}


def summarize(rows):
    return dict(cases=len(rows), exits=sum(r['completed'] for r in rows),
                actions=sum(r['steps'] for r in rows), unguided=sum(r['no_waypoint_actions'] for r in rows),
                assignments=sum(r['assignments'] for r in rows),
                interruptions=sum(r['interrupted_waypoints'] if 'interrupted_waypoints' in r
                                  else r['interrupted'] for r in rows))


def main():
    campaign = json.loads((HERE / 'campaign.json').read_text())
    assert campaign['status'] == 'complete'
    parent = HERE.parent / campaign['navigator4_parent']
    report = {}
    for suite in campaign['seeds']:
        old, pending, _, old_hashes = inspect(parent / suite)
        new, _, adjusted, new_hashes = inspect(HERE / suite)
        assert old.keys() == new.keys()
        touched = set(pending) | set(adjusted)
        changed = sorted(seed for seed in old if new_hashes[seed] != old_hashes[seed])
        report[suite] = dict(parent=parent.name, before=summarize(list(old.values())), after=summarize(list(new.values())),
            prior_recovery_arrivals_with_frontier_search=dict(pending), actual_search_restarts=dict(adjusted),
            same_action_and_pose_sequences=len(old)-len(changed), changed_sequences=changed,
            changed_outside_affected_group=sorted(set(changed)-touched),
            affected_before=summarize([old[s] for s in touched]), affected_after=summarize([new[s] for s in touched]),
            gained=[s for s in new if new[s]['completed'] and not old[s]['completed']],
            lost=[s for s in new if old[s]['completed'] and not new[s]['completed']])
    (HERE / 'handoff-comparison.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()
