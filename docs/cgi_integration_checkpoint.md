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


## 2026-12-13 follow-up on the merged CGI implementation

The previous CGI branch passed all steps of [run 49056819778](https://github.com/Hi62384/kiwi-studios-2/actions/runs/49056819778) at commit `5623c60b3ca660545c76e935fdf9230460f8027d`. It was merged before this follow-up. That result does not verify subsequent changes.

- `d5b54a7`: checks measured-depth intrinsics against the current footage solve, includes the lens in dependency keys, rejects invalid rigid camera transforms, applies physical shutter sampling to emission, and adds a second independently recorded depth observation. The associated run 49179440353 has passed compilation and project import; regression results remain pending at the time of this note.
- `6cc5038`: adds two calibrated measured-depth graph presets, with optional foreground holdout. The preset dialog selects a bounded file manifest and validates the original footage identity. Depth is rectified to the scene camera before merging with native proxy depth; gaps can use valid proxy measurements but never reuse a different recorded depth frame. Lens comparison tolerates serialization rounding.
- Current follow-up: depth-only reconstruction proxies occlude the differential native shadow receiver without casting duplicate real-world shadows. The calibrated graphs also use the combined foreground depth to hold out visible emission before screen-space spill and shutter sampling. These are not indirect light reconstruction. Added native shadow/seek and recorded emission regressions.

### Remaining acceptance evidence

The CGI requirement family in `docs/queued_requirements.json` contains 445 entries at the audited base: 389 not audited, 27 implemented but unverified, 22 verified with limitations, 6 partial and 1 verified. These counts are ledger status, not counts of missing features. No bulk status promotion was performed. New runtime results, automated camera/object tracking on diverse moving real footage, measured receiver geometry and changing-light/material reference comparisons, arbitrary nonplanar reflections, complete 720p/1080p time/RSS profiling and artist-reviewed realism are not established by this checkpoint. Real RGB-D fixture uses independently recorded measurements at indexed source times, authored camera intrinsics, and an authored foreground matte; it is not a benchmark of automatically recovered camera trajectory. The outdoor fixture verifies decoding and retiming rather than a full tracked CGI insertion.

Verification remains sequential, with a single C# build worker and two software Vulkan threads; measured-depth manifests store paths rather than retaining all images. No application export was performed.

### Follow-up on run 49179979775

Checkpoint `d5b54a7` passed its entire CGI workflow ([49179440353](https://github.com/Hi62384/kiwi-studios-2/actions/runs/49179440353)). At `86fbd8c`, compilation/import, all five compatibility regressions, and the Forward+ workspace regression (139 checks, zero failures, including the new shadow proxy checks) passed. The recorded CGI scene failed because the measured-depth rectification inherited the raw video Layer Source's `source` coordinate domain while the native proxy depth used `canvas`. This is a real graph alignment bug, not a reason to weaken the depth merge check.

The fix aligns the calibrated plate to the common composition raster in the existing tagged Layer Source path. At native size it preserves the original pixels without filtering; only a different output extent requires resampling. It rejects incompatible source/lens/canvas aspects, retains source timestamps, and leaves lens distortion and source motion blur untouched. Depth Merge now reports which metadata is incompatible. The real-footage test additionally exercises 960×720 and 1440×1080 output composites sequentially, reporting render time, pass times, cache bytes and process peak RSS. These are higher-resolution outputs of the 640×480 recorded plate, not a benchmark of native 720p/1080p acquisition. New runtime evidence is pending.

### Shot reuse and attachment timing

Added an optional exact timing-clip binding for tracked compositing layers. The existing automatic behavior remains available. An explicit reference follows only its chosen video's trim and retiming and fails closed when the clip is absent, inactive or relinked. Graph cloning and reusable node-group source rebinding now remap calibrated shot plate/scene references as well as ordinary layer references. A copied attachment retains its explicit timing relationship (or a missing reference) rather than silently using another clip. Added numerical overlap/relink/removal and graph-copy regressions; runtime verification pending.

### Failure follow-up (runs 49181953300 and 49182268065)

`3a69c41` built and imported, passed all five compatibility regressions and Forward+ workspace (139/139), but the recorded fixture failed when directly evaluating the new depth merge before its asynchronous native proxy capture completed. Depth Merge had replaced the pending capture status with a fatal depth-type error. Preserve the upstream status for all depth-node inputs, including the second merge operand and depth-fog color input; the real-footage test now explicitly exercises the pending state. `af5a4b1` then failed compilation because four preexisting matte/plane-depth call sites still use the four-argument TrackingTime method. Restore that shared overload as a forwarding adapter to the new timing-layer-aware implementation. Both fixes require a new runtime result.


### Real recorded camera-pose integration

The already staged Open3D SampleRedwoodRGBDImages fixture includes five corresponding optical camera-to-world poses in `odometry.log` (see [Open3D RGB-D integration tutorial](https://www.open3d.org/docs/latest/tutorial/pipelines/rgbd_integration.html)). Parse and validate the rigid poses in C#, convert to Godot camera axes and rebase to the first recorded camera. Select independently measured near/far witnesses that remain visible in the camera raster after the second measured observation's pose change. Test the actual calibrated preset, native projected beauty/depth, second-frame metric occlusion, reverse seeking, and a separate edited off-center intrinsics witness. These are supplied odometry references on a montage of five recorded views, not proof of automatic camera recovery or a continuous handheld shot. No additional dataset download or application export. Runtime evidence pending.

### Shared physical shutter controls

New calibrated shot presets create three typed, keyframable value nodes (filmed exposure seconds, shutter center, sample count) wired to all four virtual pass shutter nodes. Motion Blur resolves optional scalar/integer inputs on a sampled settings copy. Calibrated nodes convert source seconds to composition seconds using the referenced video clip speed, rather than deriving exposure from output FPS. Exposure defaults to zero; legacy unconnected blur nodes retain their authored settings. The graph view and inspector identify shared controls. A numerical alpha-animation regression checks 2x retiming, different output FPS, shared value changes, and zero exposure. This does not certify the accuracy of shutter reconstruction on unmeasured moving geometry or arbitrary real-world lighting. Runtime verification pending.


### Receiver-depth holdouts and regression evidence

- The corrective checkpoint `39d8ca64` passed all seven CGI integration suites in [run 49188701151](https://github.com/Hi62384/kiwi-studios-2/actions/runs/49188701151): 238 core, 108 compatibility workspace, 35 reconstruction, 139 Forward+ workspace, and 31 recorded RGB-D assertions passed; motion tracking and application handoff also passed. The recorded fixture ran 960×720 and 1440×1080 output composites in 4.998 s and 10.646 s, with peak process RSS of 1.18 and 1.52 GiB on software Vulkan. Source frames were 640×480; this is not native HD acquisition or a GPU performance guarantee.
- Scene Shadows and Scene Reflections now optionally accept metric occluder depth. Native planar catcher depth is computed in the original camera, only when requested, and cached with the corresponding pass under the existing memory budget. Measured-depth presets connect the merged measured/proxy depth before shutter accumulation and lens distortion. Equal-depth bias preserves surface contact; missing depth remains transparent to the holdout. Nonplanar receivers still need explicit proxy/matte workflows. Regression tests exercise nearer and farther/equal geometry, and reflection roughness. These changes require the new CI run before acceptance.

- Recorded-pose run 49189125487 passed build, all compatibility checks, native camera projection/depth, and Forward+ workspace; its one failing assertion combined sensor ordering with an arbitrary RGB contrast threshold at two moving-camera witnesses. Replaced that combined assertion with independent measured-raster, visibility-alpha, and exact linear Over comparisons including pixel diagnostics. This is stricter about the numerical composite and distinguishes a real compositing error from low contrast. The new run must confirm the result; the cause of the original assertion is not yet proven.

### Calibrated physical shutter depth

The shared shutter previously interpolated the CGI camera continuously while reading depth at whichever presentation frame contained each sample. During a moving-camera exposure this can compare unrelated camera rays, and on frame boundaries can lose a valid measurement. The calibrated shutter now centers the exposure on the indexed filmed frame, holds that depth observation across all of its samples, and reprojects measured camera-Z into each continuous solved pose using the same metric solve. A bounded nearest-depth splat preserves unknown/disoccluded pixels; no invented depth or temporal depth averaging. It does not recover moving real-world geometry from a single depth observation. The sampling context is isolated from ordinary presentation-frame cache entries and restored even on pending captures. Added numerical translation, nearer-surface collision, invalid-pose and distorted-lens tests. Runtime verification remains pending.
