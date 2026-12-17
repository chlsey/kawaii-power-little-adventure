# Catacombs PCG model, phase 2

`pcg_catacombs_phase2.onnx` picks Catacombs generation settings from a 20-number summary of the player's last few
rounds. It was trained with PPO against simulated players (the full-game QA agent with slowed reactions and
movement) on 2026-12-16, run `1216-035159`, update 40 of 40, resumed from the phase 1 retrain (`1212-110518`).
Training notes: `docs/pcg-train-log.md` in the rein-powered-QA-framework repo, section "Catacombs phase 2
(full-game QA agent)"; summary in `Training/changelog/pcg.md`.

Not yet evaluated on held-out seeds. A retrain with the per-player damage band is in progress.

## Use

`CatacombsPolicyRunner` (Trained mode) with an `RlModelRunner` holding this model, or the `PcgTourDemo` scene. It
was trained with 2 lever puzzle rooms, champion arenas and monster weights 1/1/1; set those on the decoded
`CatacombsParameters` to match training.

## Contract

- **Input:** float32 `obs`, shape `[1, 20]`, from `CatacombsPlayerState.Observe()` (features listed in
  `Assets/DemoModels/PCGCatacombsPhase1/README.md`). A new player is all zeros except history, which is -1.
- **Output:** float32 `actions`, shape `[1, 7]`, clipped to `[-1, 1]`: grid width, grid height, max room size, exit
  key count, enemy count, arena room count, arena enemies. `CatacombsPolicyMapping.ExpandTrained` places them in
  the full action vector.
- **Format:** ONNX opset 15. SHA-256: `2929291C172D492E17E98429C96F222E4874930DD549546BB75A4391461A81BD`.
  Matches the checkpoint's deterministic action to within 9e-8 on 30 test states (`Training/pcg_onnx_check.py`).
- **Other files:** `final_model.zip` is the SB3 checkpoint. `training-config.yaml` is the run's config; its
  relative paths resolve from `Training/`.

## What it learned

- Enemy count follows reaction time (action correlation -0.88): about 7.7-8.6 enemies per level at 0 s reaction,
  5.5-6.3 at 1.0 s.
- Arenas are placed for every profile (0.6-1.4 per level), slightly fewer for slow reactions.
- Training clear rate 0.90 over the last 5 updates (with sampled actions); the slowest movers clear least.
- Fast-reaction players take almost no damage (about 0.4), under the fixed damage band.
