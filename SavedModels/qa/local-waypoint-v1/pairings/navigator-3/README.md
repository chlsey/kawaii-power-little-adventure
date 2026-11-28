# Navigator 3 candidate

QA-50 + first-principles Navigator 3 / QA-74. Frozen two-room evaluation: **62/100 exits**, 67 discoveries, 16.34 assignments/100 guided actions, 38.32% missing guidance, 0.80 ms mean / 3.51 ms p95 planner time. Navigator 1 remains selected.

The model copy is byte-identical to QA-50 in Navigators 1 and 2. Sources, campaign, results, direct verification and assignment audit are saved here; `checksums.json` verifies every other file. The benchmark uses 100 reused two-room layouts and does not establish generic-level reliability. Shared successful cases take longer than Navigator 1.

See the [complete report](../../../../../Training/navigator3-report.md) for tradeoffs, control replays, selection options and the implementation history. The runtime supports this candidate through `navigator3: true` in an observed two-room session, or the matching single-room waypoint-environment option. No learning or game-demo model export occurs when selecting a navigator.
