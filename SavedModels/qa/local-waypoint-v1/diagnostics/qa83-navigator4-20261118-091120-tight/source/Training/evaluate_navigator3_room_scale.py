"""Frozen QA-50 / Navigator 3: 100 very large rooms, then 100 wide-corridor pairs."""
from collections import Counter
from datetime import datetime, timezone
import gzip
import json
import shutil
import socket
import subprocess
import time

import numpy as np
import torch
from stable_baselines3 import PPO
from run_local_movement import GAME, save, checkpoint_hash
from run_waypoint_chain import ready, finish, records
from test_waypoint_reach import UNITY
from unity_env import UnityGymEnv

PAIR = GAME/'SavedModels/qa/local-waypoint-v1/pairings/navigator-3'
CHECKPOINT = PAIR/'final_model.zip'
MAX_ACTIONS = 1200
SUITES = {'large_open': list(range(550000,550100)), 'medium_wide': list(range(551000,551100))}


def summary(rows):
    actions = sum(r['steps'] for r in rows)
    unguided = sum(r['no_waypoint_actions'] for r in rows)
    assignments = sum(r['assignments'] for r in rows)
    successes = [r for r in rows if r['completed']]
    timings = [v for r in rows for v in r['planning_samples']]
    return dict(cases=len(rows), exits=len(successes),
        exits_within_60_seconds=sum(r['completed'] and r['steps']<=600 for r in rows),
        discoveries=sum(r['exit_discovered'] for r in rows),
        discoveries_within_60_seconds=sum(0<=r['first_exit_step']<=600 for r in rows),
        successful_seconds_mean=float(np.mean([r['elapsed_seconds'] for r in successes])) if successes else None,
        capped_seconds_mean=float(np.mean([r['elapsed_seconds'] for r in rows])),
        actions=actions, no_waypoint_actions=unguided, no_waypoint_percent=100*unguided/max(1,actions),
        assignments=assignments, arrivals=sum(r['arrivals'] for r in rows),
        assignments_per_100_guided_actions=100*assignments/max(1,actions-unguided),
        interruptions=sum(r['interrupted'] for r in rows),
        interruption_percent=100*sum(r['interrupted'] for r in rows)/max(1,assignments),
        low_movement_actions=sum(r['low_movement_actions'] for r in rows),
        guided_low_movement_actions=sum(r['guided_low_movement_actions'] for r in rows),
        stuck_windows=sum(r['stuck_events'] for r in rows),
        cases_with_stuck_windows=sum(r['stuck_events']>0 for r in rows),
        recovery_attempts=sum(r['recovery_attempts'] for r in rows),
        planning_mean_ms=float(np.mean(timings)), planning_p95_ms=float(np.percentile(timings,95)),
        max_queries=max(r['max_queries'] for r in rows), max_expansions=max(r['max_expansions'] for r in rows),
        final_status=dict(Counter(r['final_status'] for r in rows)))


def retain(source, target):
    target.mkdir(exist_ok=True)
    for path in source.glob('*.json*'):
        if path.name in ['actions.jsonl','navigation-events.jsonl'] or path.name.startswith('terminal-map-'):
            with path.open('rb') as src, gzip.open(target/(path.name+'.gz'),'wb') as dst:
                shutil.copyfileobj(src,dst)
        else:
            shutil.copy2(path,target/path.name)


# fresh hidden-exit layout -> frozen observed navigator and QA-50 -> actual trigger -> bounded metrics
def phase(directory, destination, name, suite, seeds, model=None, layout_reference=False, navigator4=False, first_seed=None):
    output=directory/name; output.mkdir()
    options = dict(suite=suite, max_actions=MAX_ACTIONS, layout_reference=layout_reference, navigator4=navigator4)
    if first_seed is not None:
        options['first_seed'] = first_seed
    save(output/'session.json', options)
    process=subprocess.Popen([str(UNITY),'-batchmode','-nographics','-projectPath',str(GAME),
        '-executeMethod','QaCornerNavigationSession.Run','-trainingRunDirectory',str(output),
        '-logFile',str(output/'unity.log')],cwd=GAME,creationflags=subprocess.CREATE_NO_WINDOW)
    save(output/'process.json',dict(unity_pid=process.pid))
    environment=None
    try:
        ready(output,process)
        environment=UnityGymEnv(port=7784,timeout_seconds=300)
        environment._socket.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
        rows=[]
        for seed in seeds:
            observation,_=environment.reset(seed=seed)
            assert observation.shape==(134,) and observation[0]==observation[1]==0
            steps=0; done=False
            while not done:
                if layout_reference:
                    action=observation[131:133]*min(.375,float(observation[133])*12/.4)
                else:
                    action,_=model.predict(observation,deterministic=True)
                observation,reward,terminated,truncated,_=environment.step(action)
                done=terminated or truncated; steps+=1
                assert reward==0 and steps<=MAX_ACTIONS and np.all(np.isfinite(observation))
                assert np.all(np.abs(observation)<=1.00001)
            row=records(output/'episodes.jsonl')[-1]; rows.append(row)
            assert row['seed']==seed and row['steps']==steps
            assert row['completed'] or steps==MAX_ACTIONS
            assert row['max_queries']<=64 and row['max_expansions']<=256
            assert row['assignments']-row['arrivals']-row['interrupted'] in (0,1)
            assert row['exit_discovered']==(row['first_exit_step']>=0)
            progress=dict(phase=name,target=len(seeds),**summary(rows))
            save(directory/'progress.json',progress)
            print(json.dumps({k:progress[k] for k in ['phase','target','cases','exits','discoveries','no_waypoint_percent']}),flush=True)
        environment.close(); environment=None; finish(output,process)
        assert [r['seed'] for r in rows]==list(seeds)
        result=summary(rows)
        unguided_status=Counter(); guided_status=Counter()
        for line in (output/'actions.jsonl').open():
            action=json.loads(line)
            if action['has_waypoint']: guided_status[action['status']]+=1
            else: unguided_status[action['status']]+=1
        assert sum(unguided_status.values())==result['no_waypoint_actions']
        assert sum(guided_status.values())+sum(unguided_status.values())==result['actions']
        result.update(unguided_status=dict(unguided_status),guided_status=dict(guided_status))
        save(output/'result.json',result)
        return rows, result
    finally:
        if environment is not None: environment.close()
        if process.poll() is None: process.terminate(); process.wait(timeout=30)
        retain(output,destination/name)


