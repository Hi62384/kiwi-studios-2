# Architecture and world checkpoint (2026-12-10)

Scope: architecture and world entries in docs/queued_requirements.json, plus the existing architecture/world progress documents and C# regression scenes. The queued requirements refer to original attachments rather than embedding their entire text.

## Implementation

- Constrained automatic polygon room layouts for consistent simple footprints, preserving authored perimeter walls/openings and validating shared doors and area coverage. Reject unsupported geometry instead of silently changing the footprint.
- Editable four-ramp, bidirectional diamond-style interchange for two straight authored grade-separated roads, with explicit shared junctions, source families, bounded grades, terrain/water/protected-footprint checks, and support clearances. The planner is intentionally not an arbitrary curved or multilevel freeway solver.
- Preserve linear terrain-fitted roads in generation, placement and grading; bounded linear resampling.
- Existing structure placement masks now cover projected upper-storey extensions (conservative convex hull for extensions); road diagnostics report conflicts with moved/independent structures.
- Preserve additional architectural template finish settings for city buildings.
- Bound building worker count including cancelled jobs; add distance hysteresis and stable selection; invalidate stale cached collision settings.
- Cull only irrelevant scatter mask index entries at generation time, using the actual region and margin. Keep all editable masks in the source.

## Verification

Native tests added to architecture layout, building streaming, world crossings and occupancy fixtures. The branch workflow compiles with one MSBuild worker, imports the project and runs targeted then broader sequential Godot regression scenes. No application export. Passing status is not asserted until GitHub Actions completes.

## Remaining acceptance limitations

General curved/complex interchanges and lane-level merges, arbitrary room partitioning, precise nonconvex upper-floor occupancy volumes, full collision checks across all 3D assets, and actual production-scale performance/visual acceptance still need validation. The cache budget does not cap all live full-physics geometry. Original requirement attachments should be reviewed for additional acceptance criteria.

## Continuation checkpoint

The previous run failed compilation at the typed Godot array disposal in polygon layouts. The disposal has been removed. Additional changes: polygon-footprint gable/shed roofs with welded ridge topology, approximate bounded nonrectangular hip roofs, round window cutouts and separate panes/frames, opening validation, exterior windows for irregular layouts, four-way roundabout conversion, adjustable grid frontage lots, opt-in room layouts with a corridor stair core, and automatic localized world quality findings. The CI workflow now includes targeted GL and Forward+ checks. Runtime acceptance remains pending. The full requirement text is present in the requirements array of queued_requirements.json (567 entries across both specifications); the earlier statement about unavailable detailed requirements was incorrect. Do not mark those entries verified solely on implementation or a scheduled run.

## Scalability and authoring safeguards (December 10)

- Spatially indexed millimetre-scale road nodes and region-crossing candidates; deterministic hit ordering and unique snapped labels; bounded region and road sampling, cumulative distances.
- Refuse impossible region grids before allocation; locked-region changes now inspect both old and proposed road footprints, including sampled curves, widths and node edits, plus moved settlement/forest/prop bounds.
- Reuse unchanged native road section geometry through the existing bounded architecture mesh cache, keeping editable copies independent; binary-search lane-marking path slices.
- Roundabout planning validates the retained road approaches against terrain and grade, not merely the central ring.
- Added native road network and crossing regression assertions. These follow the first successful targeted build/tests; latest revision still requires CI verification. No export performed.
