# QA-76 wall-guidance audit

Offline analysis of the existing 200 room-scale cases; no new episodes or runtime changes. The original campaign archive is preserved. `result.json` contains exposure-adjusted wall-distance rates, trigger counts and longest gaps; `*-gaps.jsonl.gz` contains every contiguous unguided interval. `example-traces.json` contains representative event/action boundaries. Reproduce with `python analyze.py`. See the game-owned `Training/navigator3-wall-guidance-report.md` for findings and limitations. Input hashes are included in the result; derived-file integrity is in `checksums.json`.

Missing-waypoint rates within 0.5 world units of wall faces versus at least five units away: huge room **32.67% / 8.73%**; medium rooms, excluding the corridor, **30.89% / 7.61%**. Exploration arrivals precede 97.33% / 73.10% of room missing actions, respectively. Longest huge-room wait: 64 simulated seconds beside a straight wall after sensor exit detection.

[Full report](../../../../../Training/navigator3-wall-guidance-report.md).
