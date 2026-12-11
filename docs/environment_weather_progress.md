# Environmental weather implementation checkpoint

Scope: advanced environmental systems specification in `queued_requirements.json`. The existing environment and terrain systems remain the foundation; this work does not replace them.

- Reconstruct surface weather history from scene-time climate schedules and actor clip animation, including reverse and retimed clips. Wetness, snow and puddles share one bounded cache.
- Resolve snowmelt transients before long drying intervals; route meltwater into surface wetness and puddles.
- Respect exact surface exposure rays separately from coarse precipitation occlusion. Detect primitive collider edits at fixed timeline time.
- Limit terrain and road puddle patches to 24 each; enforce maximum water depth in world units.
- Add opt-in environment asset wetness/slope-filtered snow, preserving authored material overrides.
- Sample local precipitation wind on a shared 27-vector field, applying regional wind overrides, shelter wakes and terrain/building/canopy influences without per-particle climate queries. Deflection is deterministic and bounded rather than a full fluid simulation.
- Add optional advancing calendar, manual sun angles and time speed controls. Preserve scheduled weather transitions under intensity overrides; couple sunlight and fog to clouds, dust and visibility.
- Source regression coverage: accumulation history, atmospheric transitions, calendar overrides, wind interpolation, narrow-roof occlusion, collider editing, object material restoration, climate and inspector, environment and timeline integration, compatibility and Forward+ renderers. CI uses one MSBuild worker and sequential scenes; no application export.

The second implementation checkpoint (f6714de) passed the C# build and Godot import on GitHub Actions. Native regression coverage of this expanded checkpoint is pending. These changes are not a claim that all queued requirements are verified. Remaining approximations: bounded history sampling on very long scenes; historical exposure uses current geometry; no full precipitation fluid transport, arbitrary-shader wetting, or verified performance benchmark. Object surface overlays and terrain/road responses require native scene verification.

## Follow-up checkpoint

The preceding checkpoint (36e4e1a) built and imported, passed 3/3 targeted and 5/5 Forward+ scenes, and passed 9/10 GL integration scenes. The runtime fixture passed assertions but reported seven leaked Jolt shape RIDs at process exit. The follow-up skips repeated terrain shape resource reads in weather collision signatures and explicitly releases fixture collision shapes before retiring worlds, with physics-frame synchronization. The runner still treats engine errors as failures.

Added an editable scene-time moving precipitation shelter (position interpolation and historical coverage); terrain paint/biome shader wetness and slope-aware snow; optional world-unit visual snow shell thickness on generated roofs and assets. New regression coverage checks moving shelter history and deterministic rewind. These additions require fresh native verification. Live arbitrary moving/deforming physics geometry still uses current collider exposure, not a recorded historical transport simulation. Snow shells do not alter collision geometry.
