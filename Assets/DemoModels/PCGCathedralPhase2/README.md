# Cathedral PCG model, phase 2

`pcg_cathedral_phase2.onnx` picks Cathedral generation settings from a 20-number summary of the player's last few
rounds. It was trained with PPO against simulated players (the full-game QA agent with slowed reactions and
movement) on 2026-12-16, run `1216-092729`, update 40 of 40, resumed from Cathedral phase 1 (`1214-235544`).
Training notes: `docs/pcg-train-log.md` in the rein-powered-QA-framework repo, section "Cathedral phase 2
(full-game QA agent, per-player damage band)"; summary in `Training/changelog/pcg.md`.

Not yet evaluated on held-out seeds.

## Use

`CathedralPolicyRunner` (Trained mode) with an `RlModelRunner` holding this model, or the `PcgTourDemo` scene. It
was trained with 2 lever puzzle rooms, champion arenas, monster weights 1/1/1 and the exit gated by keys
(`ExitKeyGate`); set those on the decoded `CathedralParameters` to match training.

## Contract

- **Input:** float32 `obs`, shape `[1, 20]`, from `CatacombsPlayerState.Observe()` (the same 20 features as the
  Catacombs models). A new player is all zeros except history, which is -1.
- **Output:** float32 `actions`, shape `[1, 7]`, clipped to `[-1, 1]`: grid width, grid height, room size (bud
  size), exit key count, enemy count, arena room count, arena enemies. `CathedralPolicyMapping.ExpandTrained`
  places them in the full action vector.
- **Format:** ONNX opset 15. SHA-256: `24AF60F10A68BAB294F3EEB389305C0B71E0648F7F7E9D015234E270000D1DFD`.
  Matches the checkpoint's deterministic action to within 1.2e-7 on 30 test states (`Training/pcg_onnx_check.py`).
- **Other files:** `final_model.zip` is the SB3 checkpoint (resume with `pcg_qa_loop.py --resume`).
  `training-config.yaml` is the run's config; its relative paths resolve from `Training/`.

## What it learned

- Enemy count follows reaction time (action correlation -0.94): about 8.4-9.9 enemies per level for 0-0.3 s
  players, 2.7-3.4 at 1.0 s. Arena enemies, exit keys and grid height also fall with reaction time; slower players
  get bigger rooms.
- Arenas are placed for everyone (2.4-2.9 per level).
- Training clear rate 0.95 and deaths 0.02 over the last 5 updates (with sampled actions).
- Fast players still take little damage; their challenge is capped by the arena count.
