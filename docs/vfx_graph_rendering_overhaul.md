# Graph and advanced rendering follow-up (2026-12-12)

Base: verified particle-overhaul checkpoint ff0876aa5c585e826c8783aaf3ef5b9a69318f4e; this branch includes its CPU motion/history baking, collision/death/spawn routes, native 2D/3D visuals, fog integration and sprite baking. It is not based on the older graph on main.

## Checkpoint 1 — typed per-event calculations

- New Event Value, Event Math, Event Branch and Event Number reroute nodes use a distinct typed dynamic scalar port. Event metrics include energy, measured impact speed, occurrence/repetition, source time, position, normal, velocity and deterministic seeded random.
- Event Math offers the existing scalar operations, comparisons and explicit missing-data fallback. Event Branch evaluates each occurrence, with distinct true and false routes. Missing payloads emit neither branch unless explicitly given a fallback.
- Emit's new per-event amount input multiplies authored emission, energy mapping and seeded variation. Both active-window selection and overlapping wave/particle windows use the same evaluation. A later rejected or zero-level repetition cannot hide an earlier active repetition.
- The compiled schedule stores validated scalar programs and branch conditions; edits to their authored dependencies invalidate the bake while existing graphs without these nodes retain their version-2 schedule format. Evaluation uses bounded register storage without Godot object allocation.
- Native C# regression fixtures exercise typed connections, per-event branches, missing speed, overlap, bake rewind, cache invalidation, malformed programs and zero-amount repeat fallback. The existing VFX workflow runs the fixtures in Compatibility and Forward+ without exports, with one MSBuild worker and two software-render threads.

## Scope and remaining acceptance

The queued graph and rendering specifications contain 377 and 354 requirement entries respectively. This is an incremental checkpoint, not a claim that all acceptance criteria are verified. Dynamic scalars work within a graph and its internal linked graph schedules; exposed dynamic scalar subgraph ports, arbitrary vector/color/resource payloads, stateful event counters/cooldowns, fully general GPU event graphs, renderer-specific appearance quality, and end-to-end render validation remain to be audited. Existing CPU and GPU backend limits remain in force.

## Checkpoint 2 — CPU rendering, reusable appearance and secondary routing

- CPU 2D and 3D billboard flipbooks sample actual reconstructed particle age, preserving once/loop/ping-pong, column-major and padded atlas regions, non-square aspect and pivot. Shared shader variants and one material per emitter avoid per-particle resource allocation. Native GPU 2D sheets remain unchanged; native GPU 3D sheets remain unsupported.
- CPU ribbon and tube segments now interpolate endpoint age for continuous taper and tint; texture coordinates run along normalized trail age, with editable repeat counts and texture selection in both dimensions. Additive blending, scene lighting for 3D and optional spatial depth fade use the same shared shader strategy. CPU custom trail materials and ribbon-profile variants remain unsupported.
- Appearance-only presets patch the selected emitter and its relevant keyframes in one undoable edit, preserving motion, graph and unrelated tracks. New presets exclude scene-dependent CPU motion bake payloads. Appearance field classification is shared with CPU reconstruction and bake dependency code.
- Bounded newest-first secondary birth retention considers every incoming snapshot CPU route instead of starving later routes when an earlier route fills the budget. Invalid external births are filtered before capacity selection. The 512-birth and 24-route limits remain. Historical CPU and GPU routing are unchanged.
- New regression checks cover the bounded event heap, appearance patch rejection/preservation, ping-pong/column-major indexing and rendered 2D/3D flipbook color sequencing. Full renderer execution is required before considering these changes verified.

## Checkpoint 3 — dynamic vector/color data and linked graph interfaces

