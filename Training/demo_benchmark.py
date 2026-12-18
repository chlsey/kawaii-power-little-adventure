"""Drive Dec17FinalDemo in Windows batch mode. One process owns each complete player session."""
import argparse
import concurrent.futures
import hashlib
import json
import os
from pathlib import Path
import random
import re
import subprocess
import time

import numpy as np
import yaml

import player_state as ps
import pcg_qa_loop as loop

HERE = Path(__file__).resolve().parent
LEVELS = ("Cathedral", "Caves", "Catacombs", "Hell")
MODELS = dict(zip(LEVELS, ("pcg_cathedral_phase2", "pcg_caves_profile", "pcg_catacombs_band", "pcg_hell_bandit")))
CONFIG = yaml.safe_load((HERE / "pcg-hell-prelim.yaml").read_text(encoding="utf-8"))
PROFILES = [(r, s) for r in (0, .3, .6, 1) for s in (1, .75, .5)]


def session(level, profile, seeds, action=None):
    reaction, speed = profile
    job = dict(level=level, reaction=reaction, speed=speed, seeds=list(seeds))
    if action is not None:
        job["action"] = list(action)
    return job


def suites(base, modes=("standalone", "tour")):
    if not modes or set(modes) - {"standalone", "tour"}:
        raise ValueError("Unknown benchmark mode")
    if base < 0 or base + 320 > loop.TRAINING_SEED_MIN:
        raise ValueError("Keep test seeds outside training")
    jobs = []
    for profile in PROFILES:
        if "standalone" in modes:
            for level in range(4):
                for i in range(5):
                    first = base + 40 * level + 8 * i
                    jobs.append(session(level, profile, range(first, first + 8)))
        if "tour" in modes:
            for i in range(8):
                first = base + 160 + 20 * i
                jobs.append(session(-1, profile, range(first, first + 20)))
    return jobs


def exchange(operation):
    """On Windows a renamed IPC file can remain locked briefly after it becomes visible."""
    deadline = time.monotonic() + 5
    while True:
        try:
            return operation()
        except PermissionError:
            if time.monotonic() >= deadline:
                raise
            time.sleep(.01)


