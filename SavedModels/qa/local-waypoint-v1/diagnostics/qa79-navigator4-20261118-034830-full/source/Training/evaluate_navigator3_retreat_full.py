"""Run the guarded Navigator 3 retreat on all 300 archived QA-75/76 cases."""
from collections import Counter
from datetime import datetime, timezone
import gzip
import json
import shutil
import time

import torch
from stable_baselines3 import PPO
from run_local_movement import GAME, save, checkpoint_hash
from run_waypoint_chain import records
from evaluate_navigator3_retreat import BASE, CORNERS, CHECKPOINT, recovery_audit
from evaluate_navigator3_room_scale import phase as room_phase, summary as room_summary
from evaluate_navigator3_corners import phase as corner_phase, summary as corner_summary

PILOT=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics/qa77-navigator3-retreat-20261117-234957'
SEEDS={'large_open':list(range(550000,550100)),
    'medium_wide':list(range(551000,551100)), 'corners':list(range(540000,540100))}


def matched_layout(current, baseline):
    # Scaled capsule bounds can change the wall-adjacent spawn by one float rounding step.
    for key,value in baseline.items():
        if key=='spawn':
            if any(abs(current[key][axis]-value[axis])>1e-6 for axis in ['x','y','z']): return False
        elif current[key]!=value: return False
    return True


def guidance_audit(path):
    counts=Counter(); streaks=Counter(); longest=0
    opener=gzip.open if path.suffix=='.gz' else open
    with opener(path,'rt') as stream:
        for line in stream:
            action=json.loads(line); seed=action['seed']
            if action['has_waypoint']: streaks[seed]=0
            else:
                assert action['move_x']==action['move_z']==0
                counts[action['status']]+=1; streaks[seed]+=1; longest=max(longest,streaks[seed])
    return dict(unguided_status=dict(counts),max_unguided_streak_actions=longest)


