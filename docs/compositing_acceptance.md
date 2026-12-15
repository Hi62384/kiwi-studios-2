# Compositing workflow acceptance

This pass addresses the advanced non-destructive compositing requirements in `queued_requirements.json`. The working path uses one C# evaluator for the layer stack, typed graph, node previews, live scene passes, and frame export.

## Changes

- The render queue treats the end of a range as exclusive, including when floating-point rounding puts a frame boundary just above an integer frame count.
- Grayscale PNG matte export preserves premultiplied coverage. The PNG writer also reuses float rasters that require no conversion.
- MP4 export releases the evaluation cache before encoding and bounds FFmpeg filter, decoder, and codec workers and codec lookahead. Frames still render sequentially to disk.
- PNG staging writes compressed data in 64 KiB chunks. Sequence and video export release each frame's color and validity images immediately after writing.
- An export frame can wait for successive decodes and native captures. Each stalled dependency retains its timeout and the frame still has an overall deadline.
- Volumetric Composite applies positive and negative scene-linear contributions while preserving the plate's alpha. Connect a live Scene Volumetrics node or a baked EXR pass to the volume input. A matte can restrict coverage. The contribution captures the radiance change against its reference scene.
- Scene and timeline handoff reads blend-shape defaults only from ArrayMesh resources. Primitive meshes such as BoxMesh keep their geometry when dropped into a scene.

## Verification

| Check | Result |
| --- | --- |
| Recorded shot, Compatibility and Forward+ | 9 checks each. The shot combines the pinned OpenCV recording with a linked Kiwi scene. It checks independent beauty and alpha, a branched grade and editable roto matte, timeline seeking, and save/reopen. FFprobe counted three frames in the queued range, decoded MP4 pixels matched the reference, and both inputs retained their SHA-256 hashes. |
| Compositor core, Compatibility | 272 checks with the pinned RAFT and U²-Net models, covering graph evaluation, alpha and color math, matte PNG precision, frame counting and render wait limits, cache and tiled evaluation, nested links, and footage tools. Both recorded clips produced changing soft mattes. |
| Workspace, Compatibility and Forward+ | 145 and 185 checks respectively, including editing and undo, scopes, intermediate previews, synchronized audio, SDR and HDR video, PNG and EXR, and native pass capture. Forward+ also exercised the shadow, reflection, and volumetric workflows. |
| Workspace UI and footage integration, Compatibility | The native UI suite passed. The workspace suite also passed with the input-dependent ONNX matte fixture enabled. |
| Video frame rates | Outputs at 24, 30, and 60 FPS contained 5, 6, and 12 frames for the same 0.2 s render window. The decoded animation matched at the common scene time of one-sixth second. |
| Recorded CGI and measured depth, Forward+ | 46 checks using the pinned Open3D Redwood RGB and depth recording and the OpenCV outdoor recording. Tracking, moving-camera alignment, original-plate holdouts, calibrated geometry and occlusion, and out-of-order seeks passed. |
| Production shot, Forward+ | Two recorded inputs are prepared at 1920×1080. The test evaluates both decoded plates with a selective grade and mask, captures the CGI alpha and metric depth passes, and encodes the multilayer timeline at 1080p. A second composition uses a moving creature, shadow and reflection catchers, timed smoke, motion vectors, foreground roto, grading and grain. It checks the associated passes, deterministic seeking, and decoded output at the beginning and end of the shot. |
| Native signed passes, Forward+ | The workspace suite checks sampled light and attenuation, rejects ordinary RGBA on the volumetric input, and recomposites the volumetric EXR using its baked pass metadata. |
| Interoperability | Image workspace, adjustment math, repair, video link, timeline media and editing, motion tracking, scene reconstruction, scene data, application handoff, particle VFX, shaders, material rendering, bake storage, and Super Clipboard passed. Environment accumulation passed all 171 assertions in Compatibility after its fixture waited for a rendered frame before retiring temporary skies. |

The measured-depth CGI test rendered at 960×720 in 8.16 s and at 1440×1080 in 17.01 s on the Windows test machine. At 1440×1080 it reported 65.3 MiB of scene capture cache and 2.34 MiB of footage cache. Godot's peak process working set for that test was 1.29 GiB. These figures describe this fixture and run.

The full-HD two-plate fixture took 41.5 s from cold start through the first evaluated composition and 8.9 ms to read that same frame from cache. At the depth and alpha checks, the footage and scene capture caches held 15.8 MiB each. The peak process working set through those checks was 0.99 GiB. Cold timing includes fixture media indexing, decoding and native scene capture.

The Compatibility shutdown diagnostic reproduced in a standalone Godot 4.6.1 project by disposing a newly dirtied sky before the next draw. The environment fixture now waits for that draw when replacing or releasing its skies. [Godot 4.6.1 sky update implementation](https://github.com/godotengine/godot/blob/4.6.1-stable/drivers/gles3/rasterizer_scene_gles3.cpp#L517-L574)

The recorded shot test is included in the existing footage compositing workflow. A local run requires an imported Godot 4.6.1 .NET project, FFmpeg and FFprobe, and the recorded clip specified by `KIWI_MATTE_REAL_FOOTAGE`. Run `scripts/actors/tests/run_regressions.py` with `compositing_recorded_shot_test` and either `gl_compatibility` or `forward_plus`.

Use `compositing_production_shot_test` with `forward_plus` and both `KIWI_MATTE_REAL_FOOTAGE` and `KIWI_MATTE_INDOOR_FOOTAGE` for the HD and production fixtures. The complexity test uses an animated primitive creature on recorded footage. Its assertions cover render correctness and timeline behavior. Art direction and performance on longer or more heavily layered shots require human acceptance.
