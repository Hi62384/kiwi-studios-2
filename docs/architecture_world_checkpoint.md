# Architecture and world checkpoint (2026-12-10)

Scope: architecture and world entries in docs/queued_requirements.json, plus the existing architecture/world progress documents and C# regression scenes. The queued requirements refer to original attachments rather than embedding their entire text.

## Implementation

- Constrained automatic polygon room layouts for consistent simple footprints, preserving authored perimeter walls/openings and validating shared doors and area coverage. Reject unsupported geometry instead of silently changing the footprint.
- Editable four-ramp, bidirectional diamond-style interchange for two straight authored grade-separated roads, with explicit shared junctions, source families, bounded grades, terrain/water/protected-footprint checks, and support clearances. The planner is intentionally not an arbitrary curved or multilevel freeway solver.
- Preserve linear terrain-fitted roads in generation, placement and grading; bounded linear resampling.
- Existing structure placement masks now cover projected upper-storey extensions (conservative convex hull for extensions); road diagnostics report conflicts with moved/independent structures.
- Preserve additional architectural template finish settings for city buildings.
- Bound building worker count including cancelled jobs; add distance hysteresis and stable selection; invalidate stale cached collision settings.
- Cull only irrelevant scatter mask index entries at generation time, using the actual region and margin. Keep all editable masks in the source.

## Verification

Native tests added to architecture layout, building streaming, world crossings and occupancy fixtures. The branch workflow compiles with one MSBuild worker, imports the project and runs targeted then broader sequential Godot regression scenes. No application export. Passing status is not asserted until GitHub Actions completes.

## Remaining acceptance limitations

General curved/complex interchanges and lane-level merges, arbitrary room partitioning, precise nonconvex upper-floor occupancy volumes, full collision checks across all 3D assets, and actual production-scale performance/visual acceptance still need validation. The cache budget does not cap all live full-physics geometry. Original requirement attachments should be reviewed for additional acceptance criteria.

## Continuation checkpoint

The previous run failed compilation at the typed Godot array disposal in polygon layouts. The disposal has been removed. Additional changes: polygon-footprint gable/shed roofs with welded ridge topology, approximate bounded nonrectangular hip roofs, round window cutouts and separate panes/frames, opening validation, exterior windows for irregular layouts, four-way roundabout conversion, adjustable grid frontage lots, opt-in room layouts with a corridor stair core, and automatic localized world quality findings. The CI workflow now includes targeted GL and Forward+ checks. Runtime acceptance remains pending. The full requirement text is present in the requirements array of queued_requirements.json (567 entries across both specifications); the earlier statement about unavailable detailed requirements was incorrect. Do not mark those entries verified solely on implementation or a scheduled run.

## Scalability and authoring safeguards (December 10)

- Spatially indexed millimetre-scale road nodes and region-crossing candidates; deterministic hit ordering and unique snapped labels; bounded region and road sampling, cumulative distances.
- Refuse impossible region grids before allocation; locked-region changes now inspect both old and proposed road footprints, including sampled curves, widths and node edits, plus moved settlement/forest/prop bounds.
- Reuse unchanged native road section geometry through the existing bounded architecture mesh cache, keeping editable copies independent; binary-search lane-marking path slices.
- Roundabout planning validates the retained road approaches against terrain and grade, not merely the central ring.
- Added native road network and crossing regression assertions. These follow the first successful targeted build/tests; latest revision still requires CI verification. No export performed.


## Remaining-work implementation (December 10)

Baseline verification at 567bac35144a796072c72d60508fec54620efd38: build/import passed; 55/56 regression scenes passed across GL Compatibility and Forward+. The only failure was architecture_scale_test: its four assertions passed but Godot reported exhaustion of its 4096 shader-instance allocation slots. The fixture generated 725 components, 12,674 vertices, 9,523 faces, 96 windows and 690 compound collision solids. See Actions run 48692737209.

