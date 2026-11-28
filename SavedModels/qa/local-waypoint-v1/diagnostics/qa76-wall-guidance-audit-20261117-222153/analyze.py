"""Audit existing QA-76 traces by wall distance and events; no Unity run or model changes."""
from collections import Counter, defaultdict
import gzip
import hashlib
import json
import math
from pathlib import Path
import statistics

OUTPUT=Path(__file__).resolve().parent
SOURCE=OUTPUT.parent/'qa76-navigator3-room-scale-20261117-202235'
BOUNDS=[0.5,1,2,5,float('inf')]
LABELS=['<0.5','0.5-1','1-2','2-5','>=5']


def rows(path):
    opener=gzip.open if path.suffix=='.gz' else open
    with opener(path,'rt',encoding='utf-8') as stream:
        return [json.loads(line) for line in stream]


def percentile(values,percent):
    ordered=sorted(values); index=(len(ordered)-1)*percent/100
    lower=int(index); upper=math.ceil(index)
    return ordered[lower]+(ordered[upper]-ordered[lower])*(index-lower)


def dimensions(suite):
    if suite=='large_open':
        return [(-50,0,.2,100.2),(50,0,.2,100.2),(0,-50,100.2,.2),(0,50,100.2,.2)]
    walls=[]
    for side in [-1,1]:
        walls.extend([(side*30,0,.2,24.2),(side*18,-12,24.2,.2),(side*18,12,24.2,.2),
            (side*6,-7.5,.2,9.2),(side*6,7.5,.2,9.2)])
    return walls+[(0,-3,12.2,.2),(0,3,12.2,.2)]


def coordinates(position,orientation):
    x,z=position['x'],position['z']
    return [(x,z),(-z,x),(-x,-z),(z,-x)][orientation]


def wall_distance(x,z,walls):
    return min(math.hypot(max(0,abs(x-cx)-sx/2),max(0,abs(z-cz)-sz/2))
        for cx,cz,sx,sz in walls)


def bucket(distance):
    return LABELS[next(index for index,limit in enumerate(BOUNDS) if distance<limit)]


def summarize_counts(counter):
    total=counter['guided']+counter['unguided']
    return dict(actions=total,unguided=counter['unguided'],guided=counter['guided'],
        unguided_percent=100*counter['unguided']/total if total else None,
        unguided_by_status={key[7:]:value for key,value in counter.items() if key.startswith('status:')})


def add(counter,action):
    if action['has_waypoint']: counter['guided']+=1
    else:
        counter['unguided']+=1
        counter['status:'+action['status']]+=1


