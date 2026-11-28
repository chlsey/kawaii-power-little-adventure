# QA-78 / full guarded-retreat evaluation

Completed all 300 matched frozen-policy cases. 100x100 open room **46 -> 49/100**; Two 24x24 rooms, wide corridor **92 -> 91/100**; Corner fixtures **44 -> 51/100**.

The guarded QA-77 source and QA-50 weights are unchanged. Source snapshots, per-suite episodes/layouts, compressed action/events, retreat audits, gains/losses and the 286 cases outside the pilot are retained here. See `result.json` and `final-verification.json`. The earlier 74-assertion verification is referenced through byte-identical source; those checks were not rerun. No new training or automatic selection/deployment. The baseline uses archived single replays of the same controlled fixtures; it is not independent generated-dungeon generalization.

[Full report](../../../../../Training/navigator3-retreat-full-report.md). File hashes are recorded in `checksums.json`.
