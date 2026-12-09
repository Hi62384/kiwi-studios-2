# Universal armature authoring

This is the first integrated, end-to-end rig-authoring foundation, not completion
of every advanced feature in the supplied universal-rigging specification.
It extends the existing Modeling workspace and the existing Scene skeleton actor;
there is no separate humanoid-only rigging engine.

## Fast path: Create → Bind → Pose

1. Select one or more mesh components in a Modeling tab. **Quick Rig** offers a
   fitted chain, rig templates, viewport bone drawing, or an existing armature.
2. Fit the bones using **Edit**: drag a joint, or change its rig-space head/tail
   coordinates and roll in the inspector. Connected joints stay connected unless
   explicitly disconnected. Use orthographic Front/Side/Top views for depth work.
3. Choose **Automatic**, **Smooth**, **Distance**, or **Envelope**, then **Bind**.
   Automatic chooses smooth skin weights for triangle-only meshes and rigid
   attachment for line, point, or mixed-surface components, even within one
   selection. Explicit methods remain available.
   For elongated triangle meshes aligned to a deforming chain of at least three
   bones, Automatic selects the available Heat diffusion solver; other
   triangle meshes use Smooth. This geometry heuristic is source-only and has
   not been runtime-verified.
   Weight calculation runs in a cancelable worker. The original geometry is not
   overwritten.
4. Choose **Pose**. Click a bone and use **W / E / R** handles or numeric pose
   fields. **Shift-click** adds/removes bones; drag a marquee to select a group,
   holding **Shift** to add to it. Group transforms pivot around the active bone.
   **Ctrl** snaps and **Esc** cancels a gesture. Test Bend and reset
   controls make deformation checks quick. Rest editing and posing are distinct.
5. Choose **Weight** to correct the same posed mesh without leaving the viewport.
6. Save the model, then **To Scene**. Its skeleton becomes a Skeleton Rig actor;
   meshes and points remain separate actors with the original hierarchy.

**Auto Rig is deliberately a bounds-fitted editable chain.** It does not claim
to recognize arbitrary anatomy. Quick Rig makes conservative geometry-sampled
suggestions for balanced upright humanoid, four-legged, and six/eight-legged
silhouettes, including bodies oriented diagonally in the horizontal plane. It
aligns animal templates to the sampled principal axis and adjusts joints from
nearby surface samples. Sparse polygon meshes now add deterministic,
area-weighted triangle-interior samples for fitting instead of relying only on
their original vertices. Joint targets are measured from a single rest-pose
snapshot before hierarchy-ordered edits are applied, so parent corrections do
not change the sample basis used for later joints. The resulting rigs remain editable and still need
artist review before binding; ambiguous shapes fall back to a generic chain or
the explicit template picker.

## Bones and templates

- Draw connected chains by clicking successive joints. **Enter** ends the chain;
  **Escape** clears it; right-click cancels a pending point.
- Placement modes: Inside Mesh, Surface, camera-facing View Plane with depth,
  and fixed XY/YZ/XZ construction planes. Nearby existing joints snap together.
- Edit head/tail positions, name, roll, parent, and envelope radius. The envelope
  circle can be dragged in the viewport; rebind with Envelope to recalculate.
- The **⋯** menu provides extrusion from the current tip, parent/child navigation,
  connect/disconnect, insertion, duplicate/mirror chain, unparent, delete, reset
  pose, save/load preset, detach, and exit rigging.
- Mirror creation and joint edits support X/Y/Z symmetry and an offset plane.
  Mirrored counterparts keep stable links and predictable `_L` / `_R` names.
- Templates cover humanoid/simplified humanoid, quadruped, bird, fish, snake,
  insect, spider, tail, tentacle, flexible chain, branch, long neck, hinged arm,
  shaft, slider, robot arm, and a basic rigid-assembly chain. Chain length is
  adjustable. Mechanical templates do not create constraints automatically.
- Pose mode can enable per-bone local rotation limits. The saved min/max Euler
  ranges constrain numeric edits, viewport transforms, bend diagnostics, reach,
  pose transfer, evaluated scene poses, and sampled timeline physics poses. For a hinge, constrain the hinge
  axis and leave the other axes broad. Limits are generic axis constraints, not
  a full mechanical joint graph. The same inspector can add a single-axis driver
  to a bone: map another bone's local Euler input range to this bone's output
  range. Driver dependencies evaluate source-first; cyclic drivers are rejected
  by rig validation. This is a simple remap, not a general expression graph.
  These joint-limit and driver additions are source-only and still need runtime
  verification.
- **Save rig** creates a reusable `KiwiRigPreset` resource containing hierarchy,
  rest transforms, stable authoring IDs, names, roll, mirror links and metadata.
  Load Rig approximately fits a new independent armature to the current target.

## Binding and weight correction

**Geodesic** uses weighted distances along connected mesh edges. It separates
nearby folds when straight-line weighting crosses them, and uses the same
cancelable binding worker and influence limits as the other methods.

In **Pose**, select the end bone of a connected pair and toggle **Reach**. Drag
the ring at its tip to pose both bones. Reach preserves bone lengths and stores
the resulting rotations as normal pose data. **Mirror pose** reflects the
configured bone pairs without editing their rests or bindings. Both actions
support undo. Reach operates on connected pairs with uniform bone scale.

Smooth binding combines bone-segment distance scoring, welded triangle
connectivity, per-island candidate restrictions, and anchored neighborhood
smoothing. Smoothing weights neighboring vertices by bounded inverse edge
length, reducing sensitivity to uneven tessellation, and checks cancellation
during the vertex pass. Iterative smoothing and heat diffusion reuse influence
buffers and a bounded top-weight normalizer to reduce per-pass allocation. It
is a useful initial solver, **not** an anatomical/heat-diffusion
solver or a guarantee of production-character deformation quality. Distance
and adjustable-radius Envelope remain available for different geometry.

The renderer receives real four-influence bone/weight arrays, inverse bind
matrices and a shared `Skeleton3D`. The reusable backend also supports eight
influences. Posing updates skeleton matrices without rebuilding the source mesh.
Soft binding requires triangular surfaces; line/point components can use Rigid.

- Weight mode displays the selected bone as blue → green/yellow → red influence.
- Add, Subtract, Replace, Smooth, and Clear brushes have radius/strength controls.
  **Shift+wheel** changes radius; **Ctrl** temporarily subtracts. Back-side
  painting and selected-vertices-only painting are explicit options.
- Select Vertices / Select Faces support click or rectangle regions, additive
  **Shift/Ctrl** selection, and numeric **Assign selected region**. Weight 1
  makes a region rigid to that bone. Rectangle selection is through-selection.
- Lock Selected Influence preserves that bone's values during painting and
  reweighting; normalization only redistributes the unlocked budget.
- Normalize and Fix Weights normalize/cap influences; Fix Weights also prunes
  tiny unlocked values below `0.00001`. These operations are undoable.
- Mirror Weights copies from the selected bone's side to the opposite side,
  retaining the source side. It requires matching reflected vertex positions.
  Center bones default to negative → positive. The symmetry plane controls the
  reflection.
