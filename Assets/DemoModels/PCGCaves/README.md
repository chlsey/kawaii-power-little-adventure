# Caves PCG model

Open `CavesQaTraining`, enable **Use trained Caves policy**, set the two preferences and press R. The scene starts with the authored settings.

| Input | Low (-1) | Medium (0) | High (1) |
| --- | --- | --- | --- |
| Navigation challenge | 0 lava tiles | 24 lava tiles | 48 lava tiles and a required bridge |
| Combat intensity | 0 kills | 4 kills | 8 kills |

These are training targets. The player supplies preferences directly. The model has no player history.

`pcg_caves.onnx` takes float32 `obs` [1, 2] in table order and returns `actions` [1, 3] in [-1, 1]. [CavePolicyMapping](../../PCGDungeon/Scripts/Policy/CavePolicyMapping.cs) adjusts lava and erosion, bridge requirements and width, then enemy count and attack windup. The seed still determines encounter count and placement.

## Scoring

Frozen gameplay QA attempts each cave once, with 7,200 actions. A clear earns 1 plus up to 2 for profile fit. Invalid generation earns -1, death or falling -0.5 and timeout 0.

Fit weights lava tiles 35%, crossing agreement 15% and kills 50%. Tile and kill scores fall linearly to zero at errors of 48 tiles and 8 kills. The bonus tapers after 6 damage or 5,400 actions, reaching zero at 10 damage or 7,200 actions.

## Reproduce

The bundled model is update 8 of 14. It matched all nine crossing preferences. On 36 new seeds QA cleared every level for both policies. Fit averaged 81.8% for the ONNX and 59.1% for defaults.

Use Unity 6000.3.2f1, Python 3.13, SB3 2.5.0, PyTorch 2.6.0, ONNX and ONNX Runtime. Close Unity and run from the game root with the sibling Unity RL package available.

```powershell
python Training/pcg_caves.py --updates 8 --holdout-seed 971000
python Training/pcg_caves.py --evaluate Assets/DemoModels/PCGCaves/final_model.zip --holdout-seed 971000
```

The first command trains from scratch. The second exports the retained checkpoint and compares it with the defaults on the same 36 seeds. [Evaluation](evaluation.json) · [Run history](../../../Training/changelog/pcg.md)
