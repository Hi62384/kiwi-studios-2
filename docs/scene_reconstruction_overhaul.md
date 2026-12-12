# Scene reconstruction overhaul — implementation checkpoint

Scope: advanced real-world scene reconstruction specification in `docs/queued_requirements.json` (source ID 97fcdf7d-8e05-4b2d-8cc5-bdc7e3ff0313). The starting ledger has 426 requirement rows and the specification is partially verified. This checkpoint does not mark the full specification complete.

## Changes

- Reject invalid lenses, non-rigid cameras, duplicate camera centers and pure-rotation-only sweep inputs. Invalid depth witnesses cannot corrupt array accesses or vote on geometry. Do not promote zero-confidence depth to valid.
- Preserve original SAD matching while adding bounded additive-exposure compensation via signed patch residual integrals. No second cost volume. Cross-view projection reuses precomputed inverses and clamps near-edge pixel lookup.
- Bound fused point clouds to 300,000 voxels and 8 views. Oversized requests fail with actionable guidance rather than a truncated mesh. Existing lattice/triangle/atlas limits remain in force.
- Use least-squares scale for similarity alignment rather than the ratio of noisy point spreads. Reject invalid camera samples in the reconstruction dialogs.
- Discard stale depth and mesh results when reconstruction inputs change or the operation is cancelled.
- Add a C# regression scene covering invalid calibration, degeneracy, duplicate/conflicting witnesses, confidence, budget, cancellation, alignment and exposure. Add optional captured sequence accuracy, point cloud and mesh assertions, executed by a dedicated CI workflow.

## Verification

The focused and integration tests execute sequentially with one MSBuild worker, software rendering, bounded fixture downloads and no application export. The two captured scenes are Middlebury's 2003 Cones and Teddy, nine equally spaced rectified still views, packaged as lossless video solely to exercise the decoder. Disparity errors are measured in the original raster, not against an assumed metric scale. The ground truth is independent structured-light disparity. See https://vision.middlebury.edu/stereo/data/scenes2003/ and Scharstein & Szeliski, High-Accuracy Stereo Depth Maps Using Structured Light, CVPR 2003. The benchmark does not validate arbitrary continuous handheld footage or metric calibration.

Results must be read from the workflow logs before marking any new requirements verified. Existing calibration, sparse reconstruction, fusion, atlas and editing tests are retained. Learned metric depth, large-scale continuous multishot reconstruction, production footage diversity, interactive visual quality and full requirement-by-requirement acceptance remain open.