- To copy weights between meshes with different topology on the same rig,
  select the targets first and the soft-bound source mesh last. Pick
  **Transfer** and choose **Bind selected meshes**. The transfer interpolates
  weights on the nearest donor triangle in bind space. Each operation accepts
  up to 100,000 target vertices and 100,000 donor triangles.
- **Heat diffusion** starts with geodesic bone influences and spreads them
  along connected mesh edges. It preserves stronger influences near bones
  and limits cross-fold bleeding. Both renderers passed the folded mesh
  and disconnected mesh fixtures.
- **Copy pose from rig…** copies matching named bone rotations relative to
  each rig's own rest orientation. It can also copy proportionally scaled root
  translation and relative pose scale. The operation copies the current pose
  in one undoable edit. **Match imported bone names** also recognizes unique
  names with different separators, namespaces, a Mixamo prefix, or explicit
  left/right naming order; ambiguous
  names are skipped. This source change has not yet been runtime-verified and
  does not replace full hierarchy-aware animation retargeting.
- Scene rig animation transfer also proposes unique imported-name matches and
  allows local movement on other bones to be copied separately from root motion.
  These additions are source-only and still need runtime verification.
- The fish template includes an articulated spine and paired pectoral and tail
  fins, plus dorsal and anal fins. Bird templates now have two articulated leg
  pairs, three-bone wing chains, and a fanned tail, all connected to the torso.
  These template changes have not yet been runtime-verified.
- The Snake template now generates a configurable 4–64 segment curved spine
  with a head root and terminal tail bone instead of falling back to the generic
  straight chain. This source change has not yet been runtime-verified.
- The Long neck template now builds a body root, curved configurable neck chain,
  and connected head rather than using a generic straight chain. This source
  change has not yet been runtime-verified.
- Tail and Tentacle templates now start at a connected root and generate
  distinct curved 2–32 segment chains; Tail curves backward and Tentacle rises
  from its base. This source change has not yet been runtime-verified.
- Hinged arm and Robot arm templates now create bent, connected link layouts
  with named upper/lower links; Robot arm adds a terminal tool link. This source
  change has not yet been runtime-verified.
- Branch now creates a trunk along the model's longest axis with paired,
  multi-level side branches and stable left/right mirror links, rather than
  sparse one-segment twigs. This source change has not yet been runtime-verified.
- Non-humanoid templates now also run the bounded surface-sample joint-fit pass
  on creation, matching humanoid and quadruped setup. This remains approximate
  and has not yet been runtime-verified.
- Bone drawing identifies a snapped joint in the viewport. Inside-mesh placement
  computes its exit ray in mesh coordinates, including nonuniformly scaled
  models. These source changes have not yet been runtime-verified.
- Connected new bones inherit their parent's orientation along bends. Joint
  edits and preset fitting carry the existing bone orientation forward and
  update its roll rather than resetting its axes. This is not runtime-verified.
- Validate reports invalid indices, missing bindings, nonfinite/negative weights
  and unweighted/non-normalized vertices, with the surface and first affected
  vertex in its diagnostic. It also rejects missing or duplicate bone identities
  on the armature and duplicate bone references in soft or rigid bindings before
  skin/attachment creation. **Select invalid weights** also clears
  its previous selection before reporting fresh results, and separates zero-sum
  vertices from other non-normalized weights and invalid indices. It does not
  diagnose artistic quality.
- **Select abrupt weight changes** compares each welded mesh edge's sparse bone
  influence distributions and selects vertices on both sides of transitions
  above a configurable L1 cutoff. This is a targeted inspection aid for possible
  pinches or hard seams; it does not claim to identify every bad artistic weight
  or replace volumetric binding and artist review.
- **Select disconnected influences** finds connected components above a chosen
  bone-weight cutoff, treats each mesh's largest component as its main region,
  and selects only smaller regions that meet a configurable minimum vertex
  count. This helps ignore isolated numerical specks; it is still an inspection
  aid and cannot determine whether a disconnected island is artistically wrong.
- Keep a bone posed while painting, compare rest/pose, show/hide guides, or show
  only the selected descendant chain. Turn off Compare Rest before painting.

For mechanical parts, select the part(s), choose a bone, choose **Rigid**, then
**Bind**. Components follow that bone with a preserved rest offset and no soft
skin weights. Soft and rigid parts can share one armature. They do not need to
be joined. Native model-node instantiation also supports rigid follow without
rewriting the component hierarchy.

## Persistence, undo and source safety

- Native models save authoring bones, editable weights/locks, source surfaces,
  attachments, poses and active rig workspace state. Weight strokes and region
  edits store sparse vertex undo deltas. Structural edits use bounded model
  history. Escape restores canceled gestures; bind/rebind is one action.
- Original surfaces, material slots/names, normals, UV/UV2, colors, custom vertex
  channels and morph targets are retained by the skin-generation path. Relative
  morphs are transformed as deltas. Original source resources remain unchanged.
- Existing imported skins remain intact. Adopt Imported Weights only accepts
  a verified compatible mesh-space/inverse-bind convention. Unsupported custom
  binds are retained; the user can explicitly rebind instead. Their rest
  structure is protected until adoption/rebinding.
- **Subdivide** in Object mode interpolates weights onto new vertices of a
  native soft-bound mesh. The mesh and skin update in one undoable edit.
  Supported native topology edits also transfer weights on release; locked
  channels remain fixed and per-vertex lock records follow mapped source
  corners. Changed-topology rebinds require a valid source-weight transfer.
  Imported geometry, live modifiers, morph targets, unsupported operations, or
  unmappable lock records remain protected. Move the armature or a common
  parent to place the rig.
- Deleting a bone remaps influences to a surviving ancestor/fallback bone.
  Deleting the last bound bone, or deleting an armature while leaving its bound
  meshes behind, is refused. Detach or select the complete assembly first.
- Scene bone channels use the existing keyframe system, curves and timeline.
  In Scene, select the Skeleton Rig and enable **Bones / B**; **I / ◆ Pose** keys
  the selected bone. Bones/guides/heatmaps are editor-only.
- **Joint flexion limits** apply to every bend in the selected IK chain,
  including chains of three to eight bones. **Individual joints** opens a
  range override for a specific bend. The scene and physics use the same
  solver. The inspector, Undo, Redo and reopening the scene were verified
  in both renderers.
- Scene instances own their bone structure and animation. Saving a changed
  source skeleton refreshes linked rig actors, maps animation channels and
  poses by stable ID, unique normalized name, then conservative reciprocal
  geometry similarity, and preserves unmatched poses as recoverable orphans.
  Ambiguous or deleted channels remain on their old IDs and produce warnings;
  they are never silently redirected. Linked mesh bind signatures refresh with
  the saved model. This source update has not been built or runtime-verified.
- Imported bones receive deterministic IDs from their skeleton-node path and
  full rest-space hierarchy, including each bone's rest transform. Legacy saved
  model documents backfill IDs from the component identity and the same
  rest-space data. This lets distinguishable same-named branches retain their
  identity after bone-array reordering. Exact duplicate bones still need an
  index tie-break because their source data contains no stable distinction.
  Scene bone-pose tracks address them by those IDs. Existing
  numeric-index tracks and pose dictionaries remain readable; the first pose
  edit migrates them to ID keys inside the same undoable edit. Scene animation
  transfer resolves either ID or legacy index on each rig. Source-save refresh
  remaps changed rests/hierarchies conservatively and keeps unresolved channels
  recoverable; deleting/recreating a bone with no reliable identity match still
  requires manual retargeting. Source changes are not yet built or
  runtime-verified.
