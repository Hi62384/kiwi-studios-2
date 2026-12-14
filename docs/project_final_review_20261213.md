# Final review baseline — 2026-12-13

Baseline: `8a699dcef7bf886167899b6525c65cc11ee4e379` (main). This is an initial audit, not a completion declaration.

## Findings

- 22 task records: 18 need testing, two were working on fixes (fog and reconstruction), two had not been started in the tracker (audio/shaders and final review).
- Fog obstacle run 49164923490 passed 22 of 23 executions. Its three linked-mesh assertions failed. PR #25 was already merged despite that failed run. Candidate follow-up: PR #28 / 6e0218b55778a6be183381bd903e83febeac0dbb.
- Scene reconstruction run 49200618284 passed many workflows but failed native shape lifetime and moving-person surface coverage checks. Its checkpoint was already in main's history. Candidate follow-up: PR #29 / b51b4995c257d572b8ce61aa355fa3615bda0884.
- Audio and shader work is substantial, not unimplemented. The baseline contains 35 audio and 10 shader/material regression scene entry points; existing handoff documentation has older local checks and limitations. Its old Doppler limitation is not evidence of a current absence: C# Doppler processing exists.
- The requirements ledger contains 8,494 rows: 6,826 not audited, 135 partial, 929 verified limited, 46 verified, 546 implemented unverified, and 12 partially verified. These are historical ledger states, not a count of bugs or missing features. Reconcile with current code and exact-revision evidence instead of automatically marking them complete.

## Verification gate

The new workflow runs 33 non-private-device audio scenes, 5 Compatibility shader/material checks, 10 Forward+ shader/material checks and a representative project integration group. It uses a single MSBuild worker and sequential fresh Godot processes, software rendering, isolated preferences, a dummy audio driver, and no application packaging/export. Existing test assertions and the runner's failure detection remain intact.

Native audio capture and private-device fixtures are excluded from the cloud review: real microphone/system audio, listening quality, device latency and Windows hardware acceptance need authorized local testing. Optional provider fixtures must remain mock-only; no live billed service is requested.

Successful results at this baseline cannot certify unmerged candidate branches. Re-run the workflow on the final integrated revision; review per-system CI and requirement-specific acceptance, exercise real footage, scenes, large assets and manual workflows, and resolve every failure before marking completed. This is not an exhaustive run of all 351 scene entry points or all 8,494 requirements.

## Verification and merge update — 2026-12-13

- Scene reconstruction exact-head run 49207121163 passed all stages, including captured and continuous moving-camera evidence; PR #29 merged at 54b1c96.
- Audio, shaders and representative integration exact-head run 49207341079 passed all stages; PR #30 merged at 367c544. Real audio devices, listening quality and manual workflows remain outside this run.
- Fog run 49208020889 passed 22/23 suites, with four failed assertions in the linked mesh fixture. PR #28 remains separate until the corrected hierarchy/standalone regression passes.

- Fog exact-head run 49218810413 passed; PR #28 merged at `0534ee5`. The combined final revision still requires subsystem and manual acceptance. The final integration branch retains the original test assertions and does not export the application.

## Integrated acceptance candidate

The integrated acceptance workflow invokes all 19 maintained subsystem and review suites on the same Git revision, with the changed Clipboard workflow as the initial targeted gate. Historical baseline-only reproduction is excluded; renderer selection, real captured footage and model fixtures, scene tests and diagnostics are retained. Each runner uses its existing low-memory build and sequential scene execution. No application export or paid service calls. Passing this workflow would establish the combined automated regression result, not complete the historical specification audit or real Windows/production acceptance.