- Per-event scalar programs can be exposed as linked graph inputs and outputs, converted explicitly from static numbers, and imported into downstream arithmetic without runtime object allocations. Nested event-random nodes use a stable instance path salt; imported programs retain their upstream seed identity.
- Typed dynamic Vector3 and RGBA programs combine/split scalar expressions, connect through linked inputs/outputs, and drive event offsets, tint and world heading for latest-window and overlapping-wave consumers. Missing tuple components preserve the existing authored value rather than inject NaN. Vector components are bounded to ±100000; RGB to 0–8 and alpha to 0–1. Bytecode and tuple instruction limits remain bounded.
- Graph assets, paste validation, editor ports, node library, monitor and authored signatures recognize the additional types. Bake stores their validated programs, and new tests exercise linked asset save/load, per-event math composition, mismatched port rejection, offset/tint/heading, wave windows, rewind and source edit invalidation.
- Stateful cross-source event queues, general actor/resource/transform payloads and arbitrary GPU event graphs still require separate implementation; this checkpoint is not full specification acceptance.

## Checkpoint 4 — deterministic stateful event flow

- Once, Cooldown, Counter and rolling Rate Limit nodes share chronological state across merged event sources. Duplicate source identities count once. Downstream delays and repeats preserve the gate decision made at the upstream occurrence; probability and event-branch conditions likewise evaluate at their own stage, not again at a downstream timestamp.
- Stateful gate schedules reconstruct from authoritative scene events on each evaluation, without persistent mutable playback state. Limits: 64 state plans, 512 input routes, 4096 candidate arrivals per plan and 16384 across a query. Budget exhaustion suppresses a gate and warns instead of allocating indefinitely. Exact results require a complete upstream event history; truncated provider histories and very high event rates remain limitations.
- Version-3 bakes store shared state plans, backward-only plan references, and the timing stages of conditions and probability gates. Version-2 cached schedules are rebuilt from authored graphs. Regression fixtures cover unsorted/duplicate merged source events, once with downstream repeats, cooldown, counters, rate limiting, reverse seeks and invalidation.

## Checkpoint 5 — GPU spatial flipbooks and CPU trail materials

- Native GPU 3D emitters can use padded, column-major, once/loop/ping-pong sprite assets. A shared spatial billboard shader preserves particle scale and rotation and samples the process-material animation phase. Lit/unlit, additive/mix and soft depth fade are supported. Sprite sheets take precedence over native trail meshes (CPU sheets retain history trails).
- CPU 3D history trails support camera-facing, flat and crossed ribbons. The crossed profile uses one shared two-plane mesh and the existing batched instance budget. StandardMaterial3D trail assets contribute albedo texture/tint, UV transform, roughness, metallic and emission without modifying their source; arbitrary custom shaders and additional PBR textures are not imported.
- New fixtures exercise GPU 3D sprite bake pixels, crossed geometry and material parameter transfer. Renderer verification pending.

## Checkpoint 6 — linked appearance variants

- Static appearance presets can be linked to an emitter instead of copied. Source updates affect compatible instances, while edited style fields are sparse local overrides and local timeline keyframes take precedence. Make Unique freezes the currently resolved style; resetting overrides restores inheritance. Saving a linked variant stores only overrides and a base path. Source traversal is limited to eight levels with cycle validation and a bounded 32-resource cache. A missing dependency uses the authored snapshot instead of destroying the effect.
- Style resolution precedes timeline sampling, and CPU motion fingerprints exclude the link metadata. Copying an animated preset still imports its keyframes; linked preset sources must be static. Existing actor-local animation is retained when linking. Regression fixtures exercise save/load, source edits, per-instance overrides, sampled values, missing-source fallback and detachment. Runtime tests pending.

## Main integration

Integrated main 9360840e5cccc01960ac6d53acead1407df604d5 without replacing the development branch's particle/VFX implementation. The only overlapping file was the wave regression fixture; retained the main version's expanded contact/cache/undo checks plus the earlier development sample. Combined regression tests pending.

## Checkpoint 7 — mixed secondary effect workflows