- Vertex-mode Move/Rotate/Scale supports native soft-bound meshes: the live drag
  previews the rest mesh, then transfers weights and locked influences on release
  as one undoable edit. Imported geometry, morph targets and live modifiers stay
  restricted. The implementation is not yet built or runtime-verified.
- Weight jobs are canceled/joined on document switches or workspace close.
  Results from changed documents or active uncommitted edits are discarded.
  Soft binding is limited to 100,000 raw source vertices and 3 million
  vertex/bone pairs per selection; over-budget requests explain the limit.

Source update: geodesic bind preparation stores cached mesh-edge lengths as
single precision values, matching Godot's vertex precision and reducing the
extra edge-cache memory by about half. Cancellation is checked while building
that cache and while scanning each bone's surface seeds, so a canceled bind can
leave those loops promptly. This source-only performance change is not yet
runtime-verified.

Source update: geodesic bind cancellation is also polled during bone-seed queue
insertion and within high-valence adjacency scans, so cancellation latency is
not proportional to one unusually large seed set or vertex neighborhood. This
source-only responsiveness change remains unverified.

## Explicit remaining scope

Hierarchy alignment now validates bound descendants after all selected roots move.
It rejects a soft-bound mesh moving relative to its armature, allows the mesh and
armature to move together, and updates rigid attachment offsets in the same
history transaction. A focused Godot fixture exercised all three paths with a
lightweight session, including a later soft-binding rejection after a rigid
attachment update has been staged. A full-session undo/redo regression was
added but has not yet been run in the complete workspace.

Rigid attachment completion now preserves small intentional movements when
the armature remains stationary instead of treating them as approximately
unchanged. A focused Godot fixture checked a 0.000001-unit move; the full
workspace regression remains unverified. A single-worker full-project build
with a 768 MB managed heap limit ran out of memory before compilation finished.

Object-mode transform gestures now allow a soft-bound mesh to be selected with
its moving armature (or an ancestor that moves the armature). Moving the mesh
alone remains blocked, and final relative-transform validation still applies.
A focused Godot fixture checked the guard including a locked armature; a real
viewport move, undo and mesh-alone rejection regression was added but has not
been run.
The same preflight now checks soft-bound descendants of a selected parent, so
an invalid drag is rejected before preview rather than rolling back on release.
It allows the drag when the armature also moves with the selection. A focused
Godot fixture covered both cases; the viewport regression remains unverified.

Material-split surfaces now retain a shared source-surface identity. Weight-region selection expands to matching vertex copies on those surfaces, so selected-only painting, region fills and influence locks can address the same original vertex together; independent coincident source surfaces remain separate. A focused Godot fixture checked selection expansion and the independent-surface guard. Full interactive painting and undo after a split still require verification.

Automatic UV unwrap of imported soft-bound meshes now transfers skin influences and locks using the rebuild's exact original corner indices. This covers distinct weights on coincident corners even when the source has no UV channel. A focused Godot fixture checked the source rebuild and transfer with two bones and a vertex lock; the full unwrap command and undo/redo regression remains unverified.

The same exact-corner transfer now supports imported skin shading, hard-edge marks, winding changes and compatible triangle pairing or vertex connections without merging coincident weights. Source-surface correspondence is checked before applying the mapping. Focused Godot checks covered smooth shading and flipped winding on a UV-free two-bone seam with a locked influence; full editor command and history behavior remain unverified.

Those surface-preserving edits now retain logical material-slot mappings when several skin surfaces share a slot or use sparse slots. Transfer follows the original surface order, so different surfaces keep their own weights. A focused Godot fixture checked two surfaces sharing slot 2 with different bone influences; a full session undo/redo regression was added but has not been run.

An existing weight-region selection now follows a material split and its undo/redo using the immediate surface mapping, provided the vertex domains still match. Selection entries for unrelated replacement geometry are cleared instead of being applied to different vertices. A focused Godot fixture checked forward, undo and redo remapping and unrelated replacement; the complete viewport interaction is still unverified.

A focused Godot fixture now also exercises the viewport source-tracking code through split, undo, redo and removal of a binding. Another fixture exercises the actual selected-only paint and packed-weight assignment routines on both split copies, including applying the before/after patches. These checks use a small isolated project; pointer gestures and the full workspace history remain unverified.

Newly generated native rig sources now record the original material slot for each render surface, including sparse or reordered slots. Bound material overrides can therefore select the correct material after binding. A focused Godot fixture checked a mesh using only its second slot; the full binding UI and existing saved bindings still need separate verification. Boolean-generated sources with their own material sets are not remapped by this path.

For older native bindings without stored slot mapping, viewport and scene actor material overrides now recover the mapping only when the saved source exactly matches the editable mesh. The result is cached per visual and does not alter a shared source mesh. If the geometry does not match, the source's own material remains in use. A focused Godot fixture checked two components sharing a source with different slots and the mismatched-geometry fallback; complete scene and viewport workflows remain unverified.

The recovered-slot cache now includes face topology as well as material assignments, so reordering faces on the same editable resource invalidates the old mapping. A focused Godot fixture checked that a visual returns to its source materials when the edited topology no longer matches the saved binding.

Before the first native rigid or weighted material rebuild, the binding source is now compared with the editable render using packed channel and LOD contents rather than only their hashes. Rigid sources with skin channels are also rejected instead of discarding them. A focused Godot fixture checked a UV mismatch and reran the rigid and weighted material cases. Later edits to an already repartitioned source still use its stored native geometry signature.

Selection remapping now indexes split surfaces by their source surface, and influence-lock copying uses the same kind of index. This avoids scanning every output surface for every selected or locked vertex. Focused Godot checks reran selection undo/redo and lock preservation; large-mesh interactive performance still requires measurement.

Material reassignment can now match native and imported faces that use separate vertices at the same position, provided the faces themselves remain identifiable. The source vertex arrays and their independent weights are retained; overlapping faces with conflicting target materials are still rejected as ambiguous. A focused Godot fixture checked a UV seam whose coincident vertices have different bone influences.

For imported triangles that overlap exactly, distinct per-corner UVs can now identify which source face receives each material. The original source vertex channels, blend shapes and skin arrays remain attached to their faces. If the UVs do not uniquely distinguish conflicting assignments, the edit is still rejected. A focused Godot fixture covered overlapping UV-separated triangles with different blend-shape offsets and bone influences.

The same UV-aware matching now applies to native skinned faces, including triangles produced from polygon faces. A focused Godot fixture checked overlapping triangles with different UVs and bone influences, as well as rejection when their UVs are indistinguishable. Full editor undo and interactive painting for this case remain unverified.

Imported overlapping faces can also be identified by their authored corner normals or vertex colors when UVs alone are identical. Matching uses all available retained corner attributes and continues to reject indistinguishable conflicting faces. Focused Godot fixtures checked normal-only and color-only disambiguation.

