"""Evaluate frozen QA-50 + saved Navigator 3 in 100 controlled corner corridors."""
import argparse
from collections import Counter
from datetime import datetime, timezone
import gzip
import hashlib
import json
from pathlib import Path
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


def summary(rows):
    steps = sum(r['steps'] for r in rows)
    no_guide = sum(r['no_waypoint_actions'] for r in rows)
    assignments = sum(r['assignments'] for r in rows)
    times = [v for r in rows for v in r['planning_samples']]
    successes = [r for r in rows if r['completed']]
    return dict(cases=len(rows),exits=len(successes),discoveries=sum(r['exit_discovered'] for r in rows),
        successful_seconds_mean=float(np.mean([r['elapsed_seconds'] for r in successes])) if successes else None,
        actions=steps,no_waypoint_percent=100*no_guide/max(1,steps),
        assignments=assignments,assignments_per_100_guided_actions=100*assignments/max(1,steps-no_guide),
        interruptions=sum(r['interrupted'] for r in rows),
        interruption_percent=100*sum(r['interrupted'] for r in rows)/max(1,assignments),
        corners_passed=sum(r['corners_passed'] for r in rows),corners_total=sum(r['total_corners'] for r in rows),
        all_corners_passed_cases=sum(r['corners_passed']==r['total_corners'] for r in rows),
        low_movement_actions=sum(r['low_movement_actions'] for r in rows),
        guided_low_movement_actions=sum(r['guided_low_movement_actions'] for r in rows),
        stuck_windows=sum(r['stuck_events'] for r in rows),cases_with_stuck_windows=sum(r['stuck_events']>0 for r in rows),
        recovery_attempts=sum(r['recovery_attempts'] for r in rows),
        planning_mean_ms=float(np.mean(times)),planning_p95_ms=float(np.percentile(times,95)),
        max_queries=max(r['max_queries'] for r in rows),max_expansions=max(r['max_expansions'] for r in rows),
        final_status=dict(Counter(r['final_status'] for r in rows)))


def retain(source, target):
    target.mkdir(exist_ok=True)
    for p in source.glob('*.json*'):
        if p.name in ['actions.jsonl','navigation-events.jsonl']:
            with p.open('rb') as a,gzip.open(target/(p.name+'.gz'),'wb') as b: shutil.copyfileobj(a,b)
        else: shutil.copy2(p,target/p.name)


# unobserved corner fixture -> frozen actor follows Navigator 3 -> real exit trigger -> record performance
def phase(directory, destination, name, seeds, model=None, layout_reference=False, navigator4=False, first_seed=None):
    output=directory/name; output.mkdir()
    options = dict(layout_reference=layout_reference, navigator4=navigator4)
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
        for seed in seeds:
            observation,_=environment.reset(seed=seed)
            assert observation.shape==(134,) and observation[0]==observation[1]==0
            steps=0; done=False
            while not done:
                if layout_reference:
                    action=observation[131:133]*min(.375,float(observation[133])*12/.4)
                elif model is None: action=observation[131:133]
                else: action,_=model.predict(observation,deterministic=True)
                observation,reward,terminated,truncated,_=environment.step(action)
                done=terminated or truncated; steps+=1
                assert reward==0 and steps<=600 and np.all(np.isfinite(observation))
                assert np.all(np.abs(observation)<=1.00001)
            rows=records(output/'episodes.jsonl'); row=rows[-1]
            assert row['seed']==seed and row['steps']==steps
            assert row['completed'] or steps==600
            assert row['max_queries']<=64 and row['max_expansions']<=256
            assert row['assignments']-row['arrivals']-row['interrupted'] in (0,1)
            progress=dict(phase=name,target=len(seeds),**summary(rows))
            save(directory/'progress.json',progress)
            print(json.dumps({k:progress[k] for k in ['phase','target','cases','exits','discoveries','no_waypoint_percent']}),flush=True)
        environment.close(); environment=None; finish(output,process)
        rows=records(output/'episodes.jsonl')
        assert [r['seed'] for r in rows]==list(seeds)
        save(output/'result.json',summary(rows)); return rows
    finally:
        if environment is not None: environment.close()
        if process.poll() is None: process.terminate();process.wait(timeout=30)
        retain(output,destination/name)