- Snapshot CPU spawn, death, collision and interval events can drive terminal native GPU single-burst emitters, including native 2D positions and 3D world positions. Child delay and bounded per-event amount are retained; at most five recent burst instances per target share the existing GPU particle/node budget. Rewind removes future bursts and recreates stable seeds. Native GPU readback and GPU-origin CPU events are not fabricated. Mixed inherited velocity and downstream GPU chains are not supported by this bridge.
- An explicit, undoable CPU graph-route conversion changes GPU members of connected components to the compatible CPU backend for authoritative event data and baking. It preserves authored settings (CPU caps apply); components already mixing historical and snapshot CPU backends require manual selection. Compatibility renderer can now create the secondary node in the palette. Runtime tests pending.

## Checkpoint 8 — stylized VFX appearance

- Added editable cel-puff, anime energy, painterly smoke, pixel-grid and faceted geometry render styles for existing emitters, including 2D and 3D CPU/GPU billboards. Shapes, opacity, edge treatment, banded shading, brush-like variation, grid sampling, outline and emission are rendered by shared C#-authored shader variants, without per-particle resources or wall-clock animation. Faceted 3D uses a shared flat-normal octahedron mesh. Sheet assets retain precedence and CPU history trails remain independent.
- New style fields are included in the appearance preset and excluded from CPU motion dependency fingerprints. Native GPU draw-representation changes may require bounded replay. Pixel-grid style is procedural, not a full screen-space pixel-perfect compositor; custom arbitrary particle draw shaders are still not covered.
- Added silhouette pixel tests and geometry/cache checks. Also corrected mixed-route world/local coordinate restoration to avoid repeatedly changing the GPU emitter's coordinate mode.

### Typed scene and emitter references / event transforms
- Actor-reference and emitter-reference nodes, including typed reroutes, bind scene triggers, emission targets and both sides of secondary routes. Missing wired references do not fall back to unrelated emitters. Existing authored ID fields and graph rebinding are retained.
- Transform Event Vector compiles the connected affine transform into bounded scalar bytecode for per-occurrence offsets or directions, with translation omitted for directions and singular inverses rejected. Baked and live evaluation use the same program. Regression tests cover routing, type rejection, bake invalidation and affine calculations.

### Typed VFX graph resources
- A reusable graph-resource reference and resource reroute can drive the linked graph call's source port. Graph compilation, native/CPU secondary link collection, cycle validation, bake signatures and the editor all resolve the same wired path. Wired missing resources suppress the call rather than silently using a fallback. The UI retains call-specific binding maps and shows the resolved source. Material, audio and arbitrary resource operations remain separate from this typed graph-resource path.

### Per-event response curves and range mapping
- Added typed Evaluate Event Curve and Remap Event Value nodes, usable with impact speed/energy, random values, event numbers, and linked scalar subgraph outputs. Remap accepts independently wired endpoints and optional clamping. The curve compiles a 16-segment sampled response to bounded scalar arithmetic; no Godot curve objects or per-event allocations are required for evaluation. It is a piecewise-linear approximation of authored tangents, not an exact cubic evaluator. Degenerate ranges and missing payloads fail closed. The existing bake format stores the generated arithmetic and signatures include curve points/tangents and remap settings. Added checks for nonlinear response, clamping, missing data, reverse playback, degenerate ranges and in-place curve edits. Runtime verification pending.

### Artist-directed sprite capture
- Added capture center controls for 2D canvas and 3D orthographic sprite bakes, editable 3D yaw/elevation and normalized playback pivot. The framing stays fixed throughout a capture and the pivot is stored in the reusable sprite resource. Old callers retain the previous default view. Finite-value validation runs before viewport or atlas allocation; the existing 120-frame/32 MiB limits are unchanged. Added camera/framing and invalid-input checks plus saved pivot/nonzero start metadata assertions. This is an isolated sprite-sheet capture, not a scene render or application export. Runtime verification pending.

### Linked random stream isolation
- Amount, tint, offset and cone randomization now use the same stable call-path seed scope as dynamic Event Value randomness. Probability gate seeds also delimit the call path consistently. Two calls to the same subgraph at the same time produce independent streams while consumers of the same upstream random node continue sharing that node's seed. Root graph streams are unchanged. Linked graph bake signatures include a revision marker so old cached streams cannot silently disagree with live execution. Added a saved linked-asset fixture comparing four channels and baked reverse samples. Runtime verification pending.

