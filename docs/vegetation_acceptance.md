# Vegetation acceptance matrix

Scope: queued_requirements.json, specification source 8d0f837c-cd46-4bae-b1bd-cf12467d7feb (264 rows). This is an implementation/coverage audit, not a blanket pass. Test names below refer to native Godot scenes under scripts/actors/tests. Latest branch results must be checked against the exact head; interrupted runs are not counted as completed.

| Case | Fixture / implementation | Acceptance qualification |
|---|---|---|
| A, B, C | natural_generator_test, natural_render_test; ModelNaturalTrees, ModelNaturalGeometry | topology, connected joints, twig attachment and native rendering; visual quality remains scene-dependent |
| D, E, F | natural_generator_test, natural_source_ui_test, natural_async_test | species, seeded geometry, crown/growth controls and actual editable topology |
| G, H, I | natural_generator_test, natural_population_test | new shrub and grass styles, blade counts, editable petal count/size/curvature; grass stress case |
| J | natural_vine_test, natural_generator_test | attached growth paths and fern geometry |
| K, L, M | natural_generator_test, natural_material_test, natural_material_scene_render_test | rock families, normals/mapping and seeded deformation; surface-fault grooves are not destructive volumetric fractures |
| N, O | natural_generator_test, natural_cave_scatter_test | logs, stalactites, stalagmites; new faceted crystals and cave columns; crystal/column render quality not independently reviewed |
| P, Q | environment_scatter_test, natural_scatter_stability_test | terrain sampling, deterministic minimum spacing and locks |
| R, S, T | terrain_biomes_test, terrain_cave_biomes_test, environment_scatter_test, environment_inline_scatter_test | blended biome suitability, species-specific climate/ground/light/roughness ranges, habitat-driven structural forms and proportional growth; ecology is an authored approximation, not biological simulation |
| U, V, W | environment_scatter_test, natural_scatter_stability_test, environment_scatter_inspector_test | density brushes, existing binary masks, restore, stable identities, authored locks, terrain edits |
| X | natural_cluster_test | stable grouped source geometry and editable children; independent per-species scatter rules support mixed populations |
| Y | natural_workspace_test, natural_source_ui_test, model_scene_integration_test | editable procedural and converted source models |
| Z | natural_lod_collision_test, natural_foliage_lod_test, natural_population_test | complete foliage-group reductions and all-blade ribbon LOD; explicit reduced-mesh reference verifies visible clumps |
| AA | natural_forest_test, natural_population_test, world_forests_test | mixed 2,560-instance woodland and 20,000 clumps; one-worker bounded stress cases, not a million-instance benchmark |
| AB | natural_lod_collision_test, environment_runtime_test | wood/rock collision and actor compatibility; full dynamic forest simulation is outside scope |
| AC, AD | environment_scene_integration_test, natural_forest_test, environment_save_workflow_test, environment_portability_test | scene integration, persistence and deterministic reopen |
| AE, AF | natural_async_test, natural_source_ui_test, environment_scatter_test, natural_scatter_stability_test | gesture history, parameter changes, placement edits and reproducibility |
| AG | terrain_large_world_test, terrain_lod_test, natural_scatter_picking_test | chunk/LOD regression and checked long cluster coordinates; exhaustive boundary visuals not established |
| AH | natural_forest_test, natural_population_test, natural_cache_test, natural_foliage_lod_test | native timing, tracked CPU memory, batch and primitive counts; not a peak OS/GPU memory profile |
| AI | vegetation-regression.yml targeted, comprehensive and Forward+ runs | broad existing native regression suite; no app export |

## Remaining limits