# same 300 hidden-exit fixtures -> frozen QA-50 and guarded retreat -> actual exit trigger -> matched comparison
def run():
    torch.set_num_threads(1)
    parent=json.loads((PILOT/'campaign.json').read_text())
    pilot=json.loads((PILOT/'result.json').read_text())
    assert parent['status']==pilot['status']=='complete'
    assert checkpoint_hash(CHECKPOINT)==parent['checkpoint_sha256']
    for name,digest in parent['source_sha256'].items():
        assert checkpoint_hash(GAME/name)==digest, 'Guarded pilot source changed: '+name
    model=PPO.load(CHECKPOINT,device='cpu'); model.policy.set_training_mode(False)
    weights={name:value.clone() for name,value in model.policy.state_dict().items()}
    counters=model.num_timesteps,model._n_updates
    stamp=datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
    directory=GAME/'Logs/qa78-navigator3-retreat-full'/stamp
    destination=GAME/'SavedModels/qa/local-waypoint-v1/diagnostics'/('qa78-navigator3-retreat-full-'+stamp)
    directory.mkdir(parents=True); destination.mkdir(parents=True)
    sources=list(parent['source_sha256'])+['Training/evaluate_navigator3_retreat_full.py']
    hashes={name:checkpoint_hash(GAME/name) for name in sources}
    settings={path:path.read_bytes() for path in (GAME/'ProjectSettings').iterdir() if path.is_file()}
    original_settings=directory/'original-settings'; original_settings.mkdir()
    for path,data in settings.items(): (original_settings/path.name).write_bytes(data)
    campaign=dict(qa_id='QA-78',status='running',navigator='QA-77 guarded Navigator 3 retreat unchanged',
        checkpoint='QA-50',checkpoint_sha256=parent['checkpoint_sha256'],model_steps=counters[0],optimizer_epochs=counters[1],
        lineage_training_episodes=4700,new_training_episodes=0,seeds=SEEDS,source_sha256=hashes,runtime=str(directory),
        source_identity='exact guarded QA-77 runtime and existing harnesses',
        direct_verification=dict(reference=str(PILOT/'result.json'),scenarios=10,assertions=74,repeated=False,
            reason='runtime and verifier source bytes unchanged since passing pilot'),
        episode_actions=dict(large_open=1200,medium_wide=1200,corners=600),
        episode_seconds=dict(large_open=120,medium_wide=120,corners=60),
        layout_spawn_tolerance=1e-6,
        scope='full reused controlled fixture benchmarks; fourteen pilot cases overlap; not independent generated-dungeon generalization')
    save(destination/'campaign.json',campaign)
    for name in sources:
        target=destination/'source'/name; target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(GAME/name,target)
    print(str(destination),flush=True); started=time.monotonic()
    try:
        comparisons={}
        for suite,seeds in SEEDS.items():
            baseline=BASE/(suite+'-evaluation')
            if suite=='corners': baseline=CORNERS/'evaluation'
            old={row['seed']:row for row in records(baseline/'episodes.jsonl')}
            layouts={row['seed']:row for row in records(baseline/'layouts.jsonl')}
            if suite=='corners':
                rows=corner_phase(directory,destination,suite,seeds,model)
                after=corner_summary(rows); before=corner_summary([old[seed] for seed in seeds])
                summarize=corner_summary
            else:
                rows,after=room_phase(directory,destination,suite,suite,seeds,model)
                before=room_summary([old[seed] for seed in seeds]); summarize=room_summary
            assert len(rows)==100 and [row['seed'] for row in rows]==seeds
            for layout in records(directory/suite/'layouts.jsonl'):
                assert matched_layout(layout,layouts[layout['seed']]),layout['seed']
            audit=recovery_audit(directory/suite)
            original_guidance=guidance_audit(baseline/'actions.jsonl.gz')
            current_guidance=guidance_audit(directory/suite/'actions.jsonl')
            events=records(directory/suite/'navigation-events.jsonl'); used={}
            for event in events:
                if event['reason']=='route_assigned': used[event['seed']]=False
                elif event['reason']=='no_waypoint_recovery':
                    assert not used.get(event['seed'],False), 'Retreat repeats before a normal route'
                    used[event['seed']]=True
            unpiloted=[row for row in rows if row['seed'] not in parent['seeds'][suite]]
            comparisons[suite]=dict(before=before,after=after,recovery_audit=audit,
                baseline_guidance=original_guidance,after_guidance=current_guidance,all_layouts_matched=True,
                gained=[row['seed'] for row in rows if row['completed'] and not old[row['seed']]['completed']],
                lost=[row['seed'] for row in rows if not row['completed'] and old[row['seed']]['completed']],
                outside_pilot=dict(before=summarize([old[row['seed']] for row in unpiloted]),after=summarize(unpiloted)))
            save(destination/suite/'recovery-audit.json',audit)
            save(destination/'partial-results.json',comparisons)
            print(json.dumps(dict(suite=suite,before=before['exits'],after=after['exits'],
                recoveries=audit['no_waypoint_recoveries'],gained=len(comparisons[suite]['gained']),lost=len(comparisons[suite]['lost']))),flush=True)
        assert counters==(model.num_timesteps,model._n_updates)
        assert all(torch.equal(value,model.policy.state_dict()[name]) for name,value in weights.items())
        assert checkpoint_hash(CHECKPOINT)==parent['checkpoint_sha256']
        assert all(checkpoint_hash(GAME/name)==digest for name,digest in hashes.items())
        result=dict(status='complete',comparison=comparisons,scored_cases=300,weight_updates=0,
            weights_and_counters_unchanged=True,all_sources_unchanged=True,all_layouts_matched=True,
            all_retreat_targets_and_timing_verified=True,no_repeated_retreat_before_normal_route=True,
            wall_seconds=time.monotonic()-started)
        save(destination/'result.json',result); campaign.update(status='complete',weights_unchanged=True)
        print('QA-78 complete',flush=True)
    except BaseException as error:
        campaign.update(status='failed',error=str(error)); raise
    finally:
        for path,data in settings.items():
            if path.read_bytes()!=data: path.write_bytes(data)
        campaign['settings_restored']=all(path.read_bytes()==data for path,data in settings.items())
        save(destination/'campaign.json',campaign)


if __name__=='__main__': run()
