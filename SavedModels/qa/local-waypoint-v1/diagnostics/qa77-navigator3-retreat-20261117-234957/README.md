# QA-77 guarded no-waypoint retreat

Frozen QA-50, fourteen selected matched cases: large rooms 4 -> 5/6 exits, medium rooms 1 -> 2/4, narrow corners 0 -> 1/4; three gains / zero losses. Existing direct verifiers pass 10 scenarios / 74 assertions. All twenty retreats use previously visited 2-4-unit positions after ten unguided actions and restore movement within five actions. This is a targeted diagnostic pilot, not a full benchmark; long planning waits and three narrow-corner failures remain.

See `campaign.json`, `result.json`, phase recovery audits, `final-verification.json` and `navigator.patch`. The original and initial unguarded implementations remain preserved separately. Model weights and training counters unchanged; settings restored. [Full report](../../../../../Training/navigator3-retreat-report.md). File integrity is recorded in `checksums.json`.