Native skinned face matching now also considers authored corner normals and vertex colors when available, accounting for render-channel quantization. A match must remain unique; near-identical ambiguous attributes are rejected. Focused Godot fixtures checked normal-only and color-only cases with distinct bone influences.

Weight diagnostic selections, region assignment, selected cleanup, and region influence locks now expand selections to include matching copies created by material splits. This covers selections created by diagnostics as well as viewport gestures. A focused Godot fixture checked that region-weight assignment prepares changes for both copies; the diagnostic dialogs and complete editor history remain unverified.

The abrupt-weight diagnostic now also compares coincident seam copies and selects both sides when their influences differ beyond the chosen threshold. It reports seam mismatches separately from edge transitions and leaves weights unchanged for inspection. Repeated entries for the same bone are combined when comparing weights. A focused Godot fixture checked a mismatched seam and equivalent influences stored in different slots; full diagnostic-dialog interaction remains unverified. Very dense meshes exceeding the inspection budget are skipped with a message.

**Match selected seam weights** explicitly averages the selected coincident render vertices within each mesh. It preserves locked influences and skips an entire group when locks conflict or a selected member has malformed weights. A focused isolated Godot fixture checked averaging, application and restoration of the sparse weight patches, lock conflicts, and invalid-member protection. The complete workspace gesture and history integration remain unverified.

Seam matching now combines the constraints from every selected copy before normalizing: compatible locks guide unlocked copies to the shared value, while inconsistent locks still reject the group. The discontinuity diagnostic compares each seam copy with the other copies, so opposing differences can be found even when both are close to the first copy. Its comparison and selection budgets are reported if reached. Focused isolated Godot checks passed compatible and incompatible locks, real welded topology, and the three-copy diagnostic case; full workspace interaction remains unverified.

- Reliable anatomical inference beyond the conservative humanoid, quadruped and
  multi-legged geometry-assisted silhouettes. Viewport multi-bone selection and
  group pose transforms are implemented. Humanoid finger/toe templates and
  named diagnostic poses already exist.
- Weight transfer now covers the supported native soft-bound topology edits,
  including subdivision, weld/smooth, bevel, inset/extrude, connect/collapse/
  bridge/slide, face duplication/deletion, and shading or winding changes.
  Imported geometry, blend shapes, live modifiers, unmappable per-vertex lock records, unsupported
  operations, and large outputs remain guarded. Automatic animation remapping
  is implemented for saved source-rig updates, but broader rebinds and ambiguous
  identity cases still require manual retargeting.
- Full volumetric bind solving and broader automatic detection of suspicious
  artistic influence regions remain open. Current diagnostics select invalid
  weights, distant influences, disconnected bone regions, abrupt neighboring
  transitions, and isolated per-bone spikes or gaps; they are inspection tools,
  not an automatic repair pass. Bone influence locks and per-vertex/region
  influence locks already exist and participate in normalization and rebind
  transfer.
- Additional control-rig primitives and broader animation retargeting. The
  Scene Workspace can import matching Skeleton3D position, rotation and scale
  pose tracks from an AnimationPlayer clip into a rig actor; this source path
  samples linear/cubic tracks at a chosen rate and preserves stepped tracks.
  Imported channels are converted through source and target rest frames and
  target bone proportions. Unique names are preferred; unambiguous hierarchy
  and rest-shape matches can map renamed bones. Imported keys, clip-length
  extensions and linked-child timing updates form one undoable operation. This
  source path is not runtime-verified and currently requires direct bone-pose
  channels. The import dialog now exposes per-bone overrides, shows the target
  selected by automatic matching, and allows explicit target assignments or
  skipped bones; destination assignments remain unique, and a changed target
  rig invalidates the open dialog rather than reusing stale bone indices.
  A shared target selector avoids creating a full target-bone menu for every
  source row. Overrides are applied only to the chosen clip and do not mutate
  the imported source rig.
  Persistent keyframed IK chains,
  actor-linked targets/poles, per-joint flexion limits, chain solve ordering,
  and mechanical angle-to-rotation/linear-travel drivers are available.
- Generated skin meshes now retain per-surface source LOD index tables because
  binding preserves the vertex domain; mirrored mesh-to-rig transforms also
  reverse each LOD triangle's winding. This source change is not runtime-
  verified. Immutable originals are retained. Full dense-mesh, custom-channel
  and morph-animation production certification remains work; do not assume
  every imported asset convention is editable. Weight-pick CPU geometry is
  cached per stroke, but very dense brush interaction has not been
  performance-certified.
- M2DO/Morphable Image appearance integration and interchange rig export are not
  added. The data and solver consume ordinary meshes so those systems can reuse
  the same rig foundation later.

## Validation

Focused Godot 4.6.1 native Forward+ tests cover algorithms/data safety, actual
viewport mouse gestures, threaded binding/cancellation, GPU deformation versus
CPU picking, weight regions/locks/sparse undo, original surface/morph attributes,
rig presets, model/scene roundtrips, affine hierarchies, bone keyframes and rigid
attachments. Existing modeling, scene, shader, image and app smoke suites are
also exercised. Final logs/reports are under `.godot/verification/rig_authoring_*`.
No application export is needed or performed.

Validation on Windows with Godot 4.6.1 / native Forward+ (2026-10-22):

- **114 focused rig checks passed:** 68 data/algorithm checks, 30 viewport/workflow
  checks and 16 scene/animation checks. Latest report:
  `.godot/verification/rig_authoring_validated.json`.
- **16/16 regression scripts passed**, including the rig suites, five existing
  modeling suites, actor types, scene persistence, shader materials, image
  selection, text interactions, full application smoke, scene viewport tools and
  scene-tab/remote transforms. Report:
  `.godot/verification/rig_authoring_final.json`.
- Headless editor import/compilation and final script compilation passed. Native
  screenshots are under `.godot/verification/model_workspace/`.
- The new rig suites have no script errors or shutdown leaks. Godot's existing
  Windows certificate-store warning remains. Older actor-type, scene-data and
  shader-material fixtures still log their existing teardown resource warnings;
  the latter two also deliberately compile invalid shaders in negative tests.

```powershell
python scripts/actors/tests/run_regressions.py --godot PATH_TO_GODOT --renderer forward_plus --report rig_authoring_verify rig_authoring_core_test rig_authoring_viewport_test rig_authoring_scene_test
```

**Attach Existing Rig** in Quick Rig lets users select an armature with bones
and bind the selected mesh components with the chosen weighting method. It
also gives direct access to saved rig presets. Attaching to an armature and
undoing the new binding passed through the native Model Workspace in both
renderers. See `.godot/verification/queued_attach_*_rig_ui_test.log`.

## Scene inverse kinematics

A Skeleton Rig actor has an **Inverse Kinematics** section under
**Properties**. Pick the tip of a connected two-bone chain, then set its
rig-local target, bend direction and influence. Those three values can be
keyframed. The constraint evaluates after the authored bone channels, so
turning it off reveals the original pose. The solver handles one connected
chain with positive uniform bone scale.

