# Compositing workflow acceptance

This pass addresses the advanced non-destructive compositing requirements in `queued_requirements.json`. The working path uses one C# evaluator for the layer stack, typed graph, node previews, live scene passes, and frame export.

## Changes

- The render queue treats the end of a range as exclusive, including when floating-point rounding puts a frame boundary just above an integer frame count.
- Grayscale PNG matte export preserves premultiplied coverage. The PNG writer also reuses float rasters that require no conversion.
- MP4 export releases the evaluation cache before encoding and bounds FFmpeg filter, decoder, and codec workers and codec lookahead. Frames still render sequentially to disk.

## Verification

| Check | Result |
| --- | --- |
| Recorded shot, Compatibility and Forward+ | 9 checks each. The shot combines the pinned OpenCV recording with a linked Kiwi scene. It checks independent beauty and alpha, a branched grade and editable roto matte, timeline seeking, and save/reopen. FFprobe counted three frames in the queued range, decoded MP4 pixels matched the reference, and both inputs retained their SHA-256 hashes. |
| Compositor core, Compatibility | 271 checks with the pinned RAFT and U²-Net models, covering graph evaluation, alpha and color math, matte PNG precision, frame counting, cache and tiled evaluation, nested links, and footage tools. Both recorded clips produced changing soft mattes. |
| Workspace, Compatibility and Forward+ | 108 and 144 checks respectively, including workspace editing and undo, scopes, intermediate previews, synchronized audio, SDR and HDR video, PNG and EXR, and native pass capture. Forward+ also exercised the shadow, reflection, and volumetric workflows. |
| Workspace UI and footage integration, Compatibility | The native UI suite passed. The workspace suite also passed with the input-dependent ONNX matte fixture enabled. |
| Recorded CGI and measured depth, Forward+ | 46 checks using the pinned Open3D Redwood RGB and depth recording and the OpenCV outdoor recording. Tracking, moving-camera alignment, original-plate holdouts, calibrated geometry and occlusion, and out-of-order seeks passed. |
| Interoperability | Motion tracking, scene reconstruction, application handoff, and particle VFX passed. Environment accumulation passed all 171 assertions in both renderers. Its Compatibility run still fails the regression harness because the renderer reports leaked textures at shutdown. |

The measured-depth CGI test rendered at 960×720 in 8.16 s and at 1440×1080 in 17.01 s on the Windows test machine. At 1440×1080 it reported 65.3 MiB of scene capture cache and 2.34 MiB of footage cache. Godot's peak process working set for that test was 1.29 GiB. These figures describe this fixture and run.

The recorded shot test is included in the existing footage compositing workflow. A local run requires an imported Godot 4.6.1 .NET project, FFmpeg and FFprobe, and the recorded clip specified by `KIWI_MATTE_REAL_FOOTAGE`. Run `scripts/actors/tests/run_regressions.py` with `compositing_recorded_shot_test` and either `gl_compatibility` or `forward_plus`.

The full production-shot matrix and the multi-plate 1080p stress case still need acceptance coverage. The local compositor run used the installed engines and codecs with the pinned footage fixtures.