- Migrate Kiwi weather response to shared ordinary-uniform material variants. Dry architecture no longer allocates per-instance weather data; wetted surfaces share by source/response, synchronize live parameters and release overrides on drying. Existing authored shader resources remain intact.
- Curved and stacked two-road diamond conversion retains sampled road paths as editable bounded source segments, uses graded curved ramps, checks swept width/height separation and reserves bridge support clearances. Unsupported or unsafe cases are rejected rather than silently built.
- Orthogonal branching corridor layout supports concave footprints with multiple wings, preserves authored perimeter openings and partitions rooms only with usable corridor adjacency. Room names and relative sizes are exposed in the inspector.
- World diagnostics check overlapping road widths, occupied driving/bore volumes against structure height ranges, overlapping structure reservations and actual generated bridge support boxes. These are bounded conservative broad-phase diagnostics, not exact mesh-to-mesh physical contact proofs; elevated envelopes and tilted roofs may intentionally overestimate occupancy.
- Mixed-world native benchmark: four settlements on a 1024 m square, 128+ lazy buildings, four vegetation layers, roads, 64 regions, camera travel and return, measured process working/peak memory, Godot allocations, generation/upload/travel/frame time, rendered primitives and building cache/active count. CI runs it with both renderers. It is not a claim of a universal FPS or RAM limit on production hardware.
- Focused GL and Forward+ tests cover the scale regression, new layout/interchange/occupancy scenarios, and the material/weather systems affected by the fix.

Latest implementation is awaiting a new complete CI run. No application export. Scope limitations: the interchange tool remains a constrained two-road diamond, not a general lane-level freeway network solver; the branching layout solver is bounded and orthogonal, not an arbitrary room-packing solver; collision reporting uses conservative envelopes and bounded scans. The queued requirements are not marked fully verified before actual acceptance evidence.


## Implementation follow-through

- Corrected all three CS1061 compilation errors (Godot Rect2 area is calculated from Size.X * Size.Y).
- Added a swept, closed tunnel arch shell along the actual buried intervals, sharing the excavation's road sampling and portal frames. It preserves the open driving passage and native editable mesh and collision pipeline.
- Added directed per-lane offsets, links and merge/turn metadata to road graphs. This is a navigation-ready graph, not a traffic simulation. One-way roads expose only the allowed direction.
- Extended polygon layouts with clipped cross, T, L, and diagonal corridor candidates for arbitrary simple outlines; shared partition logic checks usable door boundaries, polygon coverage, overlapping rooms and validates the full candidate before applying it.
- Added an opt-in native mesh-contact diagnostic with a bounded triangle BVH, separating-axis tests including coplanar contacts, and closed-solid containment tests. It excludes intentional same-assembly contacts, road-road junctions, and reports incomplete scans for streamed shells, modifiers/rigs/growth, or budget exhaustion. This is a geometric contact test, not a building-code or physics-engine penetration-depth guarantee.
- Added targeted regressions for tunnel lining geometry, lane connectivity, nonorthogonal layouts, mesh containment and coplanar false positives.

The original acceptance criteria call for simple automatic layouts, editable complex manual plans, valid intersections and grade-separated roads, native collision and bounded memory; they do not require unrestricted mathematical solving of arbitrary freeway layouts or arbitrary room packing. The new features remain bounded and reject unsupported combinations. Full native regression verification is still required; no export or merge performed.


## Mixed-world regression follow-up

Run 48724133303 compiled and imported successfully. 62/64 scenes passed; both failures were the same native mixed-world benchmark (144 buildings, 1,536 vegetation placements), which exceeded the initial 45-second readiness deadline and exhausted Compatibility's instance-uniform capacity. The eight-storey architecture test passed.

- Native foliage scatter render copies now encode regional wind vector, wrapped gust phase and season in MultiMesh custom data, rather than consuming per-geometry shader uniform slots. Ordinary authored tree shaders and single-instance foliage controls remain intact. Runtime wind/season changes and timeline rewind are covered by native tests.
- Large progressive worlds with at least 256 generated road parts use actual transformed road mesh bounds and the existing authored render distance to defer distant road mesh/collider uploads, with a preload margin and hysteresis. Camera travel releases old geometry; the full-physics readiness path reinstalls every visible authored road part. The document and stable IDs are retained.
- Native upload queues avoid copying all pending dictionary keys per upload. Prepared native LOD resources are reused instead of simplified a second time.
- The mixed-world fixture keeps its original 45-second readiness limit and all authored populations; checks now include full 1,536 scatter placements, no foliage instance uniforms, active road counts and readiness diagnostics. Separate 260-road fixture checks camera travel, full collision readiness and unchanged authored resources.
- Tests are queued together, with the failing mixed-world fixture run first. No renderer buffer-size increase, reduction in scene population, export or merge.

## Upload scheduling follow-up