def run():
    torch.set_num_threads(1)
    manifest=json.loads((PAIR/'pairing.json').read_text())
    assert checkpoint_hash(CHECKPOINT)==manifest['checkpoint_sha256']
    for name,digest in manifest['source_sha256'].items():
        assert checkpoint_hash(GAME/name)==digest, f'Saved Navigator 3 source changed: {name}'
    model=PPO.load(CHECKPOINT,device='cpu'); model.policy.set_training_mode(False)
    assert model.observation_contract=='local-waypoint-v1'
    weights={k:v.clone() for k,v in model.policy.state_dict().items()}
    counters=model.num_timesteps,model._n_updates
    stamp=datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    directory=GAME/'Logs/qa76-navigator3-room-scale'/stamp
    destination=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa76-navigator3-room-scale-'+stamp)
    directory.mkdir(parents=True); destination.mkdir(parents=True)
    sources=list(manifest['source_sha256'])+['Assets/Editor/QaCornerNavigationSession.cs',
        'Assets/Scenes/QaWaypoint40Training.unity','Training/evaluate_navigator3_room_scale.py',
        'Training/run_waypoint_chain.py','Training/run_local_movement.py','Training/test_waypoint_reach.py']
    hashes={name:checkpoint_hash(GAME/name) for name in sources}
    settings={p:p.read_bytes() for p in (GAME/'ProjectSettings').iterdir() if p.is_file()}
    campaign=dict(qa_id='QA-76',status='running',navigator='Navigator 3 / QA-74 unchanged',
        checkpoint='QA-50',checkpoint_sha256=manifest['checkpoint_sha256'],model_steps=counters[0],
        optimizer_epochs=counters[1],lineage_training_episodes=4700,new_training_episodes=0,
        suites=SUITES,episode_actions=MAX_ACTIONS,episode_game_seconds=120,vision=12,waypoint_cap=10,
        large_open=dict(room_size=100,room_count=1,minimum_spawn_exit_separation=60),
        medium_wide=dict(room_size=24,room_count=2,corridor_width=6,corridor_length=12),
        scope='controlled rectangular fixtures, varied seeded spawn/exit and four rotations; not generated dungeons',
        source_sha256=hashes,runtime=str(directory))
    save(destination/'campaign.json',campaign)
    for name in sources:
        target=destination/'source'/name; target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(GAME/name,target)
    print(str(destination),flush=True); started=time.monotonic()
    try:
        geometry={}
        for suite,seeds in SUITES.items():
            rows,control=phase(directory,destination,suite+'-geometry',suite,seeds[:4],layout_reference=True)
            assert all(r['completed'] for r in rows), 'Known-route fixture control failed: '+suite
            geometry[suite]=control
        campaign['geometry_preflight']=geometry; save(destination/'campaign.json',campaign)
        results={}; evaluations={}; layouts={}
        for suite,seeds in SUITES.items():
            rows,result=phase(directory,destination,suite+'-evaluation',suite,seeds,model)
            evaluations[suite]=rows
            layouts[suite]={r['seed']:r for r in records(directory/(suite+'-evaluation')/'layouts.jsonl')}
            assert not any(r['initial_exit_visible'] for r in layouts[suite].values())
            assert len(layouts[suite])==100
            results[suite]=result
            save(destination/'partial-results.json',results)
        # First failure per rotation -> same layout with explicit known-route control -> separate diagnostics.
        controls={}
        for suite,rows in evaluations.items():
            strata={}
            for row in rows:
                if not row['completed']: strata.setdefault(row['orientation'],row['seed'])
            if strata:
                control_rows,control_result=phase(directory,destination,suite+'-failure-control',suite,
                    list(strata.values()),layout_reference=True)
                for layout in records(directory/(suite+'-failure-control')/'layouts.jsonl'):
                    assert layout==layouts[suite][layout['seed']]
                controls[suite]=dict(selection='first failure per rotation; oracle route, separate from scored cases',
                    seeds=list(strata.values()),result=control_result)
        assert counters==(model.num_timesteps,model._n_updates)
        assert all(torch.equal(v,model.policy.state_dict()[k]) for k,v in weights.items())
        assert checkpoint_hash(CHECKPOINT)==manifest['checkpoint_sha256']
        assert all(checkpoint_hash(GAME/name)==digest for name,digest in hashes.items())
        result=dict(status='complete',evaluation=results,geometry_preflight=geometry,failure_controls=controls,
            frozen=True,weight_updates=0,all_sources_unchanged=True,all_control_layouts_matched=True,
            wall_seconds=time.monotonic()-started)
        save(destination/'result.json',result); campaign.update(status='complete',weights_unchanged=True)
        print(json.dumps(results,indent=2),flush=True)
    except BaseException as error:
        campaign.update(status='failed',error=str(error)); raise
    finally:
        for path,data in settings.items():
            if path.read_bytes()!=data: path.write_bytes(data)
        campaign['settings_restored']=True; save(destination/'campaign.json',campaign)


if __name__=='__main__':
    run()
