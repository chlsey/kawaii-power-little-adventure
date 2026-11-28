"""Read completed room-scale records; never drive or alter the evaluation."""
from collections import Counter, defaultdict
import json
import math
from pathlib import Path
import statistics
import sys


def read_rows(path):
    with path.open() as stream:
        return [json.loads(line) for line in stream]


def analyze(directory):
    episodes=read_rows(directory/'episodes.jsonl')
    layouts={row['seed']:row for row in read_rows(directory/'layouts.jsonl')}
    by_seed={row['seed']:row for row in episodes}
    actions=defaultdict(list)
    for line in (directory/'actions.jsonl').open():
        try: row=json.loads(line)
        except json.JSONDecodeError: continue
        if row['seed'] in by_seed: actions[row['seed']].append(row)
    events=defaultdict(list)
    for line in (directory/'navigation-events.jsonl').open():
        try: row=json.loads(line)
        except json.JSONDecodeError: continue
        if row['seed'] in by_seed: events[row['seed']].append(row)
    cases=[]; unguided=Counter(); reason_counts=Counter(); spans=[]; distances=[]; boundary_actions=0
    for seed,episode in by_seed.items():
        rows=actions[seed]
        assert len(rows)==episode['steps']
        reason_counts.update(row['reason'] for row in events[seed])
        for row in events[seed]:
            if row['reason'] in ['route_assigned','escape_assigned']:
                distances.append(math.hypot(row['position']['x']-row['waypoint']['x'],
                    row['position']['z']-row['waypoint']['z']))
        unguided.update(row['status'] for row in rows if not row['has_waypoint'])
        instructions=Counter(row['waypoint_version'] for row in rows if row['has_waypoint'])
        spans.extend(instructions.values())
        tail=0
        for row in reversed(rows):
            if row['has_waypoint'] or row['status']!='blocked': break
            tail+=1
        layout=layouts[seed]
        distance=math.hypot(layout['exit']['x']-layout['spawn']['x'],layout['exit']['z']-layout['spawn']['z'])
        case=dict(seed=seed,completed=episode['completed'],exit_discovered=episode['exit_discovered'],
            steps=episode['steps'],final_status=episode['final_status'],blocked_tail_actions=tail,
            first_exit_step=episode['first_exit_step'],
            path_length=episode['path_length'],spawn_exit_distance=distance,
            path_over_direct_distance=episode['path_length']/distance,
            final_exit_distance=episode['final_exit_distance'],assignments=episode['assignments'])
        if episode['exit_discovered'] and not episode['completed']:
            case['post_discovery_status']=dict(Counter(row['status'] for row in rows if row['step']>episode['first_exit_step']))
            case['post_discovery_events']=dict(Counter(row['reason'] for row in events[seed] if row['step']>=episode['first_exit_step']))
        if episode['family']=='medium_wide':
            angle=layout['orientation']*math.pi/2
            furthest=max(math.cos(angle)*row['after']['x']-math.sin(angle)*row['after']['z'] for row in rows)
            last=rows[-1]['after']; final_x=math.cos(angle)*last['x']-math.sin(angle)*last['z']
            case.update(entered_corridor=furthest>=-6.1,entered_exit_room=furthest>6.1,
                final_zone='starting_room' if final_x < -6.1 else 'corridor' if final_x <= 6.1 else 'exit_room')
        else:
            count=sum(max(abs(row['after']['x']),abs(row['after']['z']))>=48 for row in rows)
            boundary_actions+=count
            case['outer_boundary_actions']=count
        terminal=directory/('terminal-map-'+str(seed)+'.json')
        if terminal.exists():
            data=json.loads(terminal.read_text())
            known={(cell['x'],cell['z']):cell for cell in data['cells']}
            raw=sum(not cell['wall'] and any((x+dx,z+dz) not in known
                for dx in [-1,0,1] for dz in [-1,0,1]) for (x,z),cell in known.items())
            case.update(observed_cells=len(known),raw_frontier_cells=raw,deferred_regions=len(data['excluded']))
        cases.append(case)
    failures=[row for row in cases if not row['completed']]
    successes=[row for row in cases if row['completed']]
    result=dict(cases=len(cases),events=dict(reason_counts),unguided_status=dict(unguided),
        assigned_instruction_guided_actions_median=statistics.median(spans),
        assigned_waypoint_distance_mean=statistics.mean(distances),
        assigned_waypoint_distance_median=statistics.median(distances),
        assignment_observation='guided actions per waypoint version; active terminal instructions included',
        failures_by_final_status=dict(Counter(row['final_status'] for row in failures)),
        failures_with_blocked_tail=sum(row['blocked_tail_actions']>0 for row in failures),
        failed_before_discovery=sum(not row['exit_discovered'] for row in failures),
        failed_after_discovery=sum(row['exit_discovered'] for row in failures),
        successful_path_over_direct_distance_mean=statistics.mean(row['path_over_direct_distance'] for row in successes) if successes else None,
        failed_path_length_mean=statistics.mean(row['path_length'] for row in failures) if failures else None,
        planning_max_ms=max(value for row in episodes for value in row['planning_samples']),
        by_orientation={str(orientation*90):dict(cases=sum(row['orientation']==orientation for row in episodes),
            exits=sum(row['orientation']==orientation and row['completed'] for row in episodes)) for orientation in range(4)},
        per_case=cases)
    if cases[0].get('final_zone'):
        result.update(entered_corridor=sum(row['entered_corridor'] for row in cases),
            entered_exit_room=sum(row['entered_exit_room'] for row in cases),
            failure_final_zone=dict(Counter(row['final_zone'] for row in failures)))
    else:
        result['actions_within_2_units_of_outer_wall_centerline_percent']=100*boundary_actions/sum(row['steps'] for row in episodes)
        result['failed_actions_near_outer_wall_percent']=100*sum(row['outer_boundary_actions'] for row in failures)/max(1,sum(row['steps'] for row in failures))
        result['successful_actions_near_outer_wall_percent']=100*sum(row['outer_boundary_actions'] for row in successes)/max(1,sum(row['steps'] for row in successes))
    return result


if __name__=='__main__':
    path=Path(sys.argv[1]); result=analyze(path)
    (path/'navigation-audit.json').write_text(json.dumps(result,indent=2))
    print(json.dumps({key:value for key,value in result.items() if key!='per_case'},indent=2))