Use **IK Chains** to add multiple connected two-bone constraints to the same
actor. Each chain has an independent tip, target, bend direction and
influence. Enabled, target, bend and influence support keyframes. Chains solve
in their listed order after the authored pose and any existing single-chain
constraint. Use the chain selector's **↑ / ↓** buttons to change solve order;
the change is undoable and leaves each chain's animation intact. Removing a
chain also removes its animation, and undo restores both. Targets and poles can
be authored in rig-local space or linked to scene actors.

Source update: the IK Chains inspector now has **↑ / ↓** controls to change the
solve order. Reordering preserves the chain's keyed values and is stored as one
undoable edit. This UI change has not been built or runtime-verified.

The native scene fixture exercised the inspector, measured the skeleton tip
at the keyed and interpolated positions, undid the constraint and reopened
the scene successfully in Forward+ and Compatibility. See
`.godot/verification/queued_ik_verified_*_rig_authoring_scene_test.log`.
The separate multi-chain build tested two simultaneous tips, inspector key
insertion, removal undo and scene reopening in both renderers. See
`.godot/verification/queued_multichain_project/.godot/verification/queued_multichain_*`.

Each two-bone chain can keyframe its minimum and maximum flexion in
degrees. Zero degrees is fully extended. Increasing the minimum keeps the
joint bent, while decreasing the maximum prevents it from folding too
far. The solver clamps the target's reach using the bound angle and the
two segment lengths, then blends the solved pose by the chain influence.
Both renderers measured the authored limits, reopened keyed values and
restored the free reach with undo. See the `queued_flexion_*` reports.

A chain can use scene actors as its target and pole. The solver reads each
anchor's authored world transform after ordinary parenting and keyframes,
before remote transforms and physics. It converts the target and pole
to the rig's local frame. When an anchor's clip is inactive or the actor
is unavailable, the corresponding local value takes over. Scene
instancing remaps anchor IDs with the other actor references. The
`queued_goal_links_*` fixtures checked live pole direction, interpolation,
scene reopening and ID remapping in both renderers.

Physics samples these same authored chains at the requested simulation
time. The native rig fixture compares the physical target pose against
the viewport skeleton before and after reopening the scene. See the
`queued_rig_physics_*_rig_authoring_scene_test.log` results.

**Bones in chain** extends reach to three through eight connected bones
where the rig has enough connected ancestors. The solver preserves segment
lengths and applies the bend direction or linked pole. Two-bone chains
keep their individual flexion limits. Both renderers verified a four-bone
target, undoing the chain length, interpolated keys, physics agreement,
and the saved scene round trip in `queued_long_ik_*_rig_authoring_scene_test.log`.
Pose and animation transfer can normalize Blender deform-bone prefixes and a
small set of common anatomical synonyms, including pelvis/hips, thigh/upper
leg, shin/calf/lower leg, and forearm/lower arm. Matching still requires a
unique source and target and preserves left/right. Source-only; full automatic
retargeting and runtime verification remain open. Side suffixes followed by
a Blender duplicate index (such as `finger.L.001`) are now recognized while
the index remains part of the match. This addition awaits runtime verification.
Pose copying and scene animation transfer also extract rotation from
orthonormalized rest bases, so rest scale does not contaminate the transferred
rotation. These changes are source-only.
Imported-name matching is selected by default in the pose-copy dialog, which
now reports target bones it could not use. Scene animation transfer reports
unmapped animated source bones. These UI changes are source-only.

Automatic pose copying now also walks matched parent branches. Repeated bone
labels (including import-generated labels such as `Twist` and `Twist 2`) can be
transferred when corresponding parents are uniquely matched and each label is
unique among that parent's children. Generated numeric suffix handling is a
last-resort, branch-local match; ambiguous siblings are skipped rather than
guessed. `rig_authoring_core_test.tscn` verifies this with reversed branch
ordering and distinct source rotations in both renderers. Reports are
`.godot/verification/final_rig_context_compat.json` and
`.godot/verification/final_rig_context_forward.json`.

Four-track verification (2026-12-01): all 17 modeling, rig authoring, Transform
Image 2D, scene-actor and morph suites passed with Compatibility rendering in
`.godot/verification/four_model_final.json`; focused geometry, rig-core,
rig-scene, morph-render and advanced-morph suites also passed with Forward+ in
`.godot/verification/four_model_forward.json`. Automatic anatomy inference
and retargeting across genuinely unrelated hierarchies remain limited; use the
explicit retarget map for those cases.

Source update: Modeling Workspace's Copy Pose dialog can load the same saved
path-based `.tres` rig-retarget map used by Scene Workspace animation transfer.
Mapped hierarchy paths override pose matching; unmatched destination bones
continue through automatic matching. This source update has not been runtime
verified.

Source update: the Copy Pose dialog can now save its current automatic and
manual bone correspondence as that reusable map format. Saved entries use
unique hierarchy paths and topology-only signatures, and respect the selected
bone scope. Source-only change; runtime verification is still outstanding.


Source update: optional normalized bone-name matching recognizes equivalent zero-padded numbered segments such as spine.001 and spine1. Existing uniqueness checks still leave ambiguous names unmapped. This change awaits runtime verification.
Source update: copied whole-vector rotation tracks now sample the evaluated source at up to 60 Hz before rest-frame conversion, matching the existing separated-channel approach. Consecutive Euler results are unwrapped to avoid spurious full turns. Key budgets still apply; high-frequency motion is approximated and runtime verification remains outstanding.
Source update: animation transfer samples stored tracks directly instead of transient inspector previews, and preserves step interpolation for sampled whole-vector rotation tracks. Separated channels remain sampled approximations. Runtime verification is outstanding.
Source update: rig animation retargeting now checks midpoint error after rest-frame conversion and inserts an extra linear key only where the converted curve differs from its sampled chord beyond a channel-specific tolerance. Step segments skip refinement, and key arrays are searched logarithmically when detecting them. This improves nonlinear/eased retarget fidelity without doubling keys on linear stretches. Runtime and key-budget behavior remain unverified.
Source update: the scene animation-transfer dialog now checks bone identities, hierarchy, rest transforms, lengths, and the set of animated source bones before applying a mapping. It asks the user to reopen if those change while the dialog is open. This change awaits runtime verification.
Source update: Quick Rig offers an optional humanoid template suggestion when selected geometry has an upright, roughly balanced head, torso, arm and leg distribution. Ambiguous geometry keeps the generic chain and manual options. This is a conservative heuristic, uses bounding-box template fitting, and awaits runtime verification; general anatomy detection remains incomplete.

Source update: Quick Rig can now also suggest the existing Fish template for a clearly elongated horizontal mesh with a dense centered body and sampled geometry at both ends. Short, upright, sparse, or ambiguous shapes keep the generic/manual path. This remains a bounded silhouette heuristic, not general species recognition, and awaits runtime verification.
Source update: the suggested humanoid rig applies a bounded local cross-section estimate to initial joint positions using up to 30,000 selected surface vertices; connected joints remain editable. Sparse samples fall back to the template, corrections are capped, and the user should inspect the fit before binding. General anatomy detection and runtime verification remain open.
Source update: all three humanoid templates now use the optional geometry-based initial joint fit when usable selected mesh samples are available. Sampling windows and maximum corrections scale with each bone, reducing interference from nearby geometry on small bones. The fit is approximate and unverified.

