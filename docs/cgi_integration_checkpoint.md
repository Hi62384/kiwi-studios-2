# CGI integration checkpoint — 2026-12-12

Scope: CGI specification in `docs/queued_requirements.json` (ab051ba4 requirement family). Preserve existing compositor and tracking architecture; no application export.

## Implemented in this branch

- Vector-shutter rasterization expands moving transparent CGI silhouettes with bounded premultiplied accumulation, preserving HDR edge color and fixed physical exposure. Nonfinite motion is treated as stationary. Vector overlap is approximate; use temporal scene sampling where layer ordering or disocclusions matter.
- Planar and object attachments hide on missing tracking, lost observations or gaps in matching footage rather than leaking their manual placement into unrelated shots. Manual placement remains available when tracking is disabled.
- Detailed native reflections include depth-only foreground proxies in the original-camera occlusion test, exclude them from mirrored beauty and restore visibility on seek. Reject nonfinite reflection depth.
- Optional same-shot, multi-frame directional shadow matching combines up to 64 reliable camera/marker pairs in a ±1.5-second neighborhood, rejects inconsistent directions and reports consensus spread; it is explicitly a constant-light approximation and leaves manual controls intact.
- Regressions cover shadow consensus and ambiguity, alpha conservation, missing resources, clip gaps, reflection proxy occlusion and tilted-receiver shadow geometry.

## Verification

The branch workflow builds with one MSBuild worker and runs compositor/tracking regressions sequentially. Forward+ uses two software Vulkan threads. No application export. Recorded fixtures are downloaded into the runner temporary directory; they are not committed or redistributed. The fixture uses Open3D SampleRedwoodRGBDImages (https://www.open3d.org/docs/latest/python_api/open3d.data.SampleRedwoodRGBDImages.html) and OpenCV 4.12.0 pedestrian sample vtest.avi (https://github.com/opencv/opencv/blob/4.12.0/samples/data/vtest.avi). Five RGB captures are encoded at an authored 5 fps for the fixture; the source capture cadence is not asserted. The measured first-frame depth is converted from uint16 millimeters to metric view-space depth without filling missing pixels. The C# test checks native calibrated projection, actual native CGI depth, two differently parameterized materials, near/far occlusion, plate preservation and indexed source seeking; the outdoor clip checks separate trim/retime and native resolution. It records measured cache sizes, elapsed time and peak RSS. Existing synthetic checks cover lighting, shadows, reflections, temporal sampling and track geometry.

**Status:** new tests are authored, not yet confirmed passing. No requirement is upgraded to fully verified on the basis of implementation alone. This fixture does not establish automatic reconstruction, lighting matching or tracking on arbitrary handheld footage, temporal occlusion throughout a moving shot, lens distortion across all footage, or artist-reviewed realism. The full specification and 720p/1080p performance acceptance still require evidence.

## Follow-up after CI run 49034510136

C# build and Godot import passed. The recorded RGB-D/outdoor fixture produced 10/10 passing image assertions; the strict runner detected cleanup exceptions and the broader suite failed (four legacy regression scenes). The run measured 6.668 s in the real-footage fixture, 4,227,072 footage cache bytes, 2,457,600 scene cache bytes and 939,728,896 peak process RSS bytes with the software Vulkan renderer. These are observed values, not general 1080p performance. Follow-up reconciles fixtures with the current trim-boundary key, metric-scale contract, source identity and restoration menu; bounds FFmpeg input/filter threads and retains sparse mesh operation ownership through save. Runtime and cleanup are not yet confirmed fixed; full diagnostic stacks are now printed for failing runs.


## Calibrated shot integration checkpoint

- The footage inspector now creates calibrated CGI graphs with metric source validation, clip bounds, native depth comparison, separate lens-matched shadow/reflection/beauty/emission contributions, physical shutter nodes, optional defocus and light spill, and an optional original-plate foreground holdout. The authored native scene must use the solved camera and aligned scene timing. The graph refuses incompatible aspect or relinked footage rather than stretching a solve.
- Shutter, defocus, and spill default to zero because no physical exposure or lens-focus measurements are assumed. Motion blur samples and releases owned subframe branches sequentially. Embedded material fixtures retain resource lifetime through scene serialization. Full-frame mask fitting is opt-in.
- Run 49037077455: build/import succeeded, core 127/127 passed, real footage 10/10 numerical assertions but the runner detected invalid embedded materials; workspace crashed in graph editing and motion tracking had one save-dialog failure. The measured material test must be rerun after correcting resource ownership.

- Fixed confirmed native graph-arrangement crash: ApplyGraph disposed its result dictionary, and the caller subsequently read that disposed dictionary and could double-dispose the unused snapshot. Capture the changed flag before ownership transfer.
- Added optional aligned-depth footage timing: the asset must refer to the same recording, and samples outside the recorded frame are explicitly unknown. Added real-source full calibrated graph/foreground holdout checks, using the RGB-D measured depth and an authored fixture matte. This does not claim that the matte was automatically segmented or that the static camera calibration tracks the entire RGB montage.

### Calibrated camera and run 49038267377

The preceding commit 044e120 built and imported with 0 errors. Compositor core: 133/133. Recorded indoor RGB-D and outdoor footage: 15/15, no runtime errors (5.981 s measured inside fixture, 4,227,072 footage-cache bytes, 12,288,000 scene-cache bytes, 1,183,064,064 peak process RSS with software Vulkan). Application handoff passed. Full workspace and motion tracking regressions failed: outdated repair-button fixture and depth-sweep save dialog respectively. This checkpoint binds the native color, depth, proxy, shadow, reflection and emission render requests to the metric source-time camera, without changing the saved scene. Added solve-pose/cache regression checks. New checkpoint requires rerun; do not equate the previous passing footage fixture with verification of these new changes.

### Temporal measured-depth occlusion
The Depth Map inspector can build or replace a sequence of up to 4096 aligned metric depth assets. It stores only sorted source timestamps and linked paths, opens one image at a time, resolves the original plate presentation time with trim/retiming, and returns unknown for gaps, ambiguous presentation frames, or invalid changed resources. Dynamic branches bypass stale frame caches. Added real-plate tests using a measured first depth frame and a synthetic changed second witness. This does not claim automatic depth recovery for every frame or correct occlusion where no measurements exist. Runtime verification pending.