def audit(suite):
    directory=SOURCE/(suite+'-evaluation')
    episodes={row['seed']:row for row in rows(directory/'episodes.jsonl')}
    layouts={row['seed']:row for row in rows(directory/'layouts.jsonl')}
    actions=defaultdict(list); events=defaultdict(list)
    for row in rows(directory/'actions.jsonl.gz'): actions[row['seed']].append(row)
    for row in rows(directory/'navigation-events.jsonl.gz'): events[(row['seed'],row['step'])].append(row)
    walls=dimensions(suite)
    bands=defaultdict(Counter); spatial=defaultdict(Counter); zones=defaultdict(Counter)
    room_bands=defaultdict(Counter); near_far=defaultdict(Counter); case_rates={}
    gaps=[]; assignment_distances=[]; arrival_distances=[]; assignment_bands=defaultdict(list)
    for seed,episode in episodes.items():
        case=actions[seed]; assert len(case)==episode['steps']
        counts=defaultdict(Counter); gap=None
        for action in case:
            step=action['step']; x,z=coordinates(action['position'],layouts[seed]['orientation'])
            distance=wall_distance(x,z,walls); action['_wall_distance']=distance
            band=bucket(distance); room=True
            if suite=='large_open':
                zone='open_room'
                geometry='corner' if 49.9-abs(x)<2 and 49.9-abs(z)<2 else 'wall_side' if distance<2 else 'interior'
            else:
                zone='starting_room' if x < -6.1 else 'exit_room' if x > 6.1 else 'connector'
                room=zone!='connector'
                geometry='doorway_vicinity' if min(abs(x-6),abs(x+6))<2 and abs(z)<5 else 'other_room' if room else 'connector_middle'
            action['_zone']=zone; action['_geometry']=geometry
            add(bands[band],action); add(spatial[geometry],action); add(zones[zone],action)
            if room:
                add(room_bands[band],action)
                near='near_wall_<2' if distance<2 else 'away_wall_>=2'
                add(near_far[near],action); add(counts[near],action)
            if not action['has_waypoint']:
                assert action['move_x']==action['move_z']==0
                if gap is None:
                    preceding=events[(seed,step-1)]
                    causes=[row['reason'] for row in preceding]
                    if step==1: cause='initial_planning'
                    elif 'progress_stalled' in causes: cause='progress_stalled'
                    elif 'segment_invalid' in causes: cause='segment_invalid'
                    elif 'exit_discovered' in causes: cause='exit_route_switch'
                    elif 'waypoint_arrived' in causes:
                        arrival=next(row for row in preceding if row['reason']=='waypoint_arrived')
                        cause='recovery_waypoint_arrived' if arrival['status']=='recovering' else 'exploration_waypoint_arrived' if arrival['status']=='exploring' else 'exit_waypoint_arrived'
                    elif 'route_has_no_waypoint' in causes: cause='route_has_no_waypoint'
                    elif 'exploration_blocked' in causes: cause='exploration_blocked'
                    else: cause='no_preceding_event'
                    gap=dict(seed=seed,start=step,end=step,actions=0,wall_distance=distance,wall_band=band,
                        zone=zone,geometry=geometry,trigger=cause,preceding_events=causes,statuses=Counter(),
                        position=action['position'],completed=episode['completed'],first_exit_step=episode['first_exit_step'])
                gap['actions']+=1; gap['end']=step; gap['statuses'][action['status']]+=1
            elif gap is not None:
                gap['terminal']=False; gaps.append(gap); gap=None
            for event in events[(seed,step-1)]:
                if event['reason'] in ['route_assigned','escape_assigned']:
                    leg=math.hypot(event['position']['x']-event['waypoint']['x'],event['position']['z']-event['waypoint']['z'])
                    assignment_distances.append(leg)
                    event_x,event_z=coordinates(event['position'],layouts[seed]['orientation'])
                    assignment_bands[bucket(wall_distance(event_x,event_z,walls))].append(leg)
                elif event['reason']=='waypoint_arrived': arrival_distances.append(distance)
        if gap is not None:
            gap['terminal']=True; gaps.append(gap)
        case_rates[seed]={name:summarize_counts(value) for name,value in counts.items()}
    # Exposure-adjusted comparisons use only room actions, including both wall-adjacent and interior steps.
    paired=[]
    for seed,counts in case_rates.items():
        near=counts.get('near_wall_<2'); far=counts.get('away_wall_>=2')
        if near and far and near['actions']>=20 and far['actions']>=20:
            paired.append(dict(seed=seed,near_percent=near['unguided_percent'],far_percent=far['unguided_percent'],
                difference_points=near['unguided_percent']-far['unguided_percent']))
    triggers={}
    for trigger in sorted({gap['trigger'] for gap in gaps}):
        selected=[gap for gap in gaps if gap['trigger']==trigger]
        lengths=[gap['actions'] for gap in selected]
        triggers[trigger]=dict(gaps=len(selected),actions=sum(lengths),median_actions=statistics.median(lengths),
            p95_actions=percentile(lengths,95),max_actions=max(lengths),terminal_gaps=sum(gap['terminal'] for gap in selected),
            within_2_of_wall_actions=sum(gap['actions'] for gap in selected if gap['wall_distance']<2),
            statuses=dict(sum((gap['statuses'] for gap in selected),Counter())))
    lengths=[gap['actions'] for gap in gaps]
    room_gaps=[gap for gap in gaps if gap['zone']!='connector']
    room_triggers={}
    for trigger in sorted({gap['trigger'] for gap in room_gaps}):
        selected=[gap for gap in room_gaps if gap['trigger']==trigger]
        room_triggers[trigger]=dict(gaps=len(selected),actions=sum(gap['actions'] for gap in selected))
    long=[gap for gap in gaps if gap['actions']>=20]
    long_after_detection=[gap for gap in long if gap['first_exit_step']>=0 and gap['start']>gap['first_exit_step']]
    new_detection=[gap for gap in long_after_detection if gap['start']-gap['first_exit_step']<=5]
    actual=sum(not row['has_waypoint'] for values in actions.values() for row in values)
    assert actual==sum(gap['actions'] for gap in gaps)==sum(row['no_waypoint_actions'] for row in episodes.values())
    result=dict(cases=len(episodes),actions=sum(len(case) for case in actions.values()),unguided_actions=actual,
        wall_distance_bands={label:summarize_counts(bands[label]) for label in LABELS},
        room_only_wall_distance_bands={label:summarize_counts(room_bands[label]) for label in LABELS},
        room_only_near_far={name:summarize_counts(counts) for name,counts in near_far.items()},
        spatial_groups={name:summarize_counts(counts) for name,counts in spatial.items()},
        zones={name:summarize_counts(counts) for name,counts in zones.items()},
        gaps=len(gaps),gap_median_actions=statistics.median(lengths),gap_p95_actions=percentile(lengths,95),
        longest_gap_actions=max(lengths),terminal_gaps=sum(gap['terminal'] for gap in gaps),
        long_gaps_20_or_more=sum(gap['actions']>=20 for gap in gaps),
        long_gap_actions=sum(gap['actions'] for gap in gaps if gap['actions']>=20),
        gap_length_histogram=dict(Counter(lengths)),
        short_gaps_up_to_2_actions=sum(length<=2 for length in lengths),
        short_gap_actions=sum(length for length in lengths if length<=2),
        long_gaps_after_sensor_discovery=len(long_after_detection),
        long_gaps_starting_within_5_actions_of_discovery=len(new_detection),
        long_gap_actions_after_sensor_discovery=sum(gap['actions'] for gap in long_after_detection),
        room_only_triggers=room_triggers,
        triggers=triggers,paired_cases=len(paired),
        paired_near_minus_far_points_mean=statistics.mean(row['difference_points'] for row in paired),
        paired_near_minus_far_points_median=statistics.median(row['difference_points'] for row in paired),
        paired_cases_with_higher_near_rate=sum(row['difference_points']>0 for row in paired),
        paired_rates=paired,assignment_distance_median=statistics.median(assignment_distances),
        assignment_distance_by_wall_band={label:dict(assignments=len(values),median=statistics.median(values),mean=statistics.mean(values)) for label,values in assignment_bands.items()},
        arrival_distance_to_wall_median=statistics.median(arrival_distances),
        common_short_wall_gap=next(gap for gap in gaps if gap['actions']==2 and gap['geometry']=='wall_side' and gap['trigger']=='exploration_waypoint_arrived') if suite=='large_open' else None,
        longest_gaps=sorted(gaps,key=lambda gap:gap['actions'],reverse=True)[:20],
        per_gap=gaps)
    return result


