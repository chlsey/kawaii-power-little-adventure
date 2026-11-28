# Navigator 3 corner performance / QA-75

Frozen QA-50 + unchanged saved Navigator 3 completed **44/100 corner scenarios**. All 44 discovered exits were reached; all 56 failures stopped exploring before finding the exit. The immediate blocker is frontier eligibility, rather than movement repeatedly failing while a waypoint is assigned.

## Test conditions

These are controlled closed-corridor fixtures, not generated-dungeon levels. Seeds 540000-540099 cover 25 cases per family, 20 per nominal width, and 25 per quarter-turn rotation. Corridors have randomized 4-8-unit legs. Every case begins with an unmapped layout and hidden exit; no geometry or exit coordinates are supplied to Navigator 3 or the policy.

The actor matches the dungeon benchmark: scale (0.6,1,0.6), world radius 0.18, local height 1.6 and skin width 0.08. Nominal corridor widths are 0.75, 1, 1.25, 1.5 and 2 units; 0.1-thick boundary walls leave approximately nominal width minus 0.1 as clear width. Vision is 12 units, waypoint cap 10, episode cap 60 game seconds / 600 actions. The local-waypoint-v1 contract remains 134 observations / 2 movement outputs, reward zero, no learning or interactions.

## Completion

| Corner family | Exits |
| --- | ---: |
| L-turn | 12/25 |
| S-bend | 11/25 |
| U-turn | 8/25 |
| Wall-adjacent L-start | 13/25 |

| Nominal corridor width | Exits |
| --- | ---: |
| 0.75 | 0/20 |
| 1.00 | 7/20 |
| 1.25 | 8/20 |
| 1.50 | 9/20 |
| 2.00 | 20/20 |

Of 150 required corner transitions, 71 were passed. Forty-eight failures stopped before passing the first turn; eight passed one turn before stopping. All 44 completed cases passed every turn. Successful attempts averaged **7.91 game seconds**. Across all attempts, the mean was 37.08 seconds because 56 cases reached the 60-second cap.

## Guidance, churn and timing

| Metric | Result |
| --- | ---: |
| Actions | 37,082 |
| Without an assigned waypoint | 34,826 / 37,082 (93.92%) |
| Low-movement actions while guided | 0 |
| Assignments | 531 |
| Actual waypoint arrivals | 477 |
| Premature interruptions | 10 (1.88%) |
| Active assignment at episode end | 44 |
| Assignments / 100 guided actions | 23.54 |
| Existing stationary/stuck windows | 1,591 across 68 cases |
| Recovery attempts | 0 |
| Planner invocation time, mean / p95 | 0.0425 / 0.321 ms |
| Maximum planning queries / expansions per call | 64 / 204 |

Low movement and the existing stuck-window metric include waiting without instructions. All 34,826 low-movement actions were unguided; the policy did not record a low-movement action while guided. Low planner time and few interruptions are not signs of productive navigation here: cached blocked states account for most actions. Timing excludes sensor capture, policy inference, bridge overhead and fixture construction.

## Why it stops

The terminal-map audit finds **raw exploration frontiers in all 56 failed cases**, but **zero eligible frontier candidates** before any physical route checks. Across 248 frontier cells, the first failing eligibility gates were:

- 207 rejected by the minimum 1.5-unit distance from the actor.
- 41 rejected by the 1.5-unit deferred-goal radius.

This is an offline replay of the current distance/deferred/visited eligibility rules, using recorded sensor cells, trajectories and exclusions. It does not prove that every rejected frontier is physically reachable. It identifies the immediate goal-selection veto: after approaching a corner, remaining unexplored boundaries are nearby or overlap a recently completed target's exclusion area. No target survives, the navigator reports blocked, and zero movement is applied.

Four separate known-centreline controls completed **4/4**, covering every family at the narrowest width. These controls use explicit layout waypoints to validate physical traversability; they are not Navigator 3 successes. Sixteen representative policy failures (one per failing family/width stratum) were also replayed with observed-only Navigator 3 and direct waypoint steering: **4/16 cleared, 12/16 still failed**. This is a stratified diagnostic subset, not all 56 failures.

Recommendation: revise nearby-frontier eligibility and exclusion handling around corners, then repeat the matched frozen test. Its benefit remains unmeasured. Further policy training cannot supply movement while the navigator withholds every waypoint.

## Integrity and reproduction

Run `python Training/evaluate_navigator3_corners.py --mode evaluate`. The new editor harness is `Assets/Editor/QaCornerNavigationSession.cs`. All frozen model weights, optimizer/timestep counters and run-owned sources verified unchanged. Checkpoint SHA-256 is `acffd0594bb6a03a157e2853688dfc4d7647606d052cb241fe620d9f8eb4db64`; model steps 656,793, optimizer epochs 25,610, lineage episodes 4,700. No training, curriculum advancement, default selection, game-demo deployment, commit or push.

The first fixture probe used the larger drill actor and is excluded (three timeouts then an invalid spawn). A subsequent correctly sized narrow pilot recorded 0/4 policy and 0/4 observed-reference exits. Both are preserved separately; the formal 100-case results above use the corrected actor and physically validated fixtures. Project settings were restored and owned Unity processes ended.

[Campaign](../SavedModels/qa/local-waypoint-v1/diagnostics/qa75-navigator3-corners-20261117-081545-evaluate/campaign.json), [results](../SavedModels/qa/local-waypoint-v1/diagnostics/qa75-navigator3-corners-20261117-081545-evaluate/result.json), [frontier audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa75-navigator3-corners-20261117-081545-evaluate/frontier-audit.json). Source snapshots, per-case episodes, layouts, action/event traces, terminal maps and checksums are saved in the same evidence folder. This benchmark is separate from the earlier 62/100 two-room result and does not establish generic-level reliability.

## Follow-up: exact no-waypoint state

Of 34,826 unguided actions, **32,051 (92.03%) are labelled blocked**, 1,802 (5.17%) planning and 973 (2.79%) exploring. All blocked-labelled actions occur in failed cases. All exploring-labelled unguided actions occur in successful cases; this label can persist during a retained search after its old waypoint arrives, so it is not an assertion that a waypoint is active.

In the failed cases, empty frontier selection sets `HasGoal=false` and `Status=blocked`; the search iterator ends and there is no active waypoint. The last route may remain stored but has been consumed. Here blocked means no eligible goal under the filtering rules, not a proof that the corridor is physically impassable.

The idle loop is: accept the last exploration waypoint within 0.5 units -> defer its goal region -> reject nearby frontiers -> no goal -> cache the failed map revision -> force zero movement -> observe the same map -> skip goal selection again. Observed object/body changes or a changed map/reset can invalidate the failure cache, but the static corner case generates none while the bot stays still. Recovery attempts remain zero because its progress-stall check requires an assigned waypoint; the controller's stationary metric does not itself request a new navigation goal.

Example seed 540000: three waypoints arrive at steps 6, 13 and 19. The new search emits exploration_blocked at step 20. Actions **21-600** then remain blocked with zero movement, at the same X/Z position. The old waypoint coordinates remain in the log, but `has_waypoint=false` makes them inactive.

The needed correction is a no-goal exploration fallback that reconsiders nearby/deferred frontiers when useful unknown space remains. Retrying the same unchanged eligibility rules would reproduce the empty list. No navigator or policy change was made during this analysis. [State audit](../SavedModels/qa/local-waypoint-v1/diagnostics/qa75-navigator3-corners-20261117-081545-evaluate/state-audit.json).
