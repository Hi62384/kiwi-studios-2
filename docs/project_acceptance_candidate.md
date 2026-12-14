# Integrated acceptance candidate

The final integration branch contains all previously merged subsystem checkpoints, the verified fog correction, and the binary image drop enhancement. This file is the explicit trigger for a full acceptance rerun after targeted corrections are ready; update it only when a new combined candidate needs verification. The same revision must pass all required jobs. No test claims are made before GitHub reports their actual results.

Outstanding: requirement-specific completeness, documented approximation/feature limitations, real-device and Windows testing, and production-scale visual and footage acceptance. Automated integration is necessary, not sufficient, for final delivery.

## First integration result

Run 49241392138 on bb09c95 passed 18 of 19 workflows. The terrain workflow passed 10 targeted, 58/59 broader Compatibility, and 11 Forward+ invocations; world_terrain_field_test reported a dynamic C# BuildingFoundation script load failure. The independent newer modeling run 49242300406 failed compilation (three CS1674 errors on typed Godot arrays). The next checkpoint replaces those invalid disposal declarations and invokes the foundation operations directly through the typed C# wrapper. Exact-head verification remains mandatory.

## Corrected combined candidate

- Replaced invalid disposal declarations on typed Godot collections and dynamic BuildingFoundation dispatch with typed C# calls.
- Native world snapshots avoid unnecessary packed-array roundtrips, retain at most 32 MiB of sample buffers in the reusable cache, check terrain revision/identity and transforms, and reject non-finite/out-of-range inputs. Active workers keep their immutable snapshots when cache entries are evicted.
- Live retopology supports native soft and rigid bindings plus unchanged unbound imported geometry with authored blend weights. Bone, attachment and shape dependencies invalidate the fit. Unsupported arbitrary imported skin or modifier-driven shape evaluation is not claimed.
- Deterministic bounded alternating-path quad pairing improves coverage without bypassing existing seam, normal, material and convexity checks. General arbitrary topology quadrangulation remains a bounded approximation.
- The three changed subsystem workflows (Clipboard, modeling, terrain) gate the remaining 16 workflows, so a failed targeted suite does not waste resources executing the entire matrix. Existing tests are retained. The new integrated run is required before claiming exact-head acceptance.