if __name__=='__main__':
    expected=json.loads((SOURCE/'checksums.json').read_text())
    consumed={}
    for suite in ['large_open','medium_wide']:
        for name in ['episodes.jsonl','layouts.jsonl','actions.jsonl.gz','navigation-events.jsonl.gz']:
            relative=suite+'-evaluation/'+name
            digest=hashlib.sha256((SOURCE/relative).read_bytes()).hexdigest()
            assert digest==expected[relative],relative
            consumed[relative]=digest
    for relative in ['source/Assets/Editor/QaCornerNavigationSession.cs','source/Assets/PCGDungeon/Scripts/QA/QaNavigator3.cs']:
        digest=hashlib.sha256((SOURCE/relative).read_bytes()).hexdigest()
        assert digest==expected[relative],relative
        consumed[relative]=digest
    result=dict(scope='Offline reanalysis of the same 200 frozen QA-76 cases; no new episodes or behavior changes',
        distance_definition='horizontal actor-centre distance to nearest physical wall face, using action-start position; actor world radius 0.18 not subtracted',
        bins='lower bounds inclusive; upper bounds exclusive; units are Unity world units',
        room_definition='large_open all actions; medium_wide room centres x<-6.1 or x>6.1 in unrotated fixture, connector excluded from room-only rates',
        trigger_definition='events recorded after previous action, not proof of internal iterator state; category priority documented in this source',
        gap_definition='maximal consecutive actions without HasWaypoint; 0.1 game seconds per action; terminal gaps are right-censored',
        input_sha256=consumed,suites={suite:audit(suite) for suite in ['large_open','medium_wide']})
    for suite,data in result['suites'].items():
        detailed=data.pop('per_gap')
        data['gap_records']=suite+'-gaps.jsonl.gz'
        with gzip.open(OUTPUT/data['gap_records'],'wt',encoding='utf-8') as stream:
            for gap in detailed: stream.write(json.dumps(gap)+'\n')
        print(suite,json.dumps({key:value for key,value in data.items() if key not in ['paired_rates','longest_gaps']},indent=2))
    (OUTPUT/'result.json').write_text(json.dumps(result,indent=2))
