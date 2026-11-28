# Navigator 2: QA-50 + QA-68

Saved model and exact evaluated source snapshot. Recorded two-room result: **44/100 exits**, 47/100 discoveries, **23.14 assignments per 100 guided actions**, 49.61% actions without a waypoint.

[Pairing manifest](pairing.json), [checkpoint](final_model.zip), [evaluation](evaluation-result.json), [source/config record](evaluation-campaign.json), [instruction audit](navigation-audit.json).

Both saved pairings use identical QA-50 weights and matched seeds 530000-530099. Model inputs: local-waypoint-v1. Preserve the source files together: the coordinator relies on its matching sensor, grid and route-planner code. This folder is an archive; selecting it does not automatically copy code into Assets or replace a demo ONNX model. Runners still require an explicit config and checkpoint path. The manifest records source hashes and the original evaluation location. Apply a snapshot only with no active Unity/training session and after preserving current work.

These results are historical, from reused diagnostic layouts. No new evaluation or training was run to save this pairing. Navigator 2 is retained as the alternative; its source is not active.
