# Volumetric fog and cloud reliability

Development branch: `dev/fog-cloud-reliability`.

## Implementation

- Native Forward+ global and local fog, appearance layers and painted fields; six cloud/mist/haze formations and twenty editable presets. The existing common renderer and timeline remain authoritative.
- Fixed-step conservative transport, obstacle displacement, articulated bone-segment collision and existing deformable particle proxies. Moving domains retain world-space density and velocity when requested.
- Bounded closed-mesh occupancy from posed skin and morph data; projected shadows and exclusions share the evaluated geometry. Baked solid occupancy stays with baked density, even if the live actor changes pose.
- Nested local masks are collapsed to a bounded, cached field shared by CPU and native material; excessive or cyclic nesting is rejected. Up to five mist layers select independent terrain collision masks, with height data packed into one small texture atlas.
- Scene resources preserve painted density, bake caches, presets and keyframes. Appearance-only changes and rendering quality do not rebuild physical concentration.
- The regression workflow builds with one MSBuild worker, imports without exporting the application, and runs scenes sequentially. Its scene-video fixtures write and remove temporary MP4s only.

## Verification history

- Run 48453310903: C# compilation and import succeeded; all ten Forward+ suites passed. Two tests had been incorrectly scheduled under OpenGL despite requiring native fog shaders.
- Run 48457674680 (commit ff426a0): C# compilation and import succeeded; 20 of 23 scene invocations passed. All four scene-video suites passed, including the baked cloud fixture at 24/30/60 FPS (maximum shared pixel difference zero). The new articulated wake fixture had two failed assertions, the new terrain fixture disposed a referenced resource, and the mixed atmosphere fixture had one movement assertion failure.
- Commit 16e9182 explicitly supplies the authored rig payload in the fixture, samples authoritative rig bone data, preserves fallback proxies for rigs not processed by the capsule budget, and retains referenced layer resources. A subsequent mixed-atmosphere fixture revision brings the transported volume into the camera field and exercises a stronger, longer wind input with separate diagnostic counts. These changes require a fresh passing regression run before claiming full acceptance.

- Run 48458801471 (commit ce9b8f0): build and import passed; 22 of 23 scene invocations passed, including all video fixtures. The remaining mixed-atmosphere image assertion revealed that the global haze sky blend suppressed local clouds against the sky. The follow-up preserves world/camera sky blending with local volumes, keeps haze density independent of sky blend, and adds overlay regression assertions without relaxing the movement threshold. Fresh CI verification is required.

## Bounded behavior and limitations

- Local simulation is a deterministic CPU reference grid (up to 32 cubed), not a high-resolution GPU fluid solver. Dynamic mesh occupancy is bounded and requires suitable closed meshes. Articulated collision uses capsule proxies, not exact continuously deforming solid surface contact.
- Native volumetric fog requires Forward+. OpenGL can still evaluate physical states and bakes. Godot composites all fog volumes into a shared froxel buffer; actor-level haze sky influence controls the sky blend only in haze-only scenes. In mixed scenes, the authored world or camera environment's volumetric sky blend takes priority. Independent per-volume sky blending is not available in the native renderer. The built-in lighting uses Godot froxel scattering, bounded internal cloud-shadow samples and optional local ground-projection decals, not a replacement physically exact multi-scattering/path-traced atmosphere.
- Terrain following requires a suitable collider and upright local volume. Native appearance and scene-video tests use software Vulkan on CI; performance and visual quality on real production hardware and arbitrary very large scenes need independent evaluation.
- No application export/package was performed. Do not claim every requirement fully verified until the current branch passes its regression workflow.

## Follow-up after posed mesh obstacle integration

- PR #25 was merged into main at 27a9459 although run 49164923490 failed three assertions in the linked morphing obstacle fixture. The other 22 scene executions passed.
- The follow-up evaluates standalone native obstacle assets from their authored source and historical morph values without needing an active display runtime. CPU occupancy dimensions come from the actual image slices rather than the renderer's texture handle. Added historical no-runtime coverage and diagnostic counts; the existing occupancy, displacement, wake, replay and inactive-clip assertions remain mandatory. Pending a new exact-head regression run.

- Run 49208020889 passed compilation, 4/5 CPU suites, 14/14 Forward+ suites and 4/4 scene-video suites. Its saved binary and text morph sources both loaded successfully. The remaining four assertions arose in a fixture that passed a mesh path to create_actor; that entry point instantiates a model hierarchy and returns its Point3D root. The revised standalone fixture assigns the resource to an existing Basic Mesh and checks its actor type. Explicit linked model-root obstacles also resolve up to 16 active descendant meshes with per-child historical transforms and deduplicated links. The new imported-hierarchy case checks the occupied grid and clip expiration. Exact-head verification remains required.

- The group obstacle fingerprint includes descendant geometry, and changing a linked non-physics asset explicitly invalidates timeline checkpoints. The fixture checks child edits with the group as the only link, restoration and asset-save invalidation. Mesh-defined simulated domains now share the historical standalone source resolver rather than depending exclusively on display-runtime geometry.

- Exact-head run 49218810413 (`45efe84`) passed the targeted CPU, native Forward+ and scene-video stages. PR #28 merged at `0534ee5`. Production hardware and the documented bounded-solver limitations remain outside this verification.

## Deforming surface motion continuation

Linked single native mesh obstacles now reconstruct the previous fixed-step pose and interpolate corresponding triangle vertex displacement at exposed occupied grid cells. The previous time/actor pose, not mesh vertex arrays, is stored in simulation history. Stable indexed topology, finite transforms and the existing 30,000 vertex/10,000 triangle budget are required; up to 8,192 exposed cells and 256 candidate triangles per query are evaluated. Rigid motion, composite and unsupported geometry, interior cells and exhausted queries retain the normalized-bounds approximation. Existing bakes invalidate via a fog solver revision. Added stationary-region, barycentric, topology mismatch, unchanged-bounds morph wake and rewind tests. Exact-head verification pending.