Preserve the already-published scatter climate and road streaming changes. Large-world native upload budgets adapt to slow frames (at most four times the requested baseline, normally capped at 16 ms); strict small-scene and explicit sub-millisecond budgets are unchanged. Avoid copying an entire static generated road mesh through an empty modifier stack, traversing static standard-material road nodes for timeline uniforms, and building unused fallback collision face arrays. Detailed building uploads share a bounded fraction of the frame budget. No reduction to benchmark population, readiness deadline, collision scope, or shader-buffer size. Native verification required.

## December 11 regression repair

Run 48840620502 at 06e595706b3eea8301a5b817daf168d43662a16a built/imported successfully; 62/66 regression executions passed. Both renderers failed mixed-world readiness (1,001–1,177 pending assets after the 45-second readiness window) and the procedural slate assertion, which expected the original material identity even while correctly rendering a shared wet shader variant. The subsequent upload optimization checkpoint was not tested by that run.

- Large progressive-world native upload budgets now use measured wall-clock frame intervals as well as engine delta, allowing bounded batches up to 192 ms only on severely slow large-world frames. Normal 60 Hz and explicitly tiny/manual budgets are unchanged. Building detail gets a bounded separate share; static road uploads reuse native render helpers and no longer reset unrelated forest climate targets.
- The slate regression now verifies real pixel darkening, one shared variant for two roofs, unchanged authored shader/parameters, and exact restoration of both authored material references and dry appearance.
- No change to the mixed-world population, render distance, 45-second readiness limit, collision requirements or cache cap. Native CI is required to confirm the throughput fix and shared material regression.

## Shared wet-material repair (December 11)

Run 48845029314 at a4d008bbfc65555cdd51acad68d19f0f9e62fc8f passed compilation/import, all 11 targeted regressions and 64/66 total executions. Both mixed-world renderer runs finished initial readiness with zero pending assets (15.76 and 25.17 seconds), and camera travel/return passed. Only environment_runtime_test failed in both renderers, at the composite wet-slate assertion. Pixel darkening itself succeeded.

Godot 4.6.1's Resource::_duplicate calls get_property_list; ShaderMaterial::_get_property_list inserts previously unset uniforms into the original material's parameter cache. The original wetness value can therefore change from Nil to an explicit Vector3 default without an authored edit. The wet variant now creates a separate ShaderMaterial referencing the original shader, copies metadata (excluding the weak timeline binding), rendering settings and actual shader values without enumerating the source material's dynamic properties. The live uniform comparison uses semantic values, not Variant storage-wrapper equality; the initial timeline clock is seeded from the source. Native tests independently verify pixel darkening, exact shader identity, shared variant identity, an unchanged unset source uniform, response magnitude, live authored edits and exact dry restoration. No mixed-world limits changed. New native verification is required before merge.

## Verified architecture checkpoint and integration with main

Actions run 48915331364 at cc073beaed8eb157365861735d2b727da43b565c passed all 66 executions (11/11 targeted, 41/41 broader Compatibility and 14/14 Forward+), build and import. Mixed-world readiness took 13.05/22.58 seconds, with zero pending uploads and four active building details on each renderer. This verification applies to that exact revision; software-renderer frame timings and process memory are not production-hardware performance guarantees.

Main advanced by 25 commits to adf381d196d1884f87fc1f3e9be21fa79ec92cab, including the environmental weather/timeline overhaul. Integrate both histories on the development branch before landing in main. Preserve main's accumulation history, animated shelter/geometry exposure, seasonal/asset wetness and water-weather runtime, custom instance uniforms, wind fields, and native physics teardown. Preserve architecture's bounded streaming, foliage custom data, and shared procedural wet material. Reconcile material-wide and per-surface overrides, keeping custom/terrain instance contracts intact in timeline copies. Verify the existing architecture suite plus weather/dependency scenes sequentially with both renderers and no export. The combined revision is not yet verified.

## Vegetation integration (December 12)

Run 48919238896 at 00efd22f0693a68868f576d001a6d7ec44433eb9 passed build/import and all 87 regression executions (14 targeted, 54 broad Compatibility, 19 Forward+). The current main revision 9095208b26692d4fe067979eede017ac93f56852 independently passed its vegetation workflow 48921255590. Reconcile the three overlapping runtime files without dropping either implementation: preserve 64-bit cells, stable per-instance picking IDs, ecology bindings, new vegetation LOD and explicit full-detail options, and architecture road streaming and shader custom data. The mixed-world test also checks nonempty unique per-batch picking IDs aligned with climate instances; additional vegetation regression scenes are included in combined CI. Existing benchmark populations, deadlines, cache budgets and collision requirements remain unchanged. Parent revisions are natively verified; a new native regression run is required to verify the combined tree.
