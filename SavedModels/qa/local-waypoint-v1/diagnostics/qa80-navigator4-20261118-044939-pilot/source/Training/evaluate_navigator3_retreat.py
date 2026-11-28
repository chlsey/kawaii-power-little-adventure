"""Matched frozen QA-50 pilot for Navigator 3's no-waypoint retreat."""
from collections import Counter
from datetime import datetime, timezone
import difflib
import json
import math
import shutil
import subprocess
import time

import torch
from stable_baselines3 import PPO
from run_local_movement import GAME, save, checkpoint_hash
from run_waypoint_chain import records
from test_waypoint_reach import UNITY
from evaluate_navigator3_room_scale import phase as room_phase, summary as room_summary
from evaluate_navigator3_corners import phase as corner_phase, summary as corner_summary

BASE=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics/qa76-navigator3-room-scale-20261117-202235'
CORNERS=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics/qa75-navigator3-corners-20261117-081545-evaluate'
PAIR=GAME/'SavedModels/qa/local-waypoint-v1/pairings/navigator-3'
CHECKPOINT=PAIR/'final_model.zip'
NAVIGATOR='Assets/PCGDungeon/Scripts/QA/QaNavigator3.cs'
SEEDS={'large_open':[550001,550005,550007,550026,550066,550072],
    'medium_wide':[551000,551002,551009,551029],
    'corners':[540000,540025,540050,540075]}


def verify(directory,destination,name,method):
    output=directory/name; output.mkdir()
    process=subprocess.Popen([str(UNITY),'-batchmode','-nographics','-projectPath',str(GAME),
        '-executeMethod',method,'-trainingRunDirectory',str(output),'-logFile',str(output/'unity.log')],
        cwd=GAME,creationflags=subprocess.CREATE_NO_WINDOW)
    save(output/'process.json',dict(unity_pid=process.pid))
    try:
        process.wait(timeout=300)
        assert process.returncode==0, f'Direct verification failed: {output}'
        result=json.loads((output/'verification.json').read_text()); assert result['status']=='passed'
        print(json.dumps(dict(phase=name,**result)),flush=True)
        return result
    finally:
        if process.poll() is None: process.terminate(); process.wait(timeout=30)
        target=destination/name; target.mkdir()
        for path in output.glob('*.json'): shutil.copy2(path,target/path.name)
        if (output/'verification-failure.txt').exists():
            shutil.copy2(output/'verification-failure.txt',target/'verification-failure.txt')


def recovery_audit(output):
    actions=records(output/'actions.jsonl'); events=records(output/'navigation-events.jsonl')
    by_seed={}
    for action in actions: by_seed.setdefault(action['seed'],{})[action['step']]=action
    longest=0; recoveries=[]
    for seed,steps in by_seed.items():
        gap=0
        for action in steps.values():
            if action['has_waypoint']: gap=0
            else: gap+=1; longest=max(longest,gap)
    for event in events:
        if event['reason']!='no_waypoint_recovery': continue
        seed=event['seed']; step=event['step']; steps=by_seed[seed]
        assert step>=10 and all(not steps[s]['has_waypoint'] for s in range(step-9,step+1))
        distance=math.hypot(event['waypoint']['x']-event['position']['x'],event['waypoint']['z']-event['position']['z'])
        assert 2-1e-5<=distance<=4+1e-5
        prior=[steps[1]['position']]+[steps[s]['after'] for s in range(1,step)]
        assert any(point['x']==event['waypoint']['x'] and point['z']==event['waypoint']['z'] for point in prior)
        assert steps[step+1]['has_waypoint'] and steps[step+1]['status']=='recovering'
        assert steps[step+1]['waypoint_version']==event['version']
        later=[steps[s] for s in range(step+1,min(step+6,len(steps)+1))]
        moved=any(math.hypot(row['after']['x']-event['position']['x'],row['after']['z']-event['position']['z'])>.05 for row in later)
        arrived=any(row['seed']==seed and row['version']==event['version'] and row['reason']=='waypoint_arrived' for row in events)
        recoveries.append(dict(seed=seed,step=step,distance=distance,moved_within_5_actions=moved,
            arrived=arrived,waypoint=event['waypoint']))
    return dict(no_waypoint_recoveries=len(recoveries),max_unguided_streak_actions=longest,
        recovery_events=dict(Counter(row['reason'] for row in events)),recoveries=recoveries)


