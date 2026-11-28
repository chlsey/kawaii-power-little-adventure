"""Time the two candidate-reporting passes on the same completed 400-episode archive."""
from pathlib import Path
import json
import math
import platform
import statistics
import sys
import time

HERE = Path(__file__).resolve().parent
GAME = next(p for p in HERE.parents if (p / 'Training/evaluate_navigator4_fresh.py').is_file())
sys.path.insert(0, str(GAME / 'Training'))

from evaluate_navigator4 import corners_summary, generated_summary, guidance, rooms_summary
from evaluate_navigator4_fresh import audit
from run_waypoint_chain import records

SOURCE = HERE.parent / 'qa81-navigator4-20261118-054716-full'
SUITES = ('generated', 'corners', 'medium_wide', 'large_open')
SUMMARY = {'generated': generated_summary, 'corners': corners_summary,
           'medium_wide': rooms_summary, 'large_open': rooms_summary}


def prior(directory, suite, seeds):
    rows = records(directory / 'episodes.jsonl')
    layouts = records(directory / 'layouts.jsonl')
    assert seeds == [r['seed'] for r in rows] == [r['seed'] for r in layouts]
    summary = SUMMARY[suite](rows)
    actions = guidance(directory / 'actions.jsonl.gz', suite == 'generated', set(seeds), current=True)
    assert actions['actions'] == sum(r['steps'] for r in rows)
    assert actions['missing'] == sum(r['no_waypoint_actions'] for r in rows)
    return (len(rows), summary.get('exits', summary.get('exits_reached')),
            sum(r['exit_discovered'] for r in rows), actions['actions'], actions['missing'])


def current(directory, suite, seeds):
    row = audit(directory, suite, seeds)
    return tuple(row[k] for k in ('cases', 'exits', 'discoveries', 'actions', 'missing_waypoint_actions'))


def readings(pairs):
    old = [r['prior'] for r in pairs]
    new = [r['current'] for r in pairs]
    delta = [b-a for a,b in zip(old,new)]
    return dict(prior_median_seconds=statistics.median(old), current_median_seconds=statistics.median(new),
                paired_median_extra_seconds=statistics.median(delta),
                paired_median_percent=statistics.median(100*(b/a-1) for a,b in zip(old,new)),
                current_slower_rounds=sum(v>0 for v in delta), total_rounds=len(delta))


# identical recorded actions -> warm both readers -> alternate their order -> compare time and identical output
def run():
    campaign = json.loads((SOURCE / 'campaign.json').read_text())
    readers = {'prior': prior, 'current': current}
    seed_groups = campaign['seeds']
    expected = {}
    for suite in SUITES:
        args = SOURCE / suite, suite, seed_groups[suite]
        expected[suite] = prior(*args)
        assert current(*args) == expected[suite]
    rounds = []
    for i in range(10):
        by_suite = {}
        for j in range(len(SUITES)):
            suite = SUITES[(j+i) % len(SUITES)]
            args = SOURCE / suite, suite, seed_groups[suite]
            times = {}
            order = ('prior','current') if (i+SUITES.index(suite)) % 2 == 0 else ('current','prior')
            for name in order:
                start = time.perf_counter()
                result = readers[name](*args)
                times[name] = time.perf_counter()-start
                assert result == expected[suite]
            by_suite[suite] = times
        rounds.append(by_suite)
    combined = [{k:sum(r[s][k] for s in SUITES) for k in readers} for r in rounds]

    # Compare planners at the layout level on the archived same-build head-to-head.
    fresh_dir = SOURCE / 'fresh-generated'
    old = records(fresh_dir / 'guarded-navigator3/episodes.jsonl')
    new = records(fresh_dir / 'navigator4/episodes.jsonl')
    assert [r['seed'] for r in old] == [r['seed'] for r in new]
    old_ms = [statistics.mean(r['planning_samples']) for r in old]
    new_ms = [statistics.mean(r['planning_samples']) for r in new]
    faster = sum(a>b for a,b in zip(old_ms,new_ms))
    slower = sum(a<b for a,b in zip(old_ms,new_ms))
    n = faster+slower
    p = min(1,2*sum(math.comb(n,k) for k in range(min(faster,slower)+1))/2**n) if n else 1
    head = json.loads((fresh_dir/'result.json').read_text())
    report = dict(status='complete', input_archive=SOURCE.name, cases=sum(v[0] for v in expected.values()),
        actions=sum(v[3] for v in expected.values()), python=platform.python_version(), paired_rounds=10,
        workload='Candidate-side action, episode and layout reporting. Excludes Unity execution, model inference, prior-baseline rescoring and historical cross-layout matching.',
        current_work='Adds fixture shape, hidden exit, per-episode missing-guidance and per-action waypoint-range checks.',
        warmup='One complete pass per implementation. Alternating method order and rotating suite order.',
        summary=readings(combined), suite_summary={s:readings([r[s] for r in rounds]) for s in SUITES}, rounds=rounds,
        planner_head_to_head=dict(cases=len(old), navigator4_faster_mean_per_update=faster,
            navigator4_slower_mean_per_update=slower, ties=len(old)-n, paired_two_sided_sign_test_p=p,
            navigator3_mean_ms=head['guarded-navigator3']['summary']['planning_mean_ms'],
            navigator4_mean_ms=head['navigator4']['summary']['planning_mean_ms'],
            navigator3_p95_ms=head['guarded-navigator3']['summary']['planning_p95_ms'],
            navigator4_p95_ms=head['navigator4']['summary']['planning_p95_ms']))
    (HERE/'reporting-performance.json').write_text(json.dumps(report,indent=2)+'\n', encoding='utf-8')
    print(json.dumps(dict(aggregation=report['summary'], planner=report['planner_head_to_head'])),flush=True)


if __name__ == '__main__':
    run()
