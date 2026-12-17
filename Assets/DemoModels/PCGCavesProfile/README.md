# Caves PCG model, player profile

`pcg_caves_profile.onnx` picks flooded-Caves generation settings from a 20-number summary of the player's last few
rounds, the same player state as the Cathedral, Catacombs and Hell models. It replaces the two-slider `PCGCaves`
model in the tour; that model and its decoder are kept but unused. Run `1217-024830` (2026-12-17), update 40 of 40,
trained from scratch with the full-game QA agent, image `qa-caves:profile` (game commit `8240ed9`). Training notes:
`docs/pcg-train-log.md` in the rein-powered-QA-framework repo; summary in `Training/changelog/pcg.md`.

Not yet evaluated on held-out seeds. The training rates below use sampled actions.

## Use

`PcgTourDemo` scene, or decode the output yourself with `CavesPolicyMapping.Parameters(seed,
CavesPolicyMapping.ExpandTrained(outputs), CavesSettings)`. The decoder works from the authored values in
`CavesSettings.asset`: lava flood 0.85, chamber radius 3, path width 2, 2 bridges, 1 swarm of 4, monster weights
1/1/1, 3 loot chests, 15% splash chance at 1 damage. Training used those values; changing them changes what the
model's outputs mean.

## Contract

- **Input:** float32 `obs`, shape `[1, 20]`, from the shared player state. A new player is all zeros except
  history, which is -1.
- **Output:** float32 `actions`, shape `[1, 14]`, clipped to `[-1, 1]`, in this order: lava flood, chamber radius,
  path width, bridges, enemy count, swarm count, swarm size, imp weight, brute weight, caster weight, enemy windup,
  loot crates, lava splash chance, lava splash damage. All 14 are trained; see `CavesPolicyMapping` for the ranges.
- **Format:** ONNX. SHA-256: `B5ABBF70DD594E004D1F98D57413238E4F128B57971695847A963A61DFD82193`. Matches the
  checkpoint's deterministic action to within 1.2e-7 (`Training/pcg_onnx_check.py`).
- **Other files:** `final_model.zip` is the SB3 checkpoint. `training-config.yaml` is the run's config; its
  relative paths resolve from `Training/`.

## Training (first 5 vs last 5 of 40 updates)

| | First 5 | Last 5 |
| --- | --- | --- |
| Reward | 1.76 | 1.93 |
| Clears | 0.93 | 0.90 |
| Deaths | 0.035 | 0.058 |
| Enemies per level | 13.9 | 21.8 |
| Kills per level | 8.7 | 14.0 |
| Damage | 2.3 | 3.2 |
| Generation failures | 0 | 0 |

- It adapts to reaction time: enemy count and swarm count fall as reaction time rises (action correlations -0.87
  and -0.94), and enemy windup slows (+0.74). Last-5 enemies per level run from about 25 at 0 s reaction to about
  16-18 at 1.0 s. Damage rises with reaction time (correlation +0.95), as the per-player band allows.
- Speed matters much less; the clearest speed effect is fewer brutes for slow movers.
- It floods more lava than the authored setting for every profile, and adds loot for everyone.
- Weak spot: players with 1.0 s reaction clear less often by the end (0.68-0.85, from 0.82-0.90) and do most of
  the dying. The model still gives them more enemies than the authored cave does.
- The reward curve is noisy from update to update, as in the other runs.

## Tour check (Caves only, 8 rounds, bot players)

| Bot | Cleared | Deaths | Kills per round | Damage per round |
| --- | --- | --- | --- | --- |
| Fast, authored cave | 8/8 | 0 | 2-11 | 0 |
| Fast, this model | 8/8 | 0 | 10-29 | 0-2.7 |
| Slow, authored cave | 6/8 | 2 | - | - |
| Slow, this model | 7/8 | 1 | 5-17 | 1.8-10.8 |

After a few rounds the fast bot gets 3 swarms of 5 and 5 loot chests. After the slow bot's death the model eased off:
a negative swarm-count output, enemy windup about 1.3x slower, lower splash damage.
