# Particle and procedural VFX completion checkpoint

Base: 0516bec450de864739bcfb17208bdf2fdb8b207e.
The five related specifications in docs/queued_requirements.json were reviewed. They include universal particle emitters, particle physics, procedural effects, VFX graphs, and rendering/baking. Their existing status is partially verified, with many individual requirements not audited; do not change these labels without corresponding evidence.

## Implemented in this branch
- Native GPU emitter editing: independent capacity/rate (approximate native emission ratio), deterministic explicit seed, lifetime/speed/size/spawn variation, spin/rotation, radial/tangential accelerations, planar orbit, directional force/mass, line and cylinder emission and editable extents/axis, finite parameter handling and collision size.
- Appearance edits invalidate paused GPU replay; corrected the lightning target radius control. Existing serialized shape/recipe indices preserved.
- Improved fire/smoke/spark/weather recipe variation and added editable energy beam/orb/vortex and disintegration particle recipes. The disintegration presets emit particles from an assigned static mesh or 2D region; they do not yet dissolve the source mesh.
- Optional CPU fixed-step collision backend with swept motion, bounce/friction, hide and stick responses, stable absolute spawn identities, bounded particle/trail arrays, actual trajectory history, scene graph cue timing, 2D/3D batched rendering, and editable collision masks. Cap: 128 per emitter, 512 per actor, 8 s max lifetime, 12 trail sections. GPU remains default. CPU currently uses the evaluated scene collision snapshot, not historical moving-collider poses; native viewport 2D/3D queries are center rays, while the Kiwi timeline collision world supports a swept sphere. CPU particles follow the actor; historical world-space birth transforms are not implemented. Current-snapshot weather wind is wired into both 2D/3D CPU motion. Appearance edits reuse existing simulation arrays and geometry when possible. Native GPU sub-emission, flipbooks and custom trail textures are not implemented on CPU.
- Non-unit and source-offset clips use timeline-sampled particle playback rather than unmodified engine wall-clock simulation; native GPU replay remains bounded and approximate for long histories.
- Regression scene tests both dimensions and CPU collision, replay, expiry, recipe availability. Dedicated GitHub Actions workflow compiles serially, runs compatibility and Forward+ regressions sequentially, and retains logs without application export.

## Outstanding acceptance
- Full dynamic CPU/hybrid coupling into the historical timeline physics solver, physical particle-to-particle contact, two-way event/impulse exchange, deforming/skinned mesh emission and per-particle event payloads remain open.
- True progressive synchronized source-mesh disintegration, persistent lightning damage, production-quality volumetric fire/smoke, general overlapping GPU burst instances, full GPU/CPU simulation state baking and complete renderer/preset performance matrix remain open.
- Build and runtime results must be checked against the branch's Actions run. Existing requirements are not marked complete by this checkpoint.
