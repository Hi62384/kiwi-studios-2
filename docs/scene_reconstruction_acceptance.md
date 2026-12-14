# Reconstruction acceptance crosswalk

Scope: the reconstruction requirements in `docs/queued_requirements.json` (reconstruction section, test labels A–AX). The underlying shared ledger is not a completion certificate. This crosswalk records evidence, not a blanket status override.

Evidence baseline: commit `806a2bf89d10feb2514ca216cb26453a932c7202`, Actions run [49189263913](https://github.com/Hi62384/kiwi-studios-2/actions/runs/49189263913). 72 focused reconstruction checks, 171 motion-tracking checks, 97 captured-scene checks and 91/93 checks for the two TUM runs passed. Seven of eight integration scripts passed; the compositor workspace hit a runtime lifetime error despite its assertions passing. Run [49191820248](https://github.com/Hi62384/kiwi-studios-2/actions/runs/49191820248) subsequently passed 80 focused reconstruction checks, 171 tracking checks, compositor and all other integration scripts, and native textured surface rendering and asset reload on Cones, Teddy and textured TUM. The Cones independent stereo pose failed its direction/orientation threshold; the newer pose refinement and stereo-assisted recovery require fresh execution. Inspection of real rendered assets confirms fragmented geometry, not complete coverage.

"Verified" means the recorded run demonstrates the specific behavior within its test fixture; it does not certify every production case. "Partial" and "Open" are not passed requirements.

| Test | Evidence status | Evidence / remaining acceptance |
| --- | --- | --- |
| A | Partial | Tracking workspace and reconstruction documents exercised; broader UI workflow acceptance open. |
| B | Partial | Variable frame timing and raster-budget checks; representative full-resolution real video performance open. |
| C | Partial | Unknown independent focal lengths and held-out board pose passed the focused suite at d666e5f; wider physical targets and target-free lens calibration remain open. |
| D | Verified | Distorted lens round-trip and radial/tangential checks. |
| E | Partial | Numeric projection/reprojection and ground alignment invariance; renderer-adapter comparison remains. |
| F | Verified | Off-center calibrated reconstruction fixtures. |
| G | Partial | New generated portrait MP4 with real display rotation and decoded corner-coordinate checks; runtime pending, real portrait footage open. |
| H | Verified | Synthetic stereo and captured disparity comparisons. Independent two-camera pose extension pending. |
| I | Verified | Invalid disparity, ambiguous/textureless regions rejected. |
| J | Verified | Synthetic multi-view sweep and captured sequences. |
| K | Verified | Depth back-projection into 3D. |
| L | Verified | Confidence, invalid-depth handling, masked samples. |
| M | Partial | Actual learned model inference and tracked metric/similarity anchors; wider domains and UI acceptance open. |
| N | Partial | Sparse track triangulation and camera recovery; wider production use open. |
| O | Verified | Fused dense colored clouds. |
| P | Partial | Authored masks and inconsistent depths rejected; optional U2NetP per-frame subject exclusion and real walking_xyz benchmark pending. Saliency is not automatic motion classification. |
| Q | Verified | Depth mesh generation and confidence handling. |
| R | Verified | Discontinuity-aware sampling and meshing. |
| S | Verified | Dense surface construction, real captured meshes. |
| T | Verified | Simplification and gap preservation fixtures. |
| U | Verified | Planar fit fixtures. |
| V | Partial | Editable wall/plane proxies; full room workflow open. |
| W | Partial | Modeling/scene integrations pass; specific reconstructed-model editing round-trip open. |
| X | Partial | Native captured textured rendering and saved asset reload passed; render coverage remains sparse, exact off-center overlay open. |
| Y | Verified | Multi-view texturing and color balancing fixtures. |
| Z | Verified | Occlusion-aware atlas and free-space checks. |
| AA | Verified | Ground alignment. |
| AB | Verified | Distance/scale preservation. |
| AC | Verified | Y-up alignment. |
| AD | Verified | Anchor residuals and alignment. |
| AE | Partial | Synthetic aligned shots with distinct cameras and lenses; larger independent real shots open. |
| AF | Partial | Numeric reprojection diagnostics; visual footage overlay acceptance open. |
| AG | Verified | Reprojection error diagnostics. |
| AH | Partial | Scene and camera fixtures; fixed-object playback over real footage open. |
| AI | Verified | Pure rotation and stationary camera rejection. |
| AJ | Verified | Textureless inputs rejected, including TUM benchmark. |
| AK | Partial | Shot cut separation fixtures; wider edited footage open. |
| AL | Partial | Relative/metric/approximate units preserved; broader unknown-scale UI acceptance open. |
| AM | Partial | Unsupported regions and free-space contradictions rejected; comprehensive hidden-surface acceptance open. |
| AN | Partial | Model and scene integration checks; complete reconstruction-to-scene workflow open. |
| AO | Partial | Explicit collision role imports as static concave mesh physics; new measured-floor contact and opening regression pending. |
| AP | Partial | VFR decode and retiming fixtures; complete camera synchronization across edits open. |
| AQ | Partial | Native resource and manifest persistence; visual material round-trip pending. |
| AR | Partial | Offline manifests; full missing-footage relink workflow open. |
| AS | Partial | Ground/camera/plane/depth edit undo and redo fixtures; broader combined editing open. |
| AT | Partial | Background execution and memory bounds; measured interactive responsiveness open. |
| AU | Partial | Cancellation and source-stamp checks; new preview/save cancellation path pending. |
| AV | Partial | New generated native 720p/1080p known-geometry source test at bounded analysis resolution pending; representative real native-resolution timing and peak memory remain open. |
| AW | Partial | Native asset persistence; rendered resource round-trip pending. |
| AX | Partial | Compositor lifetime correction and all integration scripts passed run 49191820248; Cones stereo-pose accuracy regression remains until corrected run passes. |

The TUM moving-camera benchmarks use measured reference poses. The Middlebury captured-image tests exercise footage-solved landmarks and learned reconstruction; neither represents all continuous production footage. Further gaps include automatic intrinsic calibration for arbitrary unknown cameras, broader calibration targets, rolling shutter/motion blur, real dynamic foreground segmentation, and subjective quality inspection. Do not mark the complete overhaul verified until these applicable requirements are satisfied or explicitly scoped out.

Stereo still pairs, including legacy assets, must remain in left-camera local coordinates. Native assets preserve calibration and pose provenance; raw EXR intentionally carries raster samples rather than complete camera metadata. Do not use a raw EXR as proof of world registration.