Source update: automatic retarget matching can now resolve repeated, differently named sibling branches when their scale-free spacing and bone proportions give a unique mutual best match. Symmetric or low-confidence branches remain unmapped for explicit retarget maps. Source-only change; runtime verification is outstanding.

Source update: after existing name and sibling-topology matches, scene rig
retargeting now compares unmatched descendants in the rest-space frame of
already matched bones. This can bridge rigs with inserted helper/twist bones
when the geometric correspondence is a clear mutual best match. Symmetric,
singular, non-finite, or low-confidence candidates remain unmapped for the
explicit retarget map. Source-only; runtime verification is outstanding.

Source update: native weighted topology edits no longer require unlocking global bone influences. New vertices preserve each locked bone's barycentrically interpolated weight and normalize only unlocked influences into the remaining budget. Per-vertex influence locks propagate when at least half of a generated vertex's barycentric support comes from corners locked to that bone; the interpolated channel values remain fixed, while untouched exact source corners retain their lock records. Unmapped locked corners and locked channels that cannot fit the target influence count still fail without committing the edit. Rebind installation retains mapped lock records for changed topology and only overlays old per-vertex values when the source mesh is unchanged. This change awaits geometry and runtime verification.

Source update: model-to-scene rig creation now repairs missing or duplicated bone IDs before storing the scene skeleton. Unique authored IDs are preserved; generated IDs use scoped hierarchy paths, and ambiguous paths receive a deterministic-in-this-order suffix. Copied skin bindings, rigid attachments, and lock metadata are remapped to the repaired skeleton IDs without changing influence indices. This prevents duplicate IDs from collapsing bone tracks or disconnecting model skin data. This change awaits runtime verification.

Source update: generated IDs for bones without usable authored IDs now include
their scoped ancestry, rest transform, and length. Same-named siblings with
different rest-space placement therefore keep their generated IDs when the
serialized bone array is reordered. Truly identical duplicate bones still need
an index tie-breaker because their source data contains no stable distinction.
This source change awaits runtime verification.

Source update (2026-12-01): sparse rig-weight patches now skip surfaces and vertices that no longer exist after topology changes, and discard invalid bone indices and non-finite/non-positive patch weights. Raw snapshots remain exact for undo. Runtime verification remains outstanding.

Source update: the shared rig surface graph now merges duplicate vertices with
mesh-scale-aware 64-bit quantization relative to the transformed bounds. This
avoids fixed-resolution collapse on tiny meshes and integer overflow at large
coordinates; exact-position fallback is retained when quantized coordinates
exceed the safe integer range. Average edge length is now accumulated from the
deduplicated adjacency graph, removing a second full edge dictionary from this
memory-sensitive bind path. The change is source-only and awaits binding,
painting, and large/small-scale geometry verification.

Source update: mechanical bone drivers can now map a source bone's local Euler
angle range to either a target bone's rotation axis or translation axis. The
translation mode defaults to a short travel range and is suitable for piston
and slider rigs; changing the driver mode and its defaults is undoable. This
source change has not been runtime-verified.

Source update: automatic binding rejects non-finite mesh geometry, singular
mesh-to-rig transforms and invalid or cyclic bone rest hierarchies before
producing weights. Invalid length/radius values use finite mesh/bone-scaled
fallbacks instead of collapsing all influence onto bone zero. The bind job now
reports the invalid-input condition without installing partial weights. This
source change has not been built or runtime-verified.

Source update: when a saved model changes a linked skeleton component, its scene
Skeleton Rig now refreshes from the saved bone hierarchy. Stable IDs carry
animation tracks and poses across bone reordering. If IDs change, unique
normalized names are matched first, followed by a strict reciprocal rest-pose
geometry match for unambiguous renamed or reparented bones. Removed poses and
unmatched animation remain under their original IDs rather than being
redirected to an ancestor, so the data is recoverable if the bone returns.
Linked mesh actors receive the updated bind signature and rebind to the refreshed
Skeleton3D. Model saves that do not change the bone array no longer rebuild the
scene skeleton. This change has not been built or runtime-verified. The Bone
Pose inspector displays a warning when tracks or authored poses are waiting on
bones that are absent from the saved model.

Source update: scene animation retargeting now combines whole-vector and
separated component tracks when both animate the same bone channel. Previously
the whole-vector path could mask component edits. Sampling preserves mixed
smooth and stepped channels, inserting a close pre-jump hold for discontinuities
instead of applying one component's step mode to the entire vector. This change
has not been built or runtime-verified.

Source update: normalized retarget matching now recognizes common Biped/FBX
prefixes and additional conventional joint labels (arm upper/lower, wrist/palm,
ankle, toe base and cranium). Left/right markers and numeric segment suffixes
remain part of identity, and the existing unique-match rule prevents aliases
from silently pairing ambiguous bones. This source change has not been built
or runtime-verified.

Source update: Weight diagnostics now include **Select isolated weight spikes and gaps**. It compares each vertex's per-bone influence against the mean of its connected mesh neighbors, includes both unexpectedly high and unexpectedly low values, and selects the affected vertices without modifying weights. The scan is bounded to the same 4,096-vertex selection cap and uses sparse per-vertex influence slots. This source-only addition awaits large-mesh and runtime verification; it does not replace the need for a full volumetric binding solver.
Source update: the rig-template **Chain joints / limb segments** control now changes insect and spider rig generation. It creates 1–12 articulated segments after each upper limb and scales leg reach from the same parameter, capped to keep the generated silhouette within a useful bound. Quadruped and bird limb structures retain their existing templates. This makes long-legged variants available without a new template, while remaining an approximate starting rig. Source-only; fit, naming, and binding behavior are unverified.

Source update: the rig weight heat-map preview now blends its diagnostic tint over the source vertex-color channel instead of replacing authored vertex colors. Meshes without a color channel use white as the preview base; authored transparent colors are preserved as well. This only changes the generated diagnostic preview mesh; the source mesh and stored colors are untouched. Source-only; runtime appearance and color-array format compatibility have not been verified.

Source update: reusable rig presets now retain the rig's structural metadata and
receive fresh bone IDs every time they are instantiated. Reciprocal mirror links
are remapped to the new IDs; unresolvable links are cleared. Bone names,
hierarchy, rest transforms, drivers, constraints, and per-bone metadata are
otherwise copied from the preset. This prevents two instances of one preset from
sharing bone identity. Source-only; save/load and editor behavior have not been
runtime-verified.
Preset save now captures the rig once and reuses that resource for both the save
picker and file write, avoiding a second deep copy of all bone data. This change
has not been runtime-verified.
Mirror-weight cleanup now uses a bounds-relative spatial hash and nearest-candidate
lookup instead of one fixed world-space rounded key. This prevents distinct
nearby vertices from overwriting each other and scales the match tolerance to
the mesh and float precision at its world offset. The symmetry-plane exclusion
epsilon uses the same scale-aware tolerance. Each selected mesh now matches only
against itself, so coincident separate meshes cannot supply each other's weights.
Source-only; dense, tiny,
non-finite, large-coordinate and multi-mesh mirrored-weight cases remain
unverified.