def run(mode):
    torch.set_num_threads(1)
    manifest=json.loads((PAIR/'pairing.json').read_text())
    assert checkpoint_hash(CHECKPOINT)==manifest['checkpoint_sha256']
    for name,digest in manifest['source_sha256'].items():
        assert checkpoint_hash(GAME/name)==digest, f'Saved Navigator 3 source changed: {name}'
    model=PPO.load(CHECKPOINT,device='cpu'); model.policy.set_training_mode(False)
    assert model.observation_contract=='local-waypoint-v1'
    weights={k:v.clone() for k,v in model.policy.state_dict().items()}
    counters=model.num_timesteps,model._n_updates
    seeds=list(range(540000,540100)) if mode=='evaluate' else [540000,540025,540050,540075]
    stamp=datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    directory=GAME/'Logs/qa75-navigator3-corners'/(stamp+'-'+mode)
    destination=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa75-navigator3-corners-'+stamp+'-'+mode)
    directory.mkdir(parents=True);destination.mkdir(parents=True)
    sources=list(manifest['source_sha256'])+['Assets/Editor/QaCornerNavigationSession.cs',
        'Assets/Scenes/QaWaypoint40Training.unity','Training/evaluate_navigator3_corners.py']
    hashes={name:checkpoint_hash(GAME/name) for name in sources}
    settings={p:p.read_bytes() for p in (GAME/'ProjectSettings').iterdir() if p.is_file()}
    campaign=dict(qa_id='QA-75',status='running',mode=mode,seeds=seeds,navigator='Navigator 3 / QA-74 unchanged',
        checkpoint='QA-50',checkpoint_sha256=manifest['checkpoint_sha256'],model_steps=counters[0],optimizer_epochs=counters[1],
        new_training_episodes=0,episode_actions=600,episode_game_seconds=60,vision=12,waypoint_cap=10,
        families=['L_turn','S_bend','U_turn','wall_adjacent_L'],widths=[.75,1,1.25,1.5,2],
        cases_per_family=25 if mode=='evaluate' else 1,scope='controlled closed-corridor fixtures; initially unmapped with hidden exit; not generated-dungeon generalization',
        source_sha256=hashes,runtime=str(directory))
    save(destination/'campaign.json',campaign)
    for name in sources:
        target=destination/'source'/name;target.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(GAME/name,target)
    print(str(destination),flush=True);started=time.monotonic()
    try:
        geometry=phase(directory,destination,'geometry-check',[540000,540025,540050,540075],layout_reference=True)
        assert all(r['completed'] for r in geometry), 'Known-centreline control could not traverse the fixture'
        campaign['geometry_preflight']=summary(geometry);save(destination/'campaign.json',campaign)
        rows=phase(directory,destination,'evaluation',seeds,model)
        layouts={r['seed']:r for r in records(directory/'evaluation/layouts.jsonl')}
        assert not any(r['initial_exit_visible'] for r in layouts.values())
        failed=[r['seed'] for r in rows if not r['completed']]
        campaign.update(status='failure-diagnosis',evaluation=summary(rows));save(destination/'campaign.json',campaign)
        # One failed case per family/width diagnoses coverage without replaying identical failure classes 100 times.
        strata={}
        for r in rows:
            if not r['completed']:strata.setdefault((r['family'],r['width']),r['seed'])
        diagnostic_seeds=list(strata.values())
        controls=phase(directory,destination,'failure-reference',diagnostic_seeds) if diagnostic_seeds else []
        if controls:
            for r in records(directory/'failure-reference/layouts.jsonl'):assert r==layouts[r['seed']]
        assert counters==(model.num_timesteps,model._n_updates)
        assert all(torch.equal(v,model.policy.state_dict()[k]) for k,v in weights.items())
        assert checkpoint_hash(CHECKPOINT)==manifest['checkpoint_sha256']
        assert all(checkpoint_hash(GAME/name)==h for name,h in hashes.items())
        result=dict(status='complete',evaluation=summary(rows),frozen=True,weight_updates=0,all_sources_unchanged=True,
            by_family={f:summary([r for r in rows if r['family']==f]) for f in campaign['families']},
            by_width={str(w):summary([r for r in rows if r['width']==w]) for w in sorted({r['width'] for r in rows})},
            by_orientation={str(v*90):summary([r for r in rows if r['orientation']==v]) for v in sorted({r['orientation'] for r in rows})},
            failures_cleared_by_direct_steering=[r['seed'] for r in controls if r['completed']],
            failures_also_failed_direct_steering=[r['seed'] for r in controls if not r['completed']],
            reference_selection='one failed case per family and nominal width',reference_cases=len(controls),
            geometry_preflight=summary(geometry),
            all_reference_layouts_matched=True,wall_seconds=time.monotonic()-started)
        save(destination/'result.json',result);campaign.update(status='complete',weights_unchanged=True)
        print(json.dumps(result['evaluation'],indent=2),flush=True)
    except BaseException as error:
        campaign.update(status='failed',error=str(error));raise
    finally:
        for path,data in settings.items():
            if path.read_bytes()!=data:path.write_bytes(data)
        campaign['settings_restored']=True;save(destination/'campaign.json',campaign)


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode',choices=['verify','evaluate'],default='verify')
    run(parser.parse_args().mode)