# frozen actor + changed Navigator 3 -> existing fixtures and selected matched replays -> verify safe retreat and outcomes
def run():
    torch.set_num_threads(1)
    parent=json.loads((BASE/'campaign.json').read_text())
    assert checkpoint_hash(CHECKPOINT)==parent['checkpoint_sha256']
    for name,digest in parent['source_sha256'].items():
        if name!=NAVIGATOR: assert checkpoint_hash(GAME/name)==digest,name
    model=PPO.load(CHECKPOINT,device='cpu'); model.policy.set_training_mode(False)
    weights={key:value.clone() for key,value in model.policy.state_dict().items()}
    counters=model.num_timesteps,model._n_updates
    stamp=datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    directory=GAME/'Logs/qa77-navigator3-retreat'/stamp
    destination=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa77-navigator3-retreat-'+stamp)
    directory.mkdir(parents=True); destination.mkdir(parents=True)
    sources=list(dict.fromkeys(list(parent['source_sha256'])+['Training/evaluate_navigator3_retreat.py',
        'Training/evaluate_navigator3_corners.py','Assets/Editor/QaNavigationVerification.cs']))
    hashes={name:checkpoint_hash(GAME/name) for name in sources}
    settings={path:path.read_bytes() for path in (GAME/'ProjectSettings').iterdir() if path.is_file()}
    originals=directory/'original-settings'; originals.mkdir()
    for path,data in settings.items(): (originals/path.name).write_bytes(data)
    campaign=dict(qa_id='QA-77',status='running',checkpoint='QA-50',checkpoint_sha256=parent['checkpoint_sha256'],
        model_steps=counters[0],optimizer_epochs=counters[1],lineage_training_episodes=4700,new_training_episodes=0,
        navigator='Navigator 3 + no-waypoint retreat',seeds=SEEDS,source_sha256=hashes,runtime=str(directory),
        recovery='10 completed unguided actions -> one visited retreat 2-4 units away with observed clear capsule segment; preserve pending search and allow another retreat after a normal waypoint is assigned',
        selection='targeted diagnostic pilot, not a representative completion estimate',
        strata='four large-room post-detection waits + two healthy large-room controls; three medium-room failures + one control; four narrowest corner families',
        episode_actions=dict(rooms=1200,corners=600),episode_seconds=dict(rooms=120,corners=60))
    save(destination/'campaign.json',campaign)
    for name in sources:
        target=destination/'source'/name; target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(GAME/name,target)
    original=(BASE/'source'/NAVIGATOR).read_text()
    difference=''.join(difflib.unified_diff(original.splitlines(True),(GAME/NAVIGATOR).read_text().splitlines(True),fromfile='QA-76',tofile='QA-77'))
    (destination/'navigator.patch').write_bytes(difference.encode('utf-8'))
    print(str(destination),flush=True); started=time.monotonic()
    try:
        direct=verify(directory,destination,'navigator3-verification','QaNavigator3Verification.Run')
        legacy=verify(directory,destination,'legacy-verification','QaNavigationVerification.Run')
        comparisons={}
        for suite in ['large_open','medium_wide','corners']:
            seeds=SEEDS[suite]
            baseline_dir=BASE/(suite+'-evaluation')
            if suite=='corners': baseline_dir=CORNERS/'evaluation'
            old={row['seed']:row for row in records(baseline_dir/'episodes.jsonl')}
            layouts={row['seed']:row for row in records(baseline_dir/'layouts.jsonl')}
            if suite=='corners':
                rows=corner_phase(directory,destination,suite,seeds,model)
                after=corner_summary(rows); before=corner_summary([old[seed] for seed in seeds])
            else:
                rows,after=room_phase(directory,destination,suite,suite,seeds,model)
                before=room_summary([old[seed] for seed in seeds])
            for layout in records(directory/suite/'layouts.jsonl'):
                assert all(layout[key]==value for key,value in layouts[layout['seed']].items()),layout['seed']
            audit=recovery_audit(directory/suite)
            save(destination/suite/'recovery-audit.json',audit)
            comparisons[suite]=dict(before=before,after=after,recovery_audit=audit,all_layouts_matched=True,
                gained=[row['seed'] for row in rows if row['completed'] and not old[row['seed']]['completed']],
                lost=[row['seed'] for row in rows if not row['completed'] and old[row['seed']]['completed']])
            save(destination/'partial-results.json',comparisons)
        control_seeds={550001,550005}
        assert not any(row['seed'] in control_seeds for row in comparisons['large_open']['recovery_audit']['recoveries'])
        assert counters==(model.num_timesteps,model._n_updates)
        assert all(torch.equal(value,model.policy.state_dict()[key]) for key,value in weights.items())
        assert checkpoint_hash(CHECKPOINT)==parent['checkpoint_sha256']
        assert all(checkpoint_hash(GAME/name)==digest for name,digest in hashes.items())
        result=dict(status='complete',comparison=comparisons,direct=direct,legacy=legacy,weights_unchanged=True,
            all_sources_unchanged=True,healthy_controls_no_fallback=True,weight_updates=0,wall_seconds=time.monotonic()-started)
        save(destination/'result.json',result); campaign.update(status='complete',weights_unchanged=True)
        print(json.dumps({name:dict(before=row['before']['exits'],after=row['after']['exits'],recoveries=row['recovery_audit']['no_waypoint_recoveries']) for name,row in comparisons.items()}),flush=True)
    except BaseException as error:
        campaign.update(status='failed',error=str(error)); raise
    finally:
        for path,data in settings.items():
            if path.read_bytes()!=data: path.write_bytes(data)
        campaign['settings_restored']=all(path.read_bytes()==data for path,data in settings.items())
        save(destination/'campaign.json',campaign)


if __name__=='__main__': run()
