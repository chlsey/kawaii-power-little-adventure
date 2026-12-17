# Catacombs PCG model, phase 2 with the per-player damage band

`pcg_catacombs_band.onnx` picks Catacombs generation settings from a 20-number summary of the player's last few
rounds. It is [phase 2](../PCGCatacombsPhase2/README.md) trained for 40 more PPO updates with the per-player damage
band from Cathedral phase 2. The band is scaled by 0.4 + 0.6 × skill, where skill = 0.7 × reaction skill +
0.3 × speed skill. Run `1216-211048` (2026-12-16/17), update 40 of 40, full-game QA agent, image
`qa-catacombs:phase2`. Training notes: `docs/pcg-train-log.md` in the rein-powered-QA-framework repo; summary in
`Training/changelog/pcg.md`.

Not yet evaluated on held-out seeds. The rates below are training rates with sampled actions.

## Use

`CatacombsPolicyRunner` (Trained mode) with an `RlModelRunner` holding this model, or the `PcgTourDemo` scene. It
was trained with 2 lever puzzle rooms, champion arenas and monster weights 1/1/1; set those on the decoded
`CatacombsParameters` to match training.

## Contract

Same as phase 2.

- **Input:** float32 `obs`, shape `[1, 20]`, from `CatacombsPlayerState.Observe()`. A new player is all zeros
  except history, which is -1.
- **Output:** float32 `actions`, shape `[1, 7]`, clipped to `[-1, 1]`: grid width, grid height, max room size, exit
  key count, enemy count, arena room count, arena enemies. `CatacombsPolicyMapping.ExpandTrained` places them in
  the full action vector.
- **Format:** ONNX. SHA-256: `4564341E449E61BF91BFBF7305FB28440F89EFD2F7221B6E75CC7962AA75C83E`. Matches the
  checkpoint's deterministic action to within 1.8e-7 on 30 test states (`Training/pcg_onnx_check.py`).
- **Other files:** `final_model.zip` is the SB3 checkpoint. `training-config.yaml` is the run's config; its
  relative paths resolve from `Training/`, and `resume` points at the phase 2 checkpoint it started from.

## Compared with phase 2 (last 5 updates of each run)

| | Phase 2 | This model |
| --- | --- | --- |
| Training clears | 0.90 | 0.92 |
| Deaths | 0.008 | 0.006 |
| Median steps to clear | 3310 | 3003 |
| Generation failures (whole run) | 33 | 33 |
| Enemy count vs reaction (action correlation) | -0.88 | -0.93 |
| Arena enemies vs reaction (action correlation) | -0.42 | -0.92 |
| Damage at 0 s reaction | about 0.4 | about 0.4 |

- Fast-reaction players get more enemies (about 9.9 per level at 0 s reaction) and larger arena fights; players
  with 1.0 s reaction get about 4.6–5.0 enemies and smaller arena fights.
- The band did not raise damage for fast-reaction players: the QA agent at 0 s reaction is rarely hit by any level
  these settings can make. More pressure for them needs new controls (for example enemy windup, which this model
  does not set).
- The gains over phase 2 are small and may be within training noise.