### Trail PBR material textures
CPU spatial ribbon, crossed-ribbon and tube trails now retain compatible authored roughness, metallic, normal, ambient-occlusion and emission textures, packed channel selection, specular, normal strength, AO light affect and emission mixing in their shared age-based UV shader. Sprite sheets keep the lighter existing shader. UV2-dependent maps are not interpreted as UV1; arbitrary custom shaders and triplanar/refraction features are still outside this material adapter. Added material transfer and reset regressions. Runtime verification pending.

### Per-event vector and color calculations
- Added event-vector arithmetic (component operations, cross product, normalization, scaling, interpolation, projection, reflection, slide and rounding), vector measurements (including angle), and per-event RGBA arithmetic. Typed operands can be generated by scene metrics, random nodes, and subgraphs; scale/mix factors are dynamic scalar ports. Existing scalar bytecode is imported once per output component and evaluated without per-event allocations; existing tuple and scalar instruction ceilings apply. Missing and degenerate operands remain missing. New nodes are included in the palette, port validation and bake signatures. Added live impact-driven arithmetic, bake rewind, edit invalidation, type safety and zero-vector regression cases. Exact-head runtime verification is required. This does not add GPU particle readback or arbitrary per-particle shader graph execution.

### Flexible visual baking and atomic outputs
- Isolated particle capture now supports rectangular frames, authored atlas columns/padding/order, optional perspective framing, 2x alpha-aware supersampling, explicit premultiplied-to-straight alpha conversion, and streamed transparent PNG sequences with frame timing/pivot manifest. A PNG sequence publishes only after every frame and metadata are complete; an existing sequence folder is never overwritten. No atlas is allocated for a PNG sequence. The sprite atlas remains bounded to 32 MiB and the temporary render surface to 1024x1024. CPU motion cache saves now stage to a sibling file and atomically replace only after successful serialization. Added validation, synthetic alpha-edge, actual rectangular sprite/PNG capture, overwrite rejection and cancellation checks. Fixed-camera isolated capture remains distinct from scene rendering and native GPU state caching; output is RGBA8, not HDR/EXR. Exact-head runtime verification required.

### Per-event value routing

Added numeric/vector/color selection with explicit missing-value behavior, static vector and color conversion, and event-position RGBA gradient evaluation. Gradient channels compile to bounded 65-sample tables (linear interpolation, including approximate nonlinear/step gradients; RGB capped at 8, alpha at 1). Select instructions relocate all three register references when composed or baked; malformed references are rejected. The new regression covers independent impact values, converted vectors/colors, HDR gradients, missing branches, reverse baked seeking and gradient edit invalidation.

### Preset dependency review
- Added an on-demand audit of direct emitter assets, graph resource references, linked appearance sources, animation keyframes and scene bindings. It reports missing, external, embedded and unbound references, with a 256-reference cap; it does not load all texture payloads or recursively inspect arbitrary imported resource internals. A load dialog allows validated same-type replacement in an independent copy, including matching animated paths, without rewriting the saved preset. Linked-source loads are read-only in this dialog. Scene references remain editable in their existing emitter/graph controls. Added direct audit, invalid replacement, type isolation and source preservation fixtures. Exact-head runtime verification required.

### Multi-layer CPU motion baking
- Added a native stack manifest containing independent fixed-step CPU caches, their common scene interval and dependency signature, and each layer's actual evaluation mode. The bake samples the timeline once per frame for all captured layers, sharing the existing 8 MiB payload limit and retaining the other evaluators (native GPU replay, procedural waves/lightning, historical group physics, event schedules). Saved manifests can be reattached in one edit only to the matching actor and unchanged simulation. Whole-manifest validation rejects malformed or stale members before modifying any layer; per-frame offset validation also rejects malformed ranges safely. The capture rejects animated backend/type switches. Added native save/reload, attachment, independent pose/rewind and malformed-layout regression fixtures. This is not a unified GPU/volume state cache; those evaluators remain independent. Exact-head runtime verification required.
