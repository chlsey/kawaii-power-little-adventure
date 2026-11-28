"""Rebuild the waypoint-handoff, wall-proximity, corner-width and regression tables from recorded actions."""
from collections import Counter
import gzip
import importlib.util
import json
import math
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
GUARDED = HERE.parent / 'qa78-navigator3-retreat-full-20261118-002003'
GENERATED = HERE.parent / 'qa74-navigator3-20261117-031929-evaluate/evaluation'
wall_source = HERE.parent / 'qa76-wall-guidance-audit-20261117-222153/analyze.py'
spec = importlib.util.spec_from_file_location('recorded_wall_geometry', wall_source)
wall = importlib.util.module_from_spec(spec)
sys.dont_write_bytecode = True
spec.loader.exec_module(wall)


def read(path):
    opener = gzip.open if path.suffix == '.gz' else open
    with opener(path, 'rt', encoding='utf-8') as stream:
        yield from map(json.loads, stream)


def audit(directory, suite, current):
    episodes = {r['seed']: r for r in read(directory / 'episodes.jsonl')}
    layouts = {r['seed']: r for r in read(directory / 'layouts.jsonl')}
    events = Counter()
    arrivals = set()
    for e in read(directory / 'navigation-events.jsonl.gz'):
        events[e['reason']] += 1
        if e['reason'] == 'waypoint_arrived':
            arrivals.add((e['seed'], e['step']))
    counts = Counter()
    bands = {}
    gaps = []
    active = []
    seeds_with_gaps = set()
    statuses = Counter()
    phases = Counter()
    max_given = 0
    for a in read(directory / 'actions.jsonl.gz'):
        seed, step = a['seed'], a['step']
        guided = a['has_waypoint']
        counts['actions'] += 1
        if (seed, step - 1) in arrivals:
            counts['actions_after_arrival'] += 1
            counts['unguided_after_arrival'] += int(not guided)
        if active and (guided or seed != active[-1][0]):
            gaps.append((len(active), active[0][0], active[0][1], active[-1][1]))
            active = []
        movement = a['action'] if suite == 'generated' else [a['move_x'], a['move_z']]
        if guided:
            dx = a['waypoint']['x'] - a['position']['x']
            dz = a['waypoint']['z'] - a['position']['z']
            d = math.hypot(dx, dz)
            moved = math.hypot(a['after']['x'] - a['position']['x'], a['after']['z'] - a['position']['z'])
            if moved < 0.02:
                counts['guided_low_motion'] += 1
                if movement[0] * dx + movement[1] * dz < 0:
                    counts['guided_low_motion_commanded_away'] += 1
            max_given = max(max_given, d)
            if current:
                assert d <= 10.0011, (seed, step, d)
        else:
            active.append((seed, step))
            counts['unguided'] += 1
            seeds_with_gaps.add(seed)
            statuses[a.get('navigation_status') or a['status']] += 1
            if current:
                phases[a['search_phase']] += 1
            assert all(v == 0 for v in movement)
        if suite in ('medium_wide', 'large_open'):
            x, z = wall.coordinates(a['position'], layouts[seed]['orientation'])
            if suite == 'medium_wide' and abs(x) <= 6.1:
                continue
            band = wall.bucket(wall.wall_distance(x, z, walls[suite]))
            counters = bands.setdefault(band, Counter())
            counters['actions'] += 1
            counters['unguided'] += int(not guided)
    if active:
        gaps.append((len(active), active[0][0], active[0][1], active[-1][1]))
    assert counts['unguided'] == sum(r['no_waypoint_actions'] for r in episodes.values())
    assert counts['actions'] == sum(r['steps'] for r in episodes.values())
    return dict(actions=counts['actions'], missing=counts['unguided'], cases_with_missing=len(seeds_with_gaps),
                guided_low_motion=counts['guided_low_motion'],
                guided_low_motion_commanded_away=counts['guided_low_motion_commanded_away'],
                actions_after_arrival=counts['actions_after_arrival'], unguided_after_arrival=counts['unguided_after_arrival'],
                gap_count=len(gaps), longest_gaps=sorted(gaps, reverse=True)[:5], missing_states=dict(statuses),
                missing_search_phases=dict(phases), wall_bands=bands, events=events, max_guided_distance=max_given)


if __name__ == '__main__':
    walls = {s: wall.dimensions(s) for s in ('medium_wide', 'large_open')}
    result = {}
    for suite in ('large_open', 'medium_wide', 'corners', 'generated'):
        prior = GENERATED if suite == 'generated' else GUARDED / suite
        result[suite] = {'before': audit(prior, suite, False), 'after': audit(HERE / suite, suite, True)}
    for suite in ('corners', 'medium_wide'):
        prior = {r['seed']:r for r in read(GUARDED / suite / 'episodes.jsonl')}
        after = {r['seed']:r for r in read(HERE / suite / 'episodes.jsonl')}
        if suite == 'medium_wide':
            result[suite]['previous_regressions'] = {s: {v: [d[s]['completed'], d[s]['steps'], d[s]['no_waypoint_actions']]
                for v,d in [('before',prior),('after',after)]} for s in (551003,551025,551027,551049)}
        else:
            result[suite]['exits_by_width'] = {w: {v: sum(r['completed'] for r in d.values() if r['width']==w)
                for v,d in [('before',prior),('after',after)]} for w in (.75,1,1.25,1.5,2)}
    (HERE / 'guidance-audit.json').write_text(json.dumps(result, indent=2), encoding='utf-8')
