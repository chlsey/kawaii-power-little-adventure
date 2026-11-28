# QA-76 / frozen Navigator 3 room-scale evaluation

Large open room: **46/100 exits**, 55/100 discoveries; two medium rooms and wide corridor: **92/100 exits**, 92/100 discoveries. At 60 seconds: 18/100 and 76/100. Full budget 120 seconds / 1,200 actions.

See the game-owned `Training/navigator3-room-scale-report.md`, `campaign.json`, `result.json` and both evaluation navigation audits. The 200 scored cases are separate from explicit known-route geometry/failure controls. Sources and all scored records are retained; large action/event/map files are gzip-compressed. Analysis scripts are under `analysis/`. Frozen QA-50; zero new learning; Navigator 1 remains selected. File integrity is recorded in `checksums.json`.
