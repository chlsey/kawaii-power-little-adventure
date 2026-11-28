"""Frozen Navigator 3 evaluation on the 100 retained two-room layouts."""
import argparse
from collections import Counter
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import shutil
import time

import numpy as np
import torch
from stable_baselines3 import PPO
from evaluate_two_room_navigation import phase, SOURCES, summary
from evaluate_navigation_clearance import geometry_key, retain_phase
from run_local_movement import GAME, checkpoint_hash, save
from run_waypoint_chain import records

CHECKPOINT = GAME/'SavedModels/qa/local-waypoint-v1/pairings/navigator-1/final_model.zip'
SHA256 = 'acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64'
BASELINE = GAME/'SavedModels/qa/local-waypoint-v1/diagnostics/qa67-navigation-20261116-100446-evaluate/evaluation'


def audit(rows):
    actions = sum(r['steps'] for r in rows)
    unguided = sum(r['no_waypoint_actions'] for r in rows)
    guided = actions - unguided
    assignments = sum(r['assignments'] for r in rows)
    interrupts = sum(r['interrupted_waypoints'] for r in rows)
    times = [ms for r in rows for ms in r['planning_samples']]
    discoveries = sum(r['exit_discovered'] for r in rows)
    return dict(**summary(rows), exit_discoveries=discoveries,
        completion_after_discovery=sum(r['completed'] for r in rows)/max(1, discoveries),
        assignments_per_100_guided_actions=100*assignments/max(1, guided),
        interrupted_waypoints=interrupts, interruption_percent=100*interrupts/max(1, assignments),
        no_waypoint_percent=100*unguided/max(1, actions),
        actual_waypoint_arrivals=sum(r['actual_waypoint_arrivals'] for r in rows),
        stuck_windows=sum(r['stuck_events'] for r in rows),
        recovery_attempts=sum(r['recovery_attempts'] for r in rows),
        planning_mean_ms=float(np.mean(times)), planning_p95_ms=float(np.percentile(times,95)),
        max_expansions=max(r['max_expansions'] for r in rows),
        max_queries=max(r['max_queries'] for r in rows),
        final_status=dict(Counter(r['navigation_status'] for r in rows)))


# frozen QA-50 -> observed-only navigator -> matched layouts -> direct-steering failure diagnosis
def run(mode):
    torch.set_num_threads(1)
    assert checkpoint_hash(CHECKPOINT) == SHA256
    model = PPO.load(CHECKPOINT, device='cpu'); model.policy.set_training_mode(False)
    assert model.observation_contract == 'local-waypoint-v1'
    weights = {k:v.clone() for k,v in model.policy.state_dict().items()}
    counters = model.num_timesteps, model._n_updates
    seeds = list(range(530000,530100)) if mode == 'evaluate' else list(range(530000,530004))
    stamp = datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    directory = GAME/'Logs/qa74-navigator3'/(stamp+'-'+mode)
    destination = GAME/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa74-navigator3-'+stamp+'-'+mode)
    directory.mkdir(parents=True); destination.mkdir(parents=True)
    sources = list(dict.fromkeys(SOURCES + [
        'Assets/PCGDungeon/Scripts/QA/'+name+'.cs' for name in
        ['IQaNavigator','QaNavigator3','QaDiscoveryMemory','QaSemanticTarget','QaNavigationCoordinator','ModelSensorGrid']
    ] + ['Assets/Editor/QaNavigator3Verification.cs','Training/evaluate_navigator3.py']))
    hashes = {name:checkpoint_hash(GAME/name) for name in sources}
    settings = {p:p.read_bytes() for p in (GAME/'ProjectSettings').iterdir() if p.is_file()}
    campaign = dict(qa_id='QA-74',status='running',navigator='Navigator 3',checkpoint_sha256=SHA256,
        seeds=seeds,model_steps=counters[0],optimizer_epochs=counters[1],new_training_episodes=0,
        observation_contract='local-waypoint-v1',reward=0,episode_actions=600,
        generation='same two generated 20x20 rooms, 100x100 area, quarter-turn orientations as QA-67',
        semantic_sensing='local collider candidates with line-of-sight; includes exit detection between policy rays',
        source_sha256=hashes,runtime=str(directory))
    save(destination/'campaign.json',campaign)
    for name in sources:
        target = destination/'source'/name; target.parent.mkdir(parents=True,exist_ok=True)
        shutil.copy2(GAME/name,target)
    print(str(destination),flush=True)
    started = time.monotonic()
    try:
        rows = phase(directory,'evaluation',seeds,model=model,observed=True,navigator3=True)
        retain_phase(directory,destination,'evaluation')
        baseline = {r['seed']:r for r in records(BASELINE/'episodes.jsonl')}
        layouts = {r['seed']:geometry_key(r) for r in records(BASELINE/'layouts.jsonl')}
        expected = {r['seed']:geometry_key(r) for r in records(directory/'evaluation/layouts.jsonl')}
        assert all(expected[s] == layouts[s] for s in seeds)
        failed = [r['seed'] for r in rows if not r['completed']]
        campaign.update(status='failure-diagnosis',evaluation=audit(rows))
        save(destination/'campaign.json',campaign)
        controls = []
        if failed:
            controls = phase(directory,'failure-reference',failed,observed=True,navigator3=True)
            retain_phase(directory,destination,'failure-reference')
            assert all(geometry_key(r)==expected[r['seed']] for r in records(directory/'failure-reference/layouts.jsonl'))
        assert counters == (model.num_timesteps,model._n_updates)
        assert all(torch.equal(v,model.policy.state_dict()[k]) for k,v in weights.items())
        assert checkpoint_hash(CHECKPOINT) == SHA256
        assert all(checkpoint_hash(GAME/name)==digest for name,digest in hashes.items())
        result = dict(status='complete',frozen=True,evaluation=audit(rows),all_layouts_matched=True,
            baseline=summary([baseline[s] for s in seeds]),
            gained=[r['seed'] for r in rows if r['completed'] and not baseline[r['seed']]['completed']],
            lost=[r['seed'] for r in rows if not r['completed'] and baseline[r['seed']]['completed']],
            failures_cleared_by_direct_steering=[r['seed'] for r in controls if r['completed']],
            failures_also_failed_direct_steering=[r['seed'] for r in controls if not r['completed']],
            wall_seconds=time.monotonic()-started,weight_updates=0,source_hashes_verified=True)
        save(destination/'result.json',result)
        campaign.update(status='complete',weights_unchanged=True)
        print(json.dumps(result,indent=2),flush=True)
    except BaseException as error:
        campaign.update(status='failed',error=str(error)); raise
    finally:
        for path, data in settings.items():
            if path.read_bytes() != data: path.write_bytes(data)
        campaign['settings_restored'] = True
        save(destination/'campaign.json',campaign)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode',choices=['verify','evaluate'],default='verify')
    run(parser.parse_args().mode)