Smooth/geodesic weighting now applies its per-island supported-bone restriction
to the zero-score fallback as well as ordinary scoring. This prevents a vertex
with no surviving scores from falling back to a globally nearest bone on a
disconnected neighboring island. If malformed inputs provide no supported
deform bone for an island, binding now fails instead of assigning a weight from
another island. Runtime weighting behavior remains unverified.

Source update: the skin-weight compute entry point now enforces the existing 100,000-vertex and 3,000,000 vertex/bone-pair limits before geometry or distance allocation, including direct worker/API calls that bypass the import dialog. Non-triangle surfaces are rejected before processing. Runtime behavior remains unverified.

Source update: rig binding geometry extraction now polls the job cancellation token while scanning vertices, building adjacency, and labeling connected islands. A canceled geometry build returns before weight distances are allocated; responsiveness remains unverified at runtime.

Source update: rig surface graph construction now collects temporary adjacency in lists, then sorts and uniquifies each neighbor list before island labeling. This removes a per-vertex HashSet and reduces object/bucket overhead for bounded large-mesh binds; memory and timing remain unmeasured.

Source update: rig geometry welding now searches adjacent spatial cells and confirms Euclidean distance against the scale-relative tolerance. Nearby shells within one rounded cell are no longer joined automatically, while valid near-coincident vertices across cell boundaries can still connect. Runtime graph topology remains unverified.

Source update: rig geometry rejects empty meshes, missing vertex arrays, incomplete triangle lists, and out-of-range indices before adjacency indexing. Malformed imported surfaces now return invalid geometry instead of throwing from the bind worker; importer compatibility remains unverified.

Source update: two-bone and longer-chain reach solving now checks hierarchy consistency, finite transforms and solved rotations before applying changes. Scene and physics chain updates stage their blended poses before committing them. These checks are source-only and need runtime verification, including imported rigs and physics sampling.
The graph build also rejects inputs with fewer than three usable vertices or no connected triangle edges.

Source update: rig weight-paint smoothing and influence-region analysis now stop cleanly when topology extraction returns invalid geometry; they no longer index missing adjacency arrays from malformed bindings.

Source update: cached rig adjacency now records the source Mesh instance ID and mesh-to-rig transform. Replaced meshes and changed bind transforms rebuild the graph instead of reusing an incompatible cached topology; same-instance in-place Mesh mutation is not separately fingerprinted.

Source update: pose and animation retargeting now accept finite, nonsingular mirrored rest bases. Both paths canonicalize reflected orthonormal frames before quaternion extraction and retain signed scale ratios, avoiding invalid quaternion creation from determinant-negative bases. Mirrored-rig runtime fidelity is unverified.

Source update: weight-paint pointer events interpolate bounded screen-space dabs using the projected brush radius, and release paints the final segment. Stroke undo remains one gesture; each event emits one change notification. Sampling is capped at eight dabs per event, so exceptionally fast/long jumps may still leave gaps. This change is unbuilt and unverified.

Source update: when mirroring a bone whose parent is outside the duplicated selection, the new bone now attaches to the parent's existing mirrored counterpart when available; an unpaired parent remains shared. This supports drawing mirrored child bones one at a time. Source-only and unverified.

Source update: duplicated bone chains carry the original rest orientation; reflected chains reflect the frame while restoring handedness and preserve the resulting roll relative to their chosen parent. This source change is unbuilt and unverified.

Source update: chain duplication orders selected bones parent-first before copying, independently of selection order, and rejects a cycle wholly inside the selection. This change is unbuilt and unverified.

Source update: symmetry drawing names new off-plane pairs with _L/_R suffixes, keeps numeric disambiguators before the suffix, and avoids creating overlapping pairs for bones on the symmetry plane. This is unbuilt and unverified.

Source update: mirrored weight cleanup can use matching vertices from another selected mesh bound to the same armature, preferring the same mesh when available. A target lacking a required mirrored influence is skipped rather than receiving a partial transfer. Select both components for cross-mesh mirroring. Source-only and unverified.

Source update: weight mirroring now searches other meshes bound to the active armature as read-only sources, while changing only selected targets (or all bound editable targets if none are selected). The prior note requiring both components to be selected is superseded. This change is unbuilt and unverified.

Source update: cross-mesh weight mirroring filters read-only source meshes by their reflected target bounds before loading vertex arrays, reducing unnecessary memory use on rigs with many unrelated parts. This optimization is unbuilt and unverified.

Source update: Weight mode exposes the rig symmetry plane as Mirror brush. Painting a bone with a mirror_id also paints its paired influence at the reflected brush position on the active mesh targets, within the same undo gesture and selection/lock rules. Separate components must both be active targets. Posed asymmetric geometry may not mirror precisely. This source change is unbuilt and unverified.

Source update: Mirror brush also reflects the same influence for an unpaired bone whose rest head and tail lie on the symmetry plane. Unpaired off-plane bones remain unchanged on the opposite side. This is unbuilt and unverified.

Source update: mirror matching skips invalid nearby source vertices while searching for another valid match, and Weight mode offers Mirror selected weights for an explicit target region. This remains unbuilt and unverified.

Source update: rig symmetry, display and brush settings are captured per model workspace; switching tabs also retains the active weight-region selection. The potentially large region stays in the tab session rather than the saved model's workspace metadata. This change is unbuilt and unverified.

Source update: during a weight-paint stroke the brush outline uses the projected hit-point radius and shows a reflected outline for a paired or centerline bone when symmetry is enabled. Idle outlines still use the existing estimate. This is unbuilt and unverified.

Source update: Weight mode raycasts against cached posed geometry at most 20 times per second while hovering, so the brush and mirrored outlines can use the actual projected radius before painting. A stale hit falls back to the existing estimate. This is unbuilt and unverified.

Source update: Reset selected pose now resets every selected bone in one undoable action; Reset entire pose remains unchanged. This is unbuilt and unverified.

Source update: binding method, chain joint count, and test-pose axis now follow the model workspace state when switching tabs or saving a model. This change is unbuilt and unverified.

Source update: automatic smooth/geodesic/heat binding assigns an otherwise unsupported disconnected island its nearest deform bone rather than failing the entire bind. Existing supported islands retain their prior isolation rules. This supersedes earlier notes that treated every unsupported island as malformed; it is unbuilt and unverified.

Source update: an otherwise unsupported disconnected island can use nearby deform bones as well as its nearest one, within an edge/envelope-based distance band. This allows a large disconnected shell to bend instead of forcing every vertex onto one bone. This heuristic is unbuilt and unverified.

Source update: the scene rig inspector offers Key all bone poses, capturing position, rotation and scale for every bone at the current time in one undoable action. Existing legacy index paths are migrated like single-bone keying. This is unbuilt and unverified.

Source update: Key all bone poses now edits a single animation snapshot and sorts tracks once, including separated component tracks, instead of cloning and restoring the whole animation for every channel. This source-only performance change is unbuilt and unverified.

Source update: Key all bone poses indexes existing animation tracks once while sampling, including previews, legacy paths and separated channels, rather than rescanning every track for each bone channel. This is unbuilt and unverified.

Source update: selected-bone and all-bone keying sample their input at the timeline playhead's clip-local time, rather than relying on a possibly stale last-rendered actor time. This is unbuilt and unverified.

