# Scene reconstruction overhaul — implementation checkpoint

Scope: advanced real-world scene reconstruction specification in `docs/queued_requirements.json` (source ID 97fcdf7d-8e05-4b2d-8cc5-bdc7e3ff0313). The starting ledger has 426 requirement rows and the specification is partially verified. This checkpoint does not mark the full specification complete.

## Changes

- Reject invalid lenses, non-rigid cameras, duplicate camera centers and pure-rotation-only sweep inputs. Invalid depth witnesses cannot corrupt array accesses or vote on geometry. Do not promote zero-confidence depth to valid.
- Preserve original SAD matching while adding bounded additive-exposure compensation via signed patch residual integrals. No second cost volume. Cross-view projection reuses precomputed inverses and clamps near-edge pixel lookup.
- Bound fused point clouds to 300,000 voxels, 24 registered views and 3 million total input pixels. Oversized requests fail with actionable guidance rather than a truncated mesh. Surface extraction streams 16³ lattice tiles with shared seam identities and skips unobserved empty space. Triangle/atlas limits remain in force.
- Optional conservative pre-atlas simplification collapses only connected interior vertices within a user-defined error bound, retaining measured boundaries and reverting on invalid topology or flipped faces.
- Shot-range reconstruction automatically selects up to eight overlapping reference regions within a shot, solves their camera groups, verifies independent depth and fuses them into one editable world-space result.
- Optional learned-depth calibration robustly fits inverse-depth predictions to at least six distributed, depth-diverse static landmarks. Unsupported extrapolations remain unknown, and the output retains its approximate-source label and calibration provenance.
- Reconstruction outputs now have stable asset identities and a lightweight tracking-document manifest. The library can inspect mesh outputs, identify changed inputs, relink missing compatible files, and remove references without deleting geometry. Source calibration and world-scale metadata remain with the saved result.
- Quality presets select bounded analysis resolution, depth samples, reference region count, and spacing; the shot-range job reports stage progress.
- Correct missing-residual diagnostics, stale resource ownership in graph arrangement, legacy homographies, zero-confidence compositing and camera calibration fixture assumptions.
- Use least-squares scale for similarity alignment rather than the ratio of noisy point spreads. Reject invalid camera samples in the reconstruction dialogs.
- Discard stale depth and mesh results when reconstruction inputs change or the operation is cancelled.
- Add a C# regression scene covering invalid calibration, degeneracy, duplicate/conflicting witnesses, confidence, budget, cancellation, alignment and exposure. Add optional captured sequence accuracy, point cloud and mesh assertions, executed by a dedicated CI workflow.

## Verification

The focused and integration tests execute sequentially with one MSBuild worker, software rendering, bounded fixture downloads and no application export. The two captured scenes are Middlebury's 2003 Cones and Teddy, nine equally spaced rectified still views, packaged as lossless video solely to exercise the decoder. Disparity errors are measured in the original raster, not against an assumed metric scale. The ground truth is independent structured-light disparity. See https://vision.middlebury.edu/stereo/data/scenes2003/ and Scharstein & Szeliski, High-Accuracy Stereo Depth Maps Using Structured Light, CVPR 2003. The benchmark does not validate arbitrary continuous handheld footage or metric calibration.

Confirmed at commit 08a83c93b63fb0670629a23bc514db9a85d847fb (run 49037461750): C# build passed; 21 focused reconstruction checks and 27 captured-scene checks passed. Cones: 26,739/66,880 measured pixels, median 0.232 px disparity error, p80 0.515 px; Teddy: 14,566/67,719 measured pixels, median 0.219 px, p80 0.564 px. Captured benchmark peak RSS 475,108 KiB (~464 MiB). Seven of eight integration scripts passed, and motion tracking reached 114 checks before an invalid atlas test fixture aborted it. Both the atlas fixture and a compositor graph-arrange use-after-dispose have since been corrected; rerun results are required.

The CI now also requests continuous Freiburg 3 RGB-D sequences (textured and low-texture) from the TUM dataset. The C# adapter uses synchronized motion-capture poses and independent 16-bit depth-sensor data to evaluate metric depth, fused colored points and mesh topology. The depth sensor is not a reconstruction input apart from broad search bounds. A low-texture sequence must either remain mostly unknown or yield sufficiently accurate depth; high coverage alone is not success. Verified at commit 1123c3cb97c81b4050b56f2c6c383662d58818e5 (run 49038572628): all 26 focused reconstruction checks and 32 captured-scene checks passed. Both continuous RGB-D tests completed successfully, with 35 checks for the textured sequence and 33 for the low-texture sequence. The textured sequence produced 13.3% metric-depth coverage with 2.3% median relative error and 3.4% p80 error, 1,034 colored points and 433 measured surface triangles. The low-texture sequence was almost entirely rejected (coverage rounded to 0.0%). Its residual error on the tiny accepted subset is not representative of full-frame accuracy. Peak RSS on the two continuous tests was 505,216 and 504,248 KiB (approximately 493 MiB). Motion tracking reached 125 checks with one failure because the test waited for a mesh-save dialog without confirming the preceding preview. The following checkpoint 4801491885973d37634d939bdfb6bc81fd6e919c introduced the manifest and quality presets but failed compilation on two typed Godot array declarations. Both compile errors and the preview-test interaction are corrected in the next checkpoint; the full rerun remains required. The previous integration pass was superseded before completion by a subsequent commit.

Remaining validation: end-to-end real-footage camera solving without external poses; live model inference with representative learned models; editing and reconstruction visual acceptance across production footage; complete requirement-by-requirement acceptance. No application export.


## December 13 continuation

The former reconstruction branch was merged into main in dbba86ca5deb9105a4f57b7978e65764a7d670de; its final reconstruction workflow (49056817119) succeeded. The continuation uses that integrated code, not the older branch. Changes:
- Accept bounded axial translation when selecting depth viewpoints, while rejecting invalid reference cameras and stationary footage.
- Resolve all distinct supporting depth witnesses sequentially, reject empty duplicate witnesses, and interpolate reciprocal depth only within continuous, valid surfaces.
- Preserve the exact planned sweep anchor rather than substituting a peer when decoding fails.
- Separate oriented source-raster metadata from calibrated normalized focal aspect in lens presets; preserve unequal calibrated focal lengths through relative and reference-plane camera solving. Reject incompatible new preset orientation/pixel-aspect and non-rigid camera seeds.
- Add regressions for these cases. The latest checkpoint must pass the focused, captured-image, continuous RGB-D and integration workflow before it can be called verified. No application export.

The previous fixture tests use supplied camera poses. They do not yet establish robust end-to-end camera solving from arbitrary real footage, live learned-model inference, or production visual acceptance. The queued requirements ledger is not a certificate of completion.
