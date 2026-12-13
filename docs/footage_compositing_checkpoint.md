# Footage manipulation and compositing checkpoint

## Learned subject matte sequences

- The video inspector can generate a local U²-Net-compatible foreground matte for every indexed presentation frame in a chosen composition interval. Source trim and speed are respected, including VFR footage.
- One ONNX session and a bounded (up to 1024px per side) working raster are used sequentially. Frames are written to a new uniquely named directory, not retained as a video-sized array.
- The result is a regular editable painted matte layer. PNGs can be corrected or replaced individually in the Image Workspace, and the layer can be used in a Roto Matte graph node or as a video layer mask. Undo/redo covers the layer and optional attachment; successfully generated files stay available for redo.
- The mask is tied to source identity and actual source timestamps, follows the raw video layer's framing and stabilization, and is transparent outside the analyzed range. No existing video mask is overwritten. A source mismatch is rejected instead of showing stale segmentation.
- Cancellation and stale source changes prevent publishing the layer; incomplete output created by that job is discarded.

## Verification status

New native regressions cover VFR range planning, bounds, source relink rejection, local input-dependent ONNX inference on changing video pixels, editable frame paths, clip retiming, framing, save/reload, undo/redo, cancellation, and recorded outdoor footage decoding. The new low-memory CI workflow also exercises integrated tracking, reconstruction, environment and VFX suites without exporting the application. **New checkpoint runtime verification is pending.**

The model fixture is an input-dependent score function, not a trained segmentation network. The tool performs independent foreground inference per source frame, not a persistent subject-identity tracker or a dense optical-flow segmentation model. The current source-framed workflow rejects video layers with processing graphs, since graph-based spatial warps need a separate coordinate contract. Each operation is limited to 256 source frames; long sequences need multiple batches. Broader learned-model accuracy, temporal repair quality, and full production footage/compositor requirement acceptance remain open.

## Dense local temporal alignment

Temporal Denoise has an additional Dense local motion mode. Temporal Smooth and Temporal Matte expose an optional dense local guide mode. The bounded proxy grid estimates independent, bidirectionally checked patch correspondences, uses a coarse search and fine refinement, rejects inconsistent motion and occlusions, and interpolates only locally agreeing displacements. Uncertain pixels are not averaged; low-texture regions may use the camera/static fallback only when local photometry agrees. The float proxy path avoids duplicating the entire full-resolution raster. Added a two-region motion/occlusion regression and a native denoise error/alpha check. This is grid-sampled dense motion, not a trained full-resolution optical-flow network. Runtime verification pending.

## Conservative temporal clean plates and matte controls

Temporal clean-range reconstruction now checks local reference color/alpha agreement before selecting an observed HDR sample. A strict majority of visible references must agree; unresolved pixels remain missing in the coverage diagnostic and are not replaced in the original. The editable reference agreement tolerance defaults to 0.15; setting zero restores legacy medoid selection. Added core regressions for conflicting references, masked observations, HDR color, legacy behavior, and the previously unverified matte Levels, gamma, smoothing, alpha combination, edge preservation, pivot, extension, sampling and cache settings. Runtime verification pending.

### Known target obstruction exclusion
Run 49063064155 built/imported successfully, passed compositor core (164 checks) and all five interoperability scenes, but failed the same temporal repair pixel in both renderers. That pixel has two background observations, one moving cyan stripe and the known red target obstruction; the strict majority correctly refused the four-way vote but incorrectly counted the target obstruction as evidence. The current source presentation frame is now excluded only where the authored repair matte identifies an obstruction, when source identity is known and the donor is not manually relocated. Two agreeing remaining observations suffice; a single observation never does. Zero agreement retains legacy behavior. Added six focused checks without weakening the original native video assertion. New exact-head verification pending; no application export.
