# Saved QA model and navigator pairings

| Saved pairing | Model | Navigator revision | Exits | Assignments / 100 guided actions |
| --- | --- | --- | --- | --- |
| [Navigator 1](navigator-1/README.md) - selected | QA-50 | QA-67 | 49/100 | 24.83 |
| [Navigator 2](navigator-2/README.md) | QA-50 | QA-68 | 44/100 | 23.14 |
| [Navigator 3](navigator-3/README.md) - candidate | QA-50 | QA-74 | 62/100 | 16.34 |

Each folder contains a separate byte-identical QA-50 model copy, its evaluated/integration source snapshots, manifests/checksums and recorded results. These versions use the same reused two-room benchmark; QA-55 has not been compared under these navigators. Navigator 3 adds semantic sensing and a new navigation implementation. It improves the recorded completion count and churn while shared successful runs take longer. The [full report](../../../../Training/navigator3-report.md) records uncertainty and remaining failures. No model learning or game-demo deployment occurs when preserving these pairings.