Source update: bulk pose keying leaves an existing legacy track at its original address when a stable-ID track for the same channel already exists, avoiding an ambiguous merge. This source change is unbuilt and unverified.

Source update: scene rig inspection now offers Reset selected bone pose, restoring the bone's local rest transform through the existing undo/keyframe path. Pose commits compare against the current clip-local playhead time. This is unbuilt and unverified.
Source update: Quick Rig also recognizes a strongly elongated, narrow silhouette with continuous sample coverage along its principal body axis and suggests the existing Snake chain. The generated chain is rotated to that detected horizontal axis before surface fitting. This remains a conservative silhouette heuristic and awaits runtime verification.

Imported weld follow-up: soft-bound imported meshes can merge vertices with different unlocked bone weights. The result averages once per topology vertex, keeps every render corner on the same weight row, preserves the union of local locks and matching global locked values, and rejects conflicting locked values or ambiguous per-corner weights. Blend-shape displacements are likewise averaged across merged vertices. A low-memory isolated Godot session probe exercised the weighted weld and conflicting-lock cancellation; the full workspace suite remains unverified.

Bone naming: duplicating a chain retains the original left/right suffix and appends “ copy”; mirroring swaps _L/_R and .L/.R suffixes, including lowercase variants and matching semantic roles. The name helper passed an isolated runtime check; the full rig-authoring workflow test has not yet been run.

Deleting a rig bone now remaps surviving mechanical-driver source indices, including the previously resolved automatic source. If the source itself is removed, the driver is disabled instead of silently targeting another bone. An isolated Godot check covered the remapping; editor undo/redo coverage was added but has not been run in the full project.

Duplicating a rig chain now resolves automatic driver sources against the original chain and remaps drivers to duplicated or mirrored sources where available. Mirroring a bone also clears the old partner’s stale reciprocal link, using the original pairing snapshot for parent and driver mapping. The driver mapping helper passed an isolated runtime check; full editor mirror/undo validation remains outstanding.

Focused Godot integration verification now exercises the actual RigMath chain duplication and RigArmatureEdits deletion implementations against lightweight fixture resources: mirrored parent/driver mapping, former-partner cleanup, automatic driver remapping, and deletion/remapping passed. The full workspace and undo/redo tests remain outstanding.

Focused hierarchy verification: the actual joint insertion and bone deletion routines preserved a child’s rest and posed world transforms for rotated rigid chains in the isolated Godot fixture. Equivalent project regressions were added; scaled/sheared hierarchies and full editor undo/redo remain unverified.

Scaled hierarchy safety: a focused Godot case showed that deleting a nonuniformly scaled parent could produce a sheared child pose that the position/rotation/scale representation cannot retain. The editor and deletion routine now reject that operation without modifying the rig, with a prompt to reset or adjust the pose. A headless fixture confirmed both the guard and normal rotated-chain deletion. Exact preservation of arbitrary sheared bone poses remains unsupported.

Bone deletion now evaluates a copied candidate rig before committing, including its mechanical drivers. A deleted driver source has its current output baked into the driven pose before disabling the driver; if a surviving driver would change any current world pose after reparenting, deletion is refused. Focused Godot cases passed for both the bake and the unsafe reparent guard.

Joint insertion now rebases translation-driver output ranges into the inserted parent frame and checks a copied candidate rig before committing. Focused Godot checks preserved the driven child at two poses and confirmed that an out-of-range rebased driver leaves the original rig unchanged. Full workspace undo/redo verification remains outstanding.

Bone deletion now rebases a surviving translation driver when the old and new parent frames differ only by translation. A focused Godot check preserved the driven bone at two input poses; unsupported frame changes remain protected by the candidate-pose guard.

Imported skeleton bone IDs now use the stable model component ID as their scope. This avoids asking for an absolute node path on a scene that has not entered the tree, and keeps identical bones in separate skeletons distinct. The ID helper passed a focused Godot check; an end-to-end packed-scene import regression was added but has not been run in the full workspace.

Focused import integration verification: the actual ModelImport implementation was run in a lightweight Godot fixture against a packed scene with two same-named bones in separate sibling skeletons. Both rigs retained their parent identity, had distinct bone IDs, and reproduced those IDs when reimported. Full scene placement and editor undo remain unverified.

Model import now binds a mesh to its referenced skeleton only when a surface contains both bone and weight channels. This preserves ordinary unweighted mesh children as independently transformed hierarchy nodes. A focused Godot packed-scene fixture passed both unweighted and weighted child imports; full editor and scene placement remain unverified.

The imported ArrayMesh skin-channel check uses surface format flags instead of copying vertex arrays. A focused Godot fixture verified weighted ArrayMesh, unweighted ArrayMesh, and unweighted primitive mesh children.

Focused Godot template verification exercised every listed rig template at unit and 0.001-unit scales. Generated bone sets passed the actual RigMath validation, and all authored mirror links were reciprocal. This does not verify surface fitting, automatic weights, or the full workspace workflow.

Branch template mirror pairs now reflect across the default X symmetry plane for X-, Y-, and Z-aligned trunks. A focused Godot fixture validated paired heads and tails across all three axes and segment counts 3–12; fitted or rotated rigs still depend on the user's chosen symmetry plane.

For X-aligned Branch templates, each mirrored station now grows branches in both transverse directions so symmetry does not reduce branch coverage. The focused template fixture still passes its axis and segment-count symmetry checks.

The X-aligned template also handles short and odd trunk segment counts without dropping their branches. The focused Godot fixture verified symmetry and both transverse directions for every supported segment count from 3 through 32.

A focused Godot fixture exercised the weighting implementation's Distance, Envelope, Smooth, Geodesic and Heat diffusion paths on two main pieces plus an unsupported small disconnected detail. All produced normalized finite weights with the expected nearest primary influence. This does not establish production-quality weighting for arbitrary anatomy.

Automatic weighting now allocates its native binding only after all validation, solve, and cancellation checks succeed, avoiding an abandoned binding on failed jobs. A focused Godot solver fixture passed canceled/empty-rig checks and all five disconnected-island binding methods; full workspace validation remains outstanding.

Weighting geometry preparation and mirror-cleanup sampling now release temporary Godot surface arrays promptly; the solver also releases its prepared geometry dictionary after use. Focused Godot cancellation and five-method disconnected-island checks still pass; application-level memory profiling remains outstanding.

Automatic weighting now checks cancellation during island scans, output packing, adjacency preparation, and high-valence neighbor loops in smooth, geodesic, and heat solves. Focused Godot checks passed immediate and mid-solve cancellation, a 5,000-neighbor cancellation case, and the existing binding regressions; interactive cancellation remains unverified.

A failed or canceled multi-mesh weighting job now disposes and clears bindings already produced by that job before returning an empty result; exception paths perform the same cleanup. A focused Godot fixture confirmed that an earlier binding wrapper is disposed when a later task fails. Native object lifetime may still extend while other engine references exist.

When a completed weighting worker is canceled, replaced, or finds the model changed, its uninstalled computed bindings are now disposed and cleared. A focused Godot fixture checked the discard helper; scene switching and successful installation still need full worker integration verification.