def play(player, jobs, out, workers=12, policies=None, balance=False):
    """Persist inputs and exact episode evidence. Only resume jobs with identical requests."""
    out = out.resolve()
    out.mkdir(parents=True, exist_ok=True)
    if workers < 1 or not jobs:
        raise ValueError("Expected jobs and at least one worker")
    assets = player.with_name(player.stem + "_Data")
    files = [player, player.with_name("UnityPlayer.dll"), assets / "level0", assets / "sharedassets0.assets",
             assets / "Managed/Assembly-CSharp.dll", assets / "Managed/Kcccr.QaFramework.Runtime.dll",
             assets / "Managed/Kcccr.UnityReinforcementLearning.Runtime.dll"]
    signature = {p.name: checkpoint(p) for p in files}
    manifest = out / "player.json"
    if manifest.exists() and json.loads(manifest.read_text()) != signature:
        raise ValueError(f"Player changed in {out}. Use a fresh run folder.")
    manifest.write_text(json.dumps(signature, indent=2))
    for i, job in enumerate(jobs):
        job["id"] = i
    order = list(jobs)
    random.Random(42).shuffle(order)
    if balance:
        # Distribute expensive tours and slow profiles evenly across worker batches.
        order.sort(key=lambda j: (j["level"] == -1, j["speed"]))

    def run(i):
        batch = order[i::workers]
        path = out / f"w{i}.json"
        log = path.with_suffix(".log")
        output = path.with_suffix(".jsonl")
        request = dict(sessions=batch)
        if path.exists() and json.loads(path.read_text()) != request:
            raise ValueError(f"Changed inputs in {out}. Use a fresh run folder.")
        path.write_text(json.dumps(request))
        if not path.with_suffix(".ok").exists():
            if output.exists():
                output.rename(output.with_suffix(f".partial-{time.time_ns()}"))
            cmd = [str(player.resolve()), "-batchmode", "-nographics", "-job-worker-count", "1",
                   "-tourBatch", str(path), "-logFile", str(log)]
            options = dict(creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            if policies:
                engine = [policies[j["policy"]] for j in batch for _ in j["seeds"]]
                request, response = (Path(str(output) + ext) for ext in (".request", ".response"))
                for file in (request, response):
                    file.unlink(missing_ok=True)
                with subprocess.Popen(cmd, **options) as child:
                    n = 0
                    while child.poll() is None:
                        if not request.exists():
                            time.sleep(.01)
                            continue
                        state = json.loads(exchange(request.read_text))["state"]
                        exchange(request.unlink)
                        a = engine[n].predict(np.array([state], dtype=np.float32))[0][0]
                        tmp = response.with_suffix(".tmp")
                        tmp.write_text(json.dumps({"outputs": a.tolist()}))
                        exchange(lambda: tmp.replace(response))
                        n += 1
                    if child.returncode or n != len(engine):
                        raise RuntimeError(f"Incomplete prediction stream in {log}")
            else:
                subprocess.run(cmd, check=True, **options)
        rows = [json.loads(line) for line in output.read_text().splitlines()]
        expected = [(j["id"], k + 1, seed, LEVELS[k // 5 if j["level"] < 0 else j["level"]])
                    for j in batch for k, seed in enumerate(j["seeds"])]
        if [(r["session"], r["index"], r["seed"], r["level"]) for r in rows] != expected:
            raise ValueError(f"Missing or misordered episodes in {output}")
        path.with_suffix(".ok").touch()
        return rows

    def retry_locked_worker(i):
        for attempt in range(3):
            try:
                return run(i)
            except (PermissionError, RuntimeError) as error:
                log = out / f"w{i}.log"
                if attempt == 2 or not (isinstance(error, PermissionError) or
                                        log.exists() and "Sharing violation" in log.read_text(errors="replace")):
                    raise
                print(f"File lock in worker {i}, replaying the same batch", flush=True)
                if log.exists():
                    log.rename(log.with_suffix(f".partial-{time.time_ns()}.log"))

    # A resume keeps exactly the original batches even on a machine with less free memory.
    limit = min(workers, int(os.environ.get("DEMO_PROCESS_LIMIT", workers)))
    with concurrent.futures.ThreadPoolExecutor(max_workers=limit) as pool:
        completed = pool.map(retry_locked_worker, range(min(workers, len(jobs))))
        return sorted([r for batch in completed for r in batch],
                      key=lambda r: (r["session"], r["index"]))


def evidence(row, job):
    player = dict(id=f"r{job['reaction']:g}-s{job['speed']:g}-c0", reaction_seconds=job["reaction"],
                  move_speed_scale=job["speed"])
    failed = row["outcome"] == "generation_failed"
    m = row.get("measured") or {}
    if not failed and not np.allclose([row["reaction"], row["speed"]], [job["reaction"], job["speed"]]):
        raise ValueError("Wrong bot profile")
    e = dict(player_id=player["id"], player_reaction_seconds=job["reaction"], player_move_speed_scale=job["speed"],
             seed=row["seed"], candidate_action=row["outputs"], steps=row["steps"], damage_taken=row["damage"],
             end_reason=row["outcome"], reached_exit=row["outcome"] == "exit", generation_failed=failed,
             exit_keys_required=row["keys"], enemies_spawned=row["enemies"], enemies_killed=row["kills"],
             arenas=row["arenas"], arenas_cleared=m.get("ArenasCleared", 0), arenas_entered=m.get("ArenasEntered", 0),
             room_count=m.get("Rooms", 0), chests_opened=m.get("ChestsOpened", 0))
    return player, e


def measured(row):
    values = {re.sub(r"(?<!^)(?=[A-Z])", "_", k).lower(): v for k, v in row["measured"].items()}
    values["death_place"] = ("", "room", "arena", "hallway", "puzzle", "exit")[values["death_place"]]
    return ps.Round(**values, steps=row["steps"])


def checkpoint(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def report(jobs, rows, models, out):
    """Audit actual Unity decisions independently of the scene and score both release gates."""
    policies = {k: loop.OnnxPolicy(p) for k, p in models.items()}
    results, history, disagreements = {}, {}, {}
    weights = loop.RewardWeights(**CONFIG["reward"])
    for row in rows:
        job = jobs[row["session"]]
        level = row["level"]
        past = history.setdefault(job["id"], [])
        state = ps.summarize(past, 4)
        if not np.allclose(row["state"], state, atol=1e-5, rtol=0):
            raise ValueError(f"History mismatch at seed {row['seed']}")
        obs = np.array([row["state"]], dtype=np.float32)
        predicted = policies[level].predict(obs)[0][0]
        mode = "tour" if job["level"] < 0 else "standalone"
        if not np.allclose(row["outputs"], predicted, atol=1e-5, rtol=0):
            # Preserve the actual scene result for diagnosis. Block release even on an argmax tie.
            disagreements.setdefault((mode, level), []).append({
                "seed": row["seed"], "session": job["id"], "actual": row["outputs"],
                "expected": predicted.tolist()})
        player, e = evidence(row, job)
        if row["steps"]:
            past.append(measured(row))
        reward, parts = loop.score(e, weights)
        group = results.setdefault((mode, level), [])
        group.append((row, player, e, reward, parts))

    summary = {}
    for (mode, level), records in results.items():
        played, players, evidence_rows, rewards, parts = zip(*records)
        candidates = [dict(player=p, action=r["outputs"]) for r, p in zip(played, players)]
        result = loop.summarize(None, np.asarray(rewards), list(parts), list(evidence_rows), candidates, 0)
        loop.assess_goals(result, CONFIG["evaluation"]["goals"])
        segment = 5 if mode == "tour" else 8
        first = [i for i, r in enumerate(played) if (r["index"] - 1) % segment == 0]
        result.update(onnx_mismatches=disagreements.get((mode, level), []),
                      opening_levels=len(first), opening_targets=sum(bool(parts[i].get("target_difficulty")) for i in first),
                      steps=sum(r["steps"] for r in played), layouts=len({r["layout"] for r in played if r["steps"]}),
                      settings=len({r["settings"] for r in played if r["steps"]}),
                      model=models[level].name, sha256=checkpoint(models[level]))
        if len(result["profiles"]) != 12 or any(p["levels"] != 40 for p in result["profiles"].values()):
            raise ValueError("Incomplete benchmark")
        if result["layouts"] < 2:
            raise ValueError(f"No layout variety for {level}")
        summary.setdefault(mode, {})[level] = result
        print(mode, level, result["target_difficulty"], result["clears"], sum(result["checks"].values()))
    (out / "results.json").write_text(json.dumps(summary, indent=2) + "\n")
    if disagreements:
        raise ValueError(f"ONNX disagreements in {list(disagreements)}. See {out / 'results.json'}")
    return summary


def eligible(standalone, tour, sha256):
    """Only deploy the same selected checkpoint if it passes in both modes."""
    return all(s["sha256"] == sha256 and s["levels"] == 480 and s["layouts"] > 1 and
               not s.get("onnx_mismatches") and s["passed"] and len(s["checks"]) == 13 and all(s["checks"].values())
               for s in (standalone, tour))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("player", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--base", type=int, required=True)
    parser.add_argument("--workers", type=int, default=12)
    parser.add_argument("--mode", choices=("standalone", "tour", "both"), default="both")
    parser.add_argument("--models", type=Path, default=HERE.parent / "final models")
    parser.add_argument("--levels", choices=LEVELS, nargs="+", default=LEVELS, help="Restrict standalone trials only")
    parser.add_argument("--balance", action="store_true", help="Spread full tours across workers")
    args = parser.parse_args()
    jobs = suites(args.base) if args.mode == "both" else suites(args.base, (args.mode,))
    models = {k: args.models / (v + ".onnx") for k, v in MODELS.items()}
    jobs = [j for j in jobs if j["level"] < 0 or LEVELS[j["level"]] in args.levels]
    rows = play(args.player, jobs, args.out, args.workers, balance=args.balance)
    report(jobs, rows, models, args.out)


if __name__ == "__main__":
    main()