The follow-up adds automatic seeded structural variant pools for reusable single-component natural models, using ordinary embedded editable palette assets and conserving total source weight. Pools are bounded to 19 additional models and a combined geometry budget; the workflow is not a per-instance unique geometry generator. The variant fixture passed in Compatibility and Forward+ on e6705e07 (run 48702833630). Terrain/cave, brush and explicit path anchors are supported. The follow-up adds seeded jittered grids and area-weighted snapshots of compatible inline mesh components (within a terrain-backed layer); snapshots require explicit recapture when the original mesh changes. Grid and mesh fixtures passed in the same run. Grass now has conservative ribbon-segment LODs retaining every blade's root/tip, with native instanced render checks. Tree/grass LOD uses Godot's native index selection, not a fully continuous crossfade/impostor system. Full soil biology, direct biological growth simulation, human visual acceptance and production-scale million-instance performance are not verified. The new visual fixture renders every natural source starter plus four extreme tree settings sequentially, writes actual contact sheets with an index and reports measured generation, topology payload, frame capture and process peak working set. Run 48920360521 rendered all 45 then-registered source/extreme cases in both renderers. New organic sources require a repeat. Human aesthetic review remains separate from pixel/topology checks. The new bounded scatter diagnostics display sampled actual habitat and density evaluations, root positions, surface normals, masks, mesh-part bounds, batch range/LOD state, counts/seeds and actual collision triangles. Structural pools now optionally generate distinct dry/exposed, humid/sheltered and balanced tree forms, with humidity/slope-driven within-family selection and editable influence. This is an authored proxy, not wind/soil simulation. Independent species selection is preserved by grouping at the original palette slot. Native per-instance GPU LOD index selection is not exposed by Godot; the batch display reports native LOD configuration and distance-range candidates, not fabricated exact LOD levels. New diagnostics passed their targeted checks in both renderers on 21c59250. Full A–AI coverage requires additional visual acceptance and the latest successful CI result.

## Previous measured baseline

Run 48505879356, commit 3a98a562: 43/46 scene executions passed. Mixed forest (2,560 objects, four batches): Compatibility 293.18 ms, 54,360,625 tracked CPU bytes; Forward+ 573.85 ms, 52,817,022 tracked CPU bytes. Grass (20,000 clumps, one batch): Compatibility 705.15 ms, 90,136,987 tracked CPU bytes, 1,200,512 visible primitives. These measurements predate the current changes. A subsequent LOD experiment regressed grass visibility; the latest checkpoint restores full clumps and adds rendered LOD checks. No updated measurements are claimed until tests complete.

## Organic source completion

Additional native procedural starters cover broken branches, fallen trees, root clusters, branch piles, leaf litter and dead plants. Fallen trees rotate the existing joined tree topology and branch metadata, rather than approximating the tree with unrelated sticks. Wood caps have a separate inner-wood material and remain part of wood collision. Flowers now include petal width/length, stem bend, center size, leaves and adjustable buds. The generator regression and native contact-sheet fixture cover the new registered sources automatically. This checkpoint requires fresh native verification.

## Integration

The vegetation development branch incorporates main adf381d1 (environment/weather changes) in merge c30db722. Both authored sunlight tint and scatter viewport diagnostics were retained in the one shared file. New regression coverage includes environment accumulation and terrain biome fixtures. Two intermediate diagnostic revisions failed compilation because dictionary keys are an ICollection; the follow-up converts to an array. Do not count those failed builds as acceptance.

## Integrated native test evidence

Run 48920360521 on 21c59250: build and import passed; targeted Compatibility 12/13, comprehensive Compatibility 29/29, Forward+ 14/15, total 55/57 scene executions. The only failing scene on both renderers was natural_foliage_lod_test: native grass near/far primitive statistics 3456/32, with 1136/997 green pixel samples. The far index buffer has exactly 32 triangles per clump and 36 instances. The follow-up checks the native far image against an explicitly indexed far mesh with the same 36 transforms, checks the expected reference draw count of 1152, and requires >95% spatial green-mask overlap rather than accepting misleading counters alone. Repeat required; the failed run is not a full pass.

Measured 2,560-instance forest generation 361.33 ms / 46,247,397 tracked bytes (Compatibility), 485.54 ms / 46,600,064 bytes (Forward+). 20,000 grass clumps 795.99 ms / 80,749,839 tracked bytes and 833.44 ms / 80,705,277 tracked bytes respectively. Species showcase peak process working set 1,114,214,400 bytes (Compatibility) and 1,759,191,040 bytes (software Vulkan Forward+); these are whole-process peaks, not vegetation-only RAM. The CPU software-rendering frame capture metrics are not a hardware frame-rate claim.
