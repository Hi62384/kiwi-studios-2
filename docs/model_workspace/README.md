# 3D Modeling Workspace — first implementation

Open **+ → 3D Modeling** in the main tab bar. Model documents, scene documents,
shaders, images, and audio retain separate workspaces. No external modeling app,
service, neural model, application export, or additional dependency is required.

## Fast workflow

1. Use **Create** to add a primitive. With **Draw Box / Draw Cylinder**, drag a
   footprint, release, set its height, then click to confirm. With **Draw Tube**,
   click path points, use the wheel to set tube radius, and press **Enter**.
   **Backspace** removes the latest point and **Esc** cancels. The inspector keeps the path, radius, side count and
   curve resolution editable; it also lets you insert or remove path points.
2. Use **Object / Vertex / Edge / Face** (keys **1–4**).
3. Drag the colored handles. **W / E / R** choose move / rotate / scale.
   **G** starts a free move and **S** starts a scale. During a transform,
   **X / Y / Z** constrain an axis, **Shift+axis** constrains a plane, numbers
   enter a precise amount, **Ctrl** temporarily toggles snapping, **Enter**
   confirms, and **Esc** cancels.
4. Select a face and use **Push/pull** (or **Alt+drag**) to extrude/recess it.
   A distance can be typed during the drag. **Extrude / Inset / Bevel** also
   provide compact numeric dialogs with live previews and Apply/Cancel.
5. **Space / Commands** searches operations with recent commands first. In Edge
   mode, search for **Select edge loop**, **Select edge ring**, **Bridge edges**,
   **Collapse edges** or **Slide edge**. **Extrude** extends open boundaries.
   **Ctrl+D** duplicates selected faces in Face mode and selected components in
   Object mode, then starts a move in the same undoable gesture.
6. **File → Save** or **Ctrl+S** saves the editable model. **Ctrl+Shift+S** saves
   a separate asset. Native `.tres` and binary `.res` resources are supported.
7. **To Scene** saves and instantiates the model's hierarchy in a scene tab:
   one editable actor per mesh, transform actors for groups, and Skeleton Rig
   actors for skeletons, all beneath a linked/folded root.

In Components, drag a mesh/group onto another to parent it, or into empty tree
space to unparent it. Parent/Unparent buttons remain available. Nested subtrees
keep their internal hierarchy; reparenting preserves world transforms, rejects
cycles and supports Undo/Redo. Drag a component near the top or bottom of a
sibling row to change its order; drop near the center to parent it. Reordering
is limited to unlocked siblings and is undoable.

Navigation: **RMB + WASD/QE** flies, wheel while flying changes speed, **MMB**
orbits, **Shift+MMB** pans, wheel zooms, **F** frames the selection and
**Shift+F** frames the model. View provides perspective/orthographic and six
principal views. The corner axis indicator is clickable; Shift chooses the
opposite view. Hierarchy and properties can be hidden; smaller new workspaces
collapse the hierarchy to favor the viewport.

## Working features

- Indexed polygon topology, shared vertices, edge/face adjacency, n-gon
  triangulation, per-corner UVs, face material slots, generated normals and
  tangents, and separate generated rendering meshes.
- Objects and multi-component hierarchies with stable IDs, local transforms,
  pivots, grouping, parenting/unparenting, duplication, renaming, hiding, locking,
  joining, and separating selected faces.
- Object, vertex, edge, and face picking; additive/toggle selection, rectangle
  selection, X-ray selection, select all/invert, connected selection,
  grow/shrink, similar face normals, and matching material regions.
- World/local transform handles, numeric transforms, proportional editing,
  grid/vertex/edge/surface/origin snapping, and optional surface-normal alignment.
  Proportional edits follow mesh edges, so nearby disconnected shells remain
  independent, and expose smooth, linear, sharp, root, and spherical falloff
  profiles; the same profiles are available to the viewport deformation brushes.
  Surface placement offsets the mesh onto the surface rather than embedding
  the object's origin inside it.
  Edge mode exposes **Hard edges** and **Smooth edges** to author and remove
  per-edge normal breaks. **Unwrap UV (face atlas)** in command search creates
  non-overlapping, individually projected face islands in the unit UV square.
  **UV Editor** opens the selected component's corner UVs. Corner mode edits one
  corner; Island mode selects a UV-connected chart and lets you move it, rotate
  it in 15° steps, scale it, and pack all charts into the unit square. Each
  operation is one undoable action. UV edits preserve positions, topology,
  materials, and skin weights. **Unwrap UV (seams)** builds connected charts
  across unmarked edges, honors explicit seams and cuts sharp folds, then lays
  unpinned charts into the UV tile. Pinned charts are fitted around their UV
  anchors and pinned corners are restored exactly. This is a planar chart
  projection; curved charts may need additional seams or manual edits.
- Region/individual-face extrusion, direct push/pull, inset, convex bevels with
  adjustable 1–16 facet rounded profiles, edge/face/whole-mesh subdivision, weld,
  smooth, flip normals, and delete.
  Partial face subdivision updates neighboring polygon boundaries to avoid
  T-junctions.
  Edge mode surfaces Collapse, Slide, and Bridge beside the common edge tools;
  these operations also remain available in command search.
- Editable procedural box, rounded box, sphere, cylinder, cone, capsule, plane, torus, prism,
  gear (including teeth and shaft hole), pipe, bolt head/shaft, arch, stairs,
  beam, and panel. Parameter changes regenerate the source until it is made
  editable or directly edited. Rounded boxes use shared quad topology with
  adjustable dimensions, corner radius, and surface resolution.
- Evaluated modifier stack: bisected/welded mirror, linear and radial arrays,
  quad subdivision, smoothing, solidify, twist, taper, and convex bevel. Bevel
  modifiers expose width and profile segments. Parameters,
  enable state and order affect the preview. Apply-through-here bakes a stack
  prefix into editable polygon data.
- Boolean union/difference/intersection using temporary engine CSG followed by
  a bake into editable mesh data. No permanent CSG nodes are saved in the model.
  Cutters are retained hidden; Undo restores them. Existing materials are passed
  through the bake, including material regions on newly cut surfaces.
- **Voxel Remesh** is available from command search in Object mode for manifold
  editable native meshes. It extracts bounded triangle-shell voxels, fills the
  enclosed volume for closed meshes, and turns open sheets into thin closed
  shells. It produces editable triangle topology with
  approximate source UV/material assignment. Resolution is adjustable from 16
  to 96 and hard cell/triangle-work budgets prevent unbounded allocations.
  Inputs must be closed two-manifold surfaces, with a 500,000 source-triangle
  and 250,000 output-triangle ceiling; exceeding either limit reports a useful
  error before replacing the source.
  Imported geometry, live modifiers and rig-bound meshes must be applied or
  detached first. The Deform Brush menu can optionally run this same bounded
  remesher at the end of each stroke; the sculpt and remesh are kept in one
  undo action. Adaptive density and production-scale performance remain
  unfinished. This
  implementation is source-only and has not been runtime-verified.
- Contextual grab, inflate/deflate (Ctrl), smooth, relax, flatten, and pinch
  brushes. Shift+wheel adjusts their radius. Smooth and Relax reuse a cached
  vertex-neighbor graph for each stroke instead of rebuilding it on every
  brush dab. These are modest mesh-deformation tools, not a high-resolution
  sculpting engine.
- Flat/smooth shading, UV preservation through import and core operations,
  native Material slots, face assignment, same-document shared-material linking,
  reusable `.tres`/`.res` material assets, explicit per-slot uniqueness,
  albedo tint, and existing Scene
  Material/ShaderMaterial overrides. Standard materials expose metallic and
  roughness controls; ShaderMaterials open directly in the Shader Workspace with
  parameters linked to that material. Tint edits duplicate the material so its
  other settings and textures are preserved and Undo remains independent.
Document validation rejects negative face material indices and assignments to
missing material slots, while an empty material list still supports the
workspace's default material on slot zero.

## Saving and scene integration

Native assets preserve topology, parameters, modifiers, components, hierarchy,
materials, pivots, selection, camera/navigation state, tool settings, and panel
layout. Preview images are stored as PNG bytes and decoded lazily, so a mesh-only
load does not need to create a GPU thumbnail texture.

Native models can be opened by double-clicking them in the project filesystem,
loaded in a Basic Mesh resource slot, or dragged onto the scene timeline.
The Basic Mesh inspector has **Model ↗** and **Unique…** actions. Saving a shared
model refreshes its scene instances; a unique asset affects only actors which
reference that separate file. Opening an existing model reuses its tab.

Dragging a model file onto the timeline or using **To Scene** creates individual
scene actors with the model's names, parent links, local transforms, and material
slots. Non-mesh grouping nodes are retained rather than flattened. The entire
import is one undoable action. Existing opaque Basic Mesh actors remain supported.
Shared geometry saves refresh component meshes; later changes to the source
node structure require instantiating the model again (existing scene parenting
and animation are not silently overwritten).

### Skeleton rigs and posing

The Modeling workspace now also supports **Quick Rig → Bind → Pose**, viewport
bone creation, reusable templates, soft and rigid binding, weight painting and
region assignment. See [the rig-authoring guide](rigging.md) for the workflow,
safety boundaries, validation and explicitly unfinished advanced scope.

Imported Skeleton3D nodes become **Skeleton Rig** actors. Bone names, parents,
rest transforms, mesh skin weights and bind poses survive native model and scene
serialization. Imported bone IDs include rest-space hierarchy data, so distinct
same-named branches remain addressable when their bone array is reordered. Skin
links are remapped independently for each instance.

Select the rig actor and choose **Bones** in the viewport toolbar (**B** toggles).
Click a joint or bone to select it; **Shift-click** adds/removes bones, or drag a
marquee over bones in Pose mode. Selected bones are highlighted separately, and
**W/E/R** move, rotate or scale them together around the active bone using the 3D
handles. Hold **Shift** while marqueeing to add to the selection. **Ctrl** snaps,
**Esc** cancels, **Rest** resets
the selected bone, and **I / ◆ Pose** keys its position, rotation and scale at
the playhead. The inspector also has a bone picker, draggable XYZ pose values,
and the usual property-keyframe controls. Once a channel is animated, editing it
inserts/updates a key. Bone tracks appear in the existing keyframe editor and
use its curves, component separation and timing tools. Rotation sampling uses
quaternion shortest-arc interpolation. Bone guides are editor-only, not rendered.

Import copies Mesh and PackedScene resources and their mesh hierarchy,
transforms, materials, and UVs. Runtime GLB/GLTF loading is supported; other
formats depend on Godot's existing imported resources. Original imported files
are never overwritten merely by converting them. Imported non-native sources
require Save As to create an editable model asset. Imported component IDs are
derived from the normalized source asset and node hierarchy, so importing the
same saved asset again preserves component-addressable animation links; repeated
same-named siblings use their sibling occurrence as an ambiguity fallback.

Imported per-corner normals are now stored in native model resources and used by
preview rendering; model copies and transformed mesh appends retain them. Most
topology operations preserve normals on corners that remain tied to their
source face, including compact, weld and face splitting. Corners inserted along
a source edge interpolate its endpoint normals. When an operation retains its
source-face mapping, newly generated interior corners now interpolate the
source face's normal field using its triangulation. Edits that create unrelated
faces still use calculated shading; exact propagation through every topology
remap remains unfinished. The source-face interpolation update is unverified.

## Explicit limits and unfinished scope

This is a usable modeling foundation, not completion of every advanced item in
the original specification. Unsupported tools are not exposed as working tools.

- Multi-edge bevel uses a convex clipping pipeline (maximum 64 clipping planes).
  On concave meshes, selected manifold or boundary edges can be beveled in
  sequence with locally clamped widths, segments and endpoint caps. Edges that
  share only a vertex across separate face fans are supported. The sequential
  bevel path now attempts isolated convex corner patches where selected edges
  meet; concave/self-crossing patch loops and non-manifold edges remain limited.
  This is not production CAD beveling. Repeated edge selections
  are deduplicated and bevel results pass thorough mesh validation before they
  are returned.
- The edit-mode **Subdivide** command splits topology into quads without moving
  the source vertices. The non-destructive **Subdivision** modifier now applies
  Catmull–Clark face, edge and vertex rules, including boundary and marked-crease
  handling. Unsupported topology sizes retain the original mesh and report the
  reason in modifier status. Regression fixtures were added but not run. The UV
  editor supports connected-corner edits, explicit UV seams, pinned UV corners,
  island transforms, zoom, pan, fit and deterministic island packing. Seams split
  chart adjacency without perturbing corner coordinates. Pins persist with
  native mesh resources and remain fixed while UV corners or islands are
  transformed; Pack Islands now keeps pinned islands in place and packs
  movable islands around their atlas-space bounds. Linear face/edge subdivision
  and Catmull–Clark now retain pinned source corners and transfer seam flags to
  generated edge segments; generated midpoint pins require both source endpoints
  pinned, and face-point pins require the full source face pinned. Face
  removal/compaction, welding, and edge collapse
  also remap surviving pin corners and seam edges. When a mapped seam or hard
  edge becomes a chain, transfer now follows only an output-edge path whose
  vertices stay on the mapped segment, under a shared 250,000-step search
  budget. Other operations that regenerate
  unrelated topology without source-face/edge mapping may still drop seam/pin metadata. The
  topology rebuild path now retains source-corner metadata while those
  subdivisions replace the face list; this source change has not been runtime-
  verified.
  face-atlas unwrap is an individual planar projection; unpinned face rectangles
  are packed largest-area-first with optional quarter-turns and one shared
  scale, while pinned faces retain their UV anchors and reserve their space.
  The deterministic free-rectangle packers are not globally optimal. Seam/pin editing and the
  area-aware, pin-preserving face-atlas update, and free-rectangle seam-chart
  packing around pinned charts are source-only and have not been runtime-verified.
- The **Mirror** modifier supports a translated plane and a custom normal in
  mesh-local space. The live controls share the workspace undo history. A
  native fixture checked the reflection of every vertex and the watertight
  seam with a tilted plane. The workspace fixture verified the controls and
  undo in both renderers. See `.godot/verification/queued_mirror_ui_*`.
- Edge rings continue through quads. Edge loops follow regular quad junctions or
  open boundaries and stop at ambiguous vertices. Bridge joins two compatible
  boundary edges on the same component. Slide moves one edge within an adjacent
  quad. **Triangles to Quads** pairs compatible triangles in Object mode
  or within the current Face selection. It keeps vertex positions, winding,
  material boundaries, UV seams and creases. One undo restores both faces
  and selection. **Draw Sketch on surface** and **Cut Sketch on surface**
  turn a traced, validated outline into an extruded or recessed solid with
  adjustable depth. Sculpt brushes can be followed by **Voxel Remesh**, or set
  to remesh automatically after each stroke in Deform Brush options.

- **Align and distribute** uses the last selected component as the reference
  for center alignment, orientation or dimension matching. Distribution
  spaces centers along a world axis and keeps the outer two in place.
  To place one component halfway between two others, select the endpoints
  first and the component to move last. These actions preserve parent links
  and commit as one undoable edit.

- **Align face to surface** seats one selected face against the surface you
  click. **Draw Box on surface** and **Draw Cylinder on surface** create a
  raised solid aligned to that surface. Their **Cut** counterparts subtract
  a rectangular or circular recess from a closed mesh. Drag the footprint,
  release to set the height or depth, then click to finish. Escape cancels.
  One undo restores the original mesh and selection.
- Boolean evaluation is limited to 2,500 input faces. Add **Boolean** in
  Modifiers, choose Union, Intersection or Difference, and select another mesh
  as the cutter. **Show cutter** controls its visibility. Editing the cutter
  updates the target while both meshes remain editable. **Apply through here**
  bakes the stack into polygons. Use closed solid inputs and an unbound cutter
  without another live Boolean. Invalid or empty results retain the source.
- Plane cuts cap separate closed boundary loops. Multiple separated contained
  holes are joined through visible bridges and ear-clipped as one cap while
  retaining every opening. Candidate triangles are checked against all
  contours and the expected covered area before they are committed. Redundant
  collinear boundary samples are omitted during triangulation and restored by
  splitting cap triangles around an interior point, preserving the original
  cut-wall boundary vertices without T-junctions. The quadratic contour work is
  bounded to 1,024 input vertices and ear clipping to 256 simplified merged
  vertices. Branching/non-manifold cut boundaries are not filled. This
  multi-hole simplification/restoration change is source-only and has not been
  run. The native
  geometry suite checks a watertight torus half with its central hole intact.
  The single-hole patch is also checked for finite area, coverage, containment
  and boundary crossings before it is accepted.
  Open or branched cut boundaries are explicitly marked incomplete so Mirror
  refuses the result and reports why instead of silently accepting an uncapped
  half.
  Invalid plane controls (non-finite normal/distance or a zero-length normal)
  and malformed source topology now leave the source resource unchanged instead
  of dropping faces or indexing invalid corners. This guard is source-only and
  has not been runtime-verified. Single-loop caps also reject collapsed or
  self-intersecting contours and mark the cut incomplete so Mirror does not
  accept an invalid cap; this check is source-only and unverified.
- Proportional weights are cached during a drag and measured along mesh edges,
  so disconnected shells do not influence one another. A compact adjacency
  representation avoids the former quadratic selected-vertex distance scan.
  Very dense mesh editing has not been runtime-certified as production-ready.
- Mirror's editable control cage is its source geometry. Use the retained half
  for bisected mirror editing and Apply to edit the complete result. Deform
  brushes can mirror across a component’s local X, Y or Z plane. Relax moves
  interior vertices along the surface while retaining open boundaries.
- Native Godot materials and Scene overrides work. Material slots can link an
  existing material resource from any component in the document or be made
  unique; linked slots share that resource until a slot is detached. A dedicated
  shared-material asset browser and cross-document binding manager remain future
  integration.
- References currently use file paths. Project filesystem moves/renames rebase
  matching `mesh_path` values and keyframes in open scene tabs, and filesystem
  Undo/Redo reverses the rebase. Affected scenes become dirty and must be saved;
  closed scene files are not scanned or rewritten automatically, so reopen and
  relink those references if their files were moved externally.
- Rig authoring, painting and posing are available, including keyed two-bone IK
  chains and flexion limits. Persistent IK/FK constraints, editable pole targets,
  mechanical joint limits/drivers, broader animation retargeting, general
  topology-preserving weight transfer and full AnimationPlayer library
  conversion remain unfinished. Scene Workspace can import a supported clip's
  direct Skeleton3D bone-pose tracks using unique names and conservative
  hierarchy/rest-shape fallback matches; see the rig-authoring guide for the
  supported subset. Weighted topology is protected rather than
  silently discarding skin weights.
- Quick Rig offers conservative humanoid recognition and sampled template
  fitting; it does not infer arbitrary creature anatomy or generate a complete
  character. There is no interchange exporter, physics authoring, cloth or
  M2DO renderer in this workspace.

## Validation

Native C# geometry and interaction fixtures passed 98 and 29 checks respectively
for the November 21 authoring update. The modifier and sculpt fixtures also passed.
The broader hierarchy and rig scenario hit an intermittent Godot .NET resource
reload crash. After model import and instantiation were routed through the same
source cache, two native reruns passed all 57 checks. The application launch
checks passed under both renderers. The live Boolean fixture verified genuine
cut geometry, cutter dependency updates, reuse of unchanged render meshes,
save/reopen, application to editable topology, and undo.

A live Boolean cutter can itself have a Boolean stack. Edits to a deeper
cutter refresh the visible result. The picker filters out recursive choices
and evaluation preserves the source mesh if a loaded dependency is cyclic.
Each operation retains the 2,500-face limit, with at most 16 operations
per evaluation. Both renderers checked a real nested hole, movement, undo,
reopening and baking into editable geometry.

In Vertex mode, **Connect vertices** splits a single flat face between
two nonadjacent corners. It preserves per-corner UVs, the face material,
and winding. A diagonal that crosses the outside of a concave face is
rejected. The native toolbar and topology tests passed in both renderers
in the `queued_vertex_diagonal_*` reports.

In Edge mode, **Connect edges** joins two edge midpoints on one face. It
inserts the same midpoint into each neighboring boundary face, preserving
closed topology and interpolating each face's own corner UVs.

New automated suites:

- `model_geometry_test.gd`: all primitives, winding versus native Godot meshes,
  mesh validity, connected inset/extrusion, closed convex bevels, conforming
  subdivision, welded mirror seams, radial-array placement, hierarchy, duplication,
  serialization, import independence, and connectivity selection.
- `model_workspace_test.gd`: native viewport clicks/handles, push/pull,
  undo/cancellation, table save/reopen, a real cylindrical through-hole, procedural
  arrays, organic smoothing, and recessed wall geometry.
- `model_interaction_test.gd`: vertex/edge manipulation, constrained rotation and
  scale, combined duplicate-and-move undo, X-ray rectangle selection, unchanged
  mesh caching, interactive primitive creation, surface placement/alignment,
  document cancellation/isolation, and compact layout.
- `model_scene_integration_test.gd`: full application launch, real operation
  dialogs, project saving, Basic Mesh resource acceptance, shared/unique scene
  instances, scene serialization, model tab retention, and workspace isolation.
- `model_hierarchy_rig_test.gd`: drag/drop parenting, nested affine transforms,
  individual scene actors, single-action import undo/redo, group/skin import,
  real rigged GLB loading, visible skin deformation, bone move/rotate/scale,
  pose keyframes, scrubbing, cancellation and scene persistence.

The regression runner uses isolated user profiles. Native rendered screenshots
and JSON/log reports are under `.godot/verification/model_workspace/` and
`.godot/verification/model_*.json`. Application exports are not part of testing.

Initial implementation, Godot 4.6.1, Windows, Forward+ (2026-10-21): four modeling
suites passed 134 checks. Full application launch and headless editor validation
also passed. Existing application, scene-viewport, image-studio and shader suites
were exercised alongside the modeling tests. See `model_verified.json`,
`model_remaining_regressions.json` and `model_editor_final.log` for the final runs.
The shader-library clipboard check required one retry after Windows temporarily
refused clipboard access; its subsequent native runs passed. The engine's existing
Windows root-certificate-store warning is unrelated to modeling or compilation.

Hierarchy/rig follow-up validation: **57 focused checks passed**, plus **11/11
regression scripts**, including the five modeling suites, scene viewport tools,
actor animation, scene persistence, scene tabs, actor types and full application
launch. See `.godot/verification/model_rig_complete.json` and
`model_rig_editor_complete.log`. Headless editor import/compilation passed.
The scene-data suite deliberately tests a shader compiler error; the older
actor-type and scene-data fixtures still report their existing shutdown resource
warnings. The new hierarchy/rig suite has no script errors or shutdown leaks.

Example command (substitute the local Godot console executable):

```powershell
python scripts/actors/tests/run_regressions.py --godot PATH_TO_GODOT --renderer forward_plus --report model_verify model_geometry_test model_workspace_test model_interaction_test model_scene_integration_test model_hierarchy_rig_test
```


Reference-surface authoring: Command Search → Retopology face traces a 3–64 point outline on a single visible editable reference mesh. Enter or clicking the first point creates an editable face as one undoable action; Backspace removes a point and Escape cancels. Shift-drag samples a freehand outline on the reference and creates a real editable face on release. Self-crossing outlines are rejected. Points snap to existing boundary vertices and edges with perspective-correct placement; candidate edge interiors are evaluated even when a boundary vertex is also nearby, avoiding endpoint snaps that leave T-junctions on long edges. Vertex reuse, duplicate-point rejection and boundary collinearity use pair-local floating-point tolerances so distant mesh bounds do not inflate local merge thresholds. Selecting an existing retopology component extends it. The live-fit modifier tracks reference geometry and modifier dependencies and exposes fit distance, surface offset, direction, angle and strength. Edge snapping and live-fit dependency behavior still need runtime verification. Generated UVs fit an affine mapping against all compatible shared-edge endpoints instead of aligning only one edge; heavily inconsistent neighboring UV islands still need manual layout. The 3–64 point tracing, freehand sampling and multi-edge UV fit changes are source-only and have not been runtime-verified. Bounded Voxel Remesh and Quad Remesh provide voxel-based quad-dominant reconstruction, but flow-guided retopology and arbitrary edge-flow generation remain open.
Surface placement now uses the combined bounds of all visible selected meshes
and their visible descendants, rather than only the primary mesh. Bounds are
cached during the drag and account for optional surface-normal alignment.
Unbound modifier and live-fit geometry is evaluated from the original gesture
snapshot before its bounds are cached. A focused Godot fixture checked the
support calculation and the evaluated-mesh handoff with a surrogate evaluator;
actual modifier evaluation, skinned poses, full viewport gestures and history
interaction remain unverified.
Compatible soft-bound meshes now use the displayed skeleton's posed bounds
in the original rig space for surface placement. The binding, authored bones
and shape values are checked against the gesture snapshot before reuse; if a
trustworthy pose is unavailable, the original geometry remains the fallback.
A focused fixture checked the posed-bounds handoff with a surrogate renderer;
a full rig-viewport regression was added but has not been run.
Viewport-hidden preview components are excluded from placement bounds. Rigid
bone attachments now retain their displayed pose through object-drag previews;
the resulting transform is converted back into the attachment's rest space
before its offset is committed. The operation rejects a changed bone pose or
binding. Focused Godot fixtures checked the conversion and capture/commit with
a surrogate rig; a real rig-viewport preview, commit and undo regression was
added but has not been run. Surface placement uses the captured displayed pose
and source mesh (including active blend shapes) for rigid-attachment bounds;
a focused Godot fixture checked the handoff with stored shape values.
The complete viewport placement path remains unverified.
When an armature is selected, placement now includes its bound meshes even if
they are elsewhere in the component hierarchy. Rigid attachments use the
displayed bone pose, and surface-normal alignment uses a selected rigid
attachment's displayed orientation. A focused Godot fixture checked the
rig-driven rigid case with surrogate rig resources; a real viewport regression
was added but has not been run.
Object snapping now excludes all geometry carried by the selection, including
child components and meshes bound to a selected armature. This prevents a group
or rig from snapping onto itself. A viewport regression was added; the full
pointer interaction remains unverified.
Unadopted imported skins retain their own mesh-instance transform, so an
unparented skin remains a snap target when only its armature node moves. A
Compatibility-renderer fixture checked this behavior. Surface placement calculates posed
bounds for compatible unadopted skins using their original inverse binds,
displayed bone poses and blend shapes. A focused Godot fixture covered four-
and eight-slot weights, custom and named binds, a shape target and the viewport
bounds handoff. An isolated Compatibility-renderer GPU bake matched the CPU
bounds for a named, eight-slot skin with custom binds and different mesh and
armature transforms. A rendered silhouette also matched the calculated bounds
with an active blend shape; this is a small Compatibility-renderer fixture,
not a complete viewport or cross-renderer validation. Godot's skeleton bake
does not include blend shapes. A zero-weight vertex follows the rendered
zero-matrix result rather than the different result returned by skeleton bake;
the silhouette fixture covers that case and a partially weighted vertex.
Bind slots are resolved only when used, so an unrelated invalid bind does not
prevent the calculation; a focused fixture covered that case.
Malformed or unusually
large inputs fall back to existing bounds.
Compatible unadopted imported skins can now serve as posed references for
viewport picking, retopology and vertex projection, including custom binds and
blend shapes. Their triangle acceleration structures are cached per viewport
and invalidated by pose, shape, mesh or skin changes. A focused Godot fixture
checked ray intersection, cache reuse and invalidation, and the Compatibility
renderer bounds regression still passed. Full pointer-driven projection and
other renderers remain unverified; projection is bounded to 500,000 triangles.
Snap exclusions are now collected in one hierarchy traversal and cached for a
drag; surface picking uses a hash set for exclusion checks. A focused Godot
fixture compared the traversal with the individual movement predicate. Large
scene performance and viewport cache invalidation remain unverified.
Locked or hidden selected roots are now left out of the moving selection used
for snapping, support bounds and rigid-drag capture. A focused fixture checked
that a locked, nonmoving selected component remains a possible snap target;
full mixed-selection viewport interaction remains unverified.
Nested rigid attachments now resolve each child's local transform against its
parent's final staged world transform. A focused Godot fixture checked a posed
parent and child under a rotating move, including an armature under another
attachment, followed by the actual binding-offset completion routine. Cyclic
transform dependencies are rejected before mutations, and dependency traversal
uses an explicit stack rather than recursion; a 4,000-level fixture passed. Object-
mode handles also use the attachment's displayed pose. The hierarchy fixture
uses surrogate rig resources; full viewport interaction is unverified.
For compatible unbound imported meshes, surface placement also computes bounds
from active blend-shape values, including supported shape-preserving modifier
stacks. A focused Godot fixture used the actual shape-preserving linear-array
evaluator, blend-point calculation and stored shape values, with a surrogate
topology modifier. Other modifier stacks and the complete workspace remain
unverified. Unsupported modifier stacks fall back to the viewport's unshaped
evaluated geometry.
Retopology face placement now checks the winding of existing shared edges and
reverses a new face when needed to extend a consistently oriented island.
Mixed-winding and non-manifold boundaries are still rejected. This change is
source-only and has not been runtime-verified.
Face orientation now uses the complete polygon, so a valid quad can have
three nearly collinear consecutive corners. Degenerate outlines are rejected.
This change also awaits runtime verification.
Retopology drafts can also be closed by clicking their first point; crossed
quad outlines are rejected before changing the mesh. These changes are
source-only and await runtime verification.
When a new face spans a collinear chain of existing boundary edges, the face
now includes the intermediate vertices so the shared boundary can stitch
without leaving T-junctions. Disconnected vertices are excluded. This is
source-only and has not been runtime-verified.
New faces also inherit the material and align their generated UVs to the first
shared edge. Other shared edges may still require manual UV editing. This
addition is source-only and awaits runtime verification.


Source update: live retopology fit applies its surface offset along the reference hit normal, transformed correctly under nonuniform scale and oriented to the fitted mesh. This change awaits runtime verification.
Source update: missing or unsuitable live retopology references now report an actionable modifier error rather than silently using the unfitted mesh. Vertex projection rejects non-finite transforms and rays. These changes await runtime verification.
Source update: an in-progress retopology face now survives unrelated document edits. The draft is canceled only when its reference surface, transform ancestry, Boolean/structural geometry dependencies, or destination mesh changes. This source change awaits runtime verification.

Retopology draft validation now includes reference skin bindings and armature
dependencies, as well as displayed blend-shape weights and bone poses. This
prevents points traced on one deformation from being committed after the
surface changes without replacing its mesh resource. A focused Godot fixture
checked the visual signature for both blend-shape and bone-pose changes; the
complete viewport draft-cancellation workflow remains unverified.

Retopology boundary stitching now follows connected boundary edges between
the new face's endpoints. An unrelated collinear vertex no longer prevents a
valid chain from being included. A focused Godot fixture checked both face
directions with a disconnected island; full viewport placement and undo
remain unverified.

Boundary splitting now also handles a drafted point that reuses an existing
vertex, rather than only splitting at newly created vertices. A focused Godot
fixture verified the split and preservation of UVs, pins, hard edges, seams,
corner colors and normals. Full viewport placement and undo remain unverified.
When one draft point lies inside multiple distinct boundary edges, an adjoining
draft point at an existing edge endpoint now identifies which edge to split.
Otherwise the operation stops before changing geometry and asks the user to
resolve the overlap. A focused Godot fixture checked both the resolved and
ambiguous cases; direct edge selection in the viewport is not yet supported.
Source update: bevels default to three segments so the 0–1 shape control is effective immediately; one segment remains a flat chamfer. Both the destructive operation dialog and non-destructive modifier support 1–16 segments and the shape profile. The shape control changes segment spacing through an eased profile and is retained by Repeat Operation. Concave meshes support sequential beveling of locally clamped strips and endpoint caps. Edges meeting within a face remain unsupported; distinct face fans sharing only a vertex can be handled. Non-manifold edges remain unsupported. These source changes await geometry, modifier, and weighted-mesh verification.

Source update: the UV editor now zooms around the pointer, pans by middle-drag, and fits the 0–1 tile. Dragging a corner updates matching copies of that UV vertex within its connected island, preserving continuous charts while retaining independent seams. Multi-edge concave beveling resolves each untouched edge through compaction by its original endpoint positions. It now attempts shared-face junctions in stable edge order and returns only a candidate that passes final mesh validation; ambiguous or invalid corner results are still rejected, and this change is not runtime-verified.

Source update: **Unwrap UV (seams)** now forms charts from shared mesh edges, splits charts at marked seams and sharp folds, projects each chart into a shared local plane, and packs unpinned charts into the UV tile. Pinned chart placement is fitted to its pin anchors and pinned UV corners are restored exactly. The projection is planar, so highly curved charts can still overlap and need additional seams. This source change has not been built or runtime-verified.

Source update: both UV unwrap commands now route native soft-bound meshes through the exact-corner weight-preserving transfer path. UV-only edits are allowed with locked influences because the transfer keeps the original vertex and weight mapping. This source change has not been runtime-verified.

Source update: concave/large-mesh sequential bevels now detect small closed boundary loops near vertices shared by multiple selected edges and add a convex triangle-fan corner patch using neighboring-face orientation and majority material. Existing open boundaries and nonconvex/ambiguous loops are left untouched. This is source-only and awaits topology, UV, weighted-mesh and runtime verification.

Source update: Pack Islands reserves atlas rectangles around pinned islands and packs only unpinned charts into the remaining space; islands containing pins remain unchanged. The shelf layout was replaced with a free-rectangle packer that retries a shared chart scale to maximize fit. This change awaits UV editor, overlap and undo verification.

Source update: Quad Remesh now applies one mild surface-relaxation pass to the
voxel-extracted triangles before compatible pairs are joined. This reduces
grid stair-stepping without repeated shrink-heavy smoothing. It remains an
approximate voxel-based quad conversion, not a feature-aligned production
quad-remesher; geometry and runtime behavior are unverified.

Source update: Voxel Remesh now validates the extracted result as a closed,
consistently wound two-manifold shell before returning it. Open manifold input
is still accepted and represented as a thin shell; ambiguous extraction fails
with a repair/resolution message instead of returning broken topology. Runtime
validation remains outstanding.

Source update: Weld now combines authored corner normals when multiple source
corners collapse to the same corner within a face, and preserves a UV pin if
either collapsed source corner was pinned. Remaining corners retain their
source-face normal context for interpolation. This source change is unverified.

Source update: Weld now filters duplicate faces after vertex collapse by their
cyclic corner order, winding, and material slot, retaining the first surviving
face's UV and shading data. Runtime topology behavior is unverified.

Source update: imported triangle meshes with blend shapes can now toggle flat/smooth shading and mark/clear hard edges without discarding morph targets. The import shading path expands triangle corners, preserves vertex attributes and materials, and regenerates base and blend-shape normals against the editable hard-edge map. This change has not been built or runtime-verified.

Source update (2026-12-01): the modeling command menu now records the eight most recently invoked commands at the front of its searchable list and preserves that history across workspace capture/restore. Runtime behavior remains unverified.

Source update (2026-12-01): metallic and roughness inspector controls now mutate during the shared drag gesture instead of starting nested undo transactions, so each continuous adjustment is recorded by the numeric control as one change. Runtime interaction remains unverified.

Source update (2026-12-01): material slots can now be removed from the surface inspector; face assignments are shifted to preserve remaining slots and faces using the removed slot return to the default material. Undo/viewport behavior remains unverified.

Source update: duplicating selected faces now copies each face-corner UV pin,
retains source-face normal interpolation on the detached copy, and duplicates
marked hard edges and UV seams onto the cloned topology. This preserves the
original face attributes while keeping the duplicate independently editable.
The source change is unbuilt and unverified.

Source update: face and region inset plus face extrusion now carry pinned UV
corners onto the moved cap and newly generated wall corners, and propagate
authored UV seams from the original perimeter to the corresponding cap edge
and wall boundaries. New wall faces keep calculated shading rather than
borrowing the source cap's normal field. This source change is unbuilt and
unverified.

Source update: plane clipping now keeps a generated cut intersection UV-pinned
when both source edge corners were pinned; unpinned or partially pinned source
edges continue to produce an unpinned intersection. This source change is
unbuilt and unverified.

Source update (2026-12-01): the surface inspector can link a slot to a material
resource already used by any component in the same model document, or detach a
slot with **Make Unique** while retaining its texture references. Albedo,
metallic and roughness edits now replace all in-document references together so
linked slots stay linked. Shader parameter edits use the same shared-resource
replacement and commit/cancel behavior, so undo restores the original material
and canceled drags discard the preview. **Save Material…** creates a reusable
asset and rebinds all linked slots in this document to it. Existing project
material assets can be linked through **Load Material…**. **Make Unique** is the
explicit per-slot detach. A dedicated cross-document binding browser and
runtime/undo verification remain open.

Source update: boundary-edge extrusion now copies pin flags onto its generated wall corners and carries an authored UV seam onto the corresponding outer edge. Bridging two compatible boundary edges copies each endpoint's pin state onto the bridge face, while the original seam and hard-edge metadata remain on the reused boundary edges. Source-only; geometry, UV editor, undo and skin-weight transfer behavior have not been built or runtime-verified.
Source update: sequential bevel now maps an authored seam on the replaced edge to both bevel-strip boundary edges, keeping the new strip split from its adjacent UV charts. This source-only change awaits UV-editor, multi-segment bevel, and undo verification.
Source update: Connect Edges now propagates UV seam flags onto both half-edges when it splits a marked edge, and pins a new midpoint only when both endpoint corners were pinned. The split faces retain their source-face normal mapping. This source-only change awaits UV, geometry and undo verification.
Source update: mesh append now carries corner UV pins and seam edges to translated copies, including correct corner ordering under reflected transforms. This keeps Linear/Radial Array and mirrored mesh composition from dropping authored UV metadata. The Solidify modifier now preserves original pins, maps them onto reversed inner-face corners, keeps seams on both outer and inner shells, and sizes generated wall-pin data to the added faces. These modifier changes are source-only and await modifier-stack, UV, and undo verification.
Solidify also carries imported per-corner normals onto its reversed inner faces (with their orientation flipped) and leaves generated wall normals to be recalculated, keeping the custom-normal face array structurally valid.
Source update: Connect Edges and Connect Vertices now retain authored corner normals on the split faces. Connect Edges interpolates each inserted midpoint normal from its two source corner normals when both are usable; otherwise it leaves the generated corner for calculated shading. This source change awaits custom-normal and undo verification.
Source update: **Quadrangulate** adds a live-preview command for joining compatible neighboring triangles whose normal difference is within a chosen 0–60° limit (25° default). Candidate ranking now includes a dimensionless opposite-edge balance penalty and rejects degenerate side lengths, reducing skinny quad choices without depending on model scale. It retains the conservative **Triangles to Quads** command unchanged. Existing candidate checks continue to preserve material boundaries, hard edges, continuous UVs, convexity, pins and source normals; pairs that do not meet those constraints remain triangles. This provides a quad-dominant cleanup step for curved voxel-remesh output, not a full automatic retopology solver. Source-only; preview, undo, symmetry and weighted-mesh behavior remain unverified.
Source update: edge collapse now retains its source face context for custom corner-normal transfer. Moved corners use the source polygon's interpolated normal when the collapsed position remains on that face; otherwise they use the normalized average of the source corner normals merged at that corner. Existing UV pin and seam remapping is unchanged. This source change awaits custom-normal and undo verification.
Source update: **Quad Remesh** performs the bounded voxel remesh and then the angle-limited, shape-ranked triangle pairing in one undoable command. Resolution and maximum quad normal angle are separate controls, and both parameters participate in Repeat Operation. It accepts valid editable manifold native meshes without live modifiers or rig bindings; imported, modifier-driven, and weighted meshes must first be converted/prepared. Open sheets become thin closed shells. It is a practical quad-dominant reconstruction step, not a general edge-flow retopology solver. Source-only; memory use, geometry quality, undo, and repeat behavior remain unverified.
Source update: the sequential edge bevel path now carries UV pin flags onto the moved face corners, both generated bevel boundaries, and end caps; pin order follows face winding changes. Source-only; UV unwrap, multi-segment, boundary-edge, and undo behavior remain unverified.
The internal topology append path follows the same rule: it retains source corner pins, including explicit generated-corner pins, and reverses pin order when a reflected append reverses face winding.

Source update: editable mesh edge adjacency now uses a deterministic 64-bit signature over face boundaries and vertex indices instead of a 32-bit Variant hash, reducing stale-cache risk after in-place face-array edits. Runtime cache behavior remains unverified.

Source update: closed-source voxel remesh records the intersecting source triangle closest to each shell cell center and projects each generated vertex back to one of the nearby source triangles. This keeps projection work local and bounded instead of scanning every triangle in a potentially large source polygon for each remesh vertex. The projected mesh is accepted only when every triangle retains nondegenerate area and winding; UVs are recomputed using each output face's source polygon. Source and output triangle area checks and closest-point fallback now avoid fixed world-unit cutoffs. Source-only; geometry fidelity, UV behavior, memory, and runtime remain unverified.

Source update: parametric gears expose hub radius and raised hub height. A nonzero hub is generated as connected topology with an optional through-bore; zero height retains the original flat gear. The bore and hub radii are constrained to the gear root. This source change has not been built or runtime-verified.

Source update: Repeat operation now remembers successful immediate mesh operations as well as dialog-based edits; a failed dialog operation no longer replaces the last successful operation. This behavior is unbuilt and unverified.

Source update: a completed viewport push/pull records its extrusion distance for Repeat operation; canceled or failed weighted extrusions do not replace the previous operation. This has not been built or runtime-verified.

Source update: linear and radial arrays now retain their input and report the vertex budget when the requested full array exceeds 150,000 vertices, instead of silently producing a partial array. The modifier inspector displays the error. This is unbuilt and unverified.

Source update: array modifiers now assemble instances into one topology and build once, rather than copying the accumulated mesh for every instance. Material assignments, corner normals, UV pins/seams and hard edges use the topology append path. Runtime and attribute verification are outstanding.

Source update: radial arrays expose start angle, sweep, and an optional end copy for partial arcs. Existing arrays default to the previous full-circle spacing. Source-only; UI, undo and geometry behavior have not been runtime-verified.

Source update: radial arrays can keep every copy in the original orientation, and linear arrays can use a custom three-axis offset. Existing modifiers retain their former defaults. The controls and generated geometry remain unbuilt and unverified.

Source update: radial arrays expose a local-space center, allowing the sweep to orbit a chosen point. Zero remains the default to preserve existing arrays. The center controls and transforms are unbuilt and unverified.

Source update: array modifiers preflight face and corner counts as well as vertices, to bound temporary topology allocations on meshes with many polygons. Requests above the budget keep the input and report a limit. This remains unbuilt and unverified.

Source update: if an evaluated mesh exceeds the interactive limit before a later enabled modifier, the stack now reports the skipped operation instead of silently stopping. This source change is unbuilt and unverified.

Source update: parametric gears expose an outer edge bevel (a one-segment radial chamfer) alongside the raised hub and through-bore. Width is constrained by gear radius and thickness. Zero preserves the prior shape. This geometry and its UI are unbuilt and unverified.

Source update: gear bevel, bore and hub controls now display ranges consistent with the generator's current radius and thickness, including finer steps for small gear details. This UI change is unbuilt and unverified.

Source update: retopology boundary snapping now derives its world-space acceptance radius from the viewport camera projection of the 12-pixel pick radius. The snap distance tracks viewport zoom instead of grid spacing. Source-only and unverified.
Source update: Flip normals now reverses per-corner custom normals, vertex colors and UV pin flags together with face winding and UVs. Authored normals are also negated so their direction matches the flipped face. The regular and weighted-mesh flip paths share the same helper. Source-only; builds and tests remain skipped.
Source update: Make winding consistent now also reverses flattened UV pin flags for each face whose winding changes; pins remain attached to their original UV corners alongside UVs, authored normals and colors. Source-only; builds and tests remain skipped.
Source update: custom corner normals now follow non-rigid vertex changes in viewport transforms, sculpt dabs, retopology projection and live retopology fit. Each face normal change rotates its authored corner normals while preserving per-corner splits; invalid or degenerate faces retain their prior normals. This remains source-only and unverified.
Implementation detail: the normal-follow pass snapshots one normal per face rather than another full vertex array, and only allocates that cache for meshes with authored corner normals.
Source update: attaching a growth surface from another component now uses the shared transformed-mesh append path instead of changing only its vertices. The attachment preserves inverse-transpose custom normals, mirrored winding, corner colors, UV pins/seams and hard edges in the receiving component space.

Convex bevel precision: narrow bevels now use their requested width and width-relative plane/vertex tolerances instead of a fixed 0.0001-unit minimum. An isolated Godot geometry check passed for both a 0.00001-unit bevel and a normal-width bevel; full workspace and extreme-coordinate verification remain outstanding.

Convex rounded bevels now place each segment on the same rounded cross-section instead of using equal offsets that made intermediate planes redundant. Focused Godot checks produced the expected 3, 8 and 16 strips at ordinary widths and 3 at a narrow width. A very narrow 8-segment case exposed float precision limits; closed-source bevels now reject non-manifold output rather than commit it. Full workspace validation is still outstanding.

Bevel precision follow-up: plane intersections and face classification now use double precision before conversion to mesh vertices. The previously rejected 0.00001-unit eight-segment bevel now passes the focused manifold check; the same fixture passed 16 segments, ordinary sizes, a rotated box and an all-edge bevel. The closed-mesh safety guard remains for cases beyond representable precision.

Bevel profile verification: five sampled profile values retained all five strips and closed topology in the focused Godot box fixture, and the extreme profiles produced different vertex positions. The current profile changes segment distribution along a rounded cross-section; arbitrary custom cross-section shapes remain unimplemented.

Bevel shape follow-up: convex multi-segment bevels now use a convex superellipse cross-section, with 0.5 retaining the circular profile and the shape setting changing the cross-sectional geometry. Focused Godot checks compared cross-section areas at three settings and checked closed topology across profiles on every edge of a skewed box. Arbitrary user-drawn profile curves are still not implemented.

Concave bevel follow-up: end caps now follow every strip endpoint, eliminating open edges for multi-segment bevels; the shape control changes their cross-section, and the fixed minimum width was removed. A focused Godot fixture passed all 18 individual edges and 117 disjoint edge pairs on a closed L-shaped prism, plus a small-scale case. Shared-corner selections, full editor behavior and undo/redo remain to be verified.

Concave object bevel: an empty edge list now applies the operation to the whole mesh, with a 256-edge interactive limit. Intermediate sequential meshes are disposed promptly. Focused Godot checks passed for all edges of the L-shaped prism, all 36 shared-edge pairs and all 12 three-edge corners. In component modes, an empty selection is rejected instead of accidentally beveling the whole mesh. Full editor and undo/redo tests remain outstanding.

Concave bevels now skip coplanar triangulation diagonals for whole-object and explicit edge selections. A focused Godot fixture passed both modes on a triangulated L-shaped closed mesh; broader imported-asset and editor undo/redo verification remains outstanding.

Concave bevels now carry a selected hard-edge marking onto both boundaries of the new strip, matching existing UV-seam handling. A focused Godot fixture verified that all resulting marks refer to actual edges and that two face materials and vertex colors survive a bevel. Full imported-asset and workspace validation remains outstanding.

Concave bevel surface mapping now follows the shaped ring parameter for UVs and corner colors, and cap corners use matching values where they meet the bevel strip. Focused Godot checks verified the profile-dependent UV value, red-to-blue corner color interpolation and strip-to-cap continuity; full imported-asset and workspace tests remain outstanding.

Convex bevel surface marks: UV seams and hard edges now follow the two bevel-strip boundaries and surviving original segments without inheriting unrelated marks from reused vertex indices. A focused Godot geometry fixture passed a five-segment marked box and the existing bevel regression cases; editor interaction and undo remain unverified.

Convex bevel reconstructed corners now map UV pins by source position and interpolate authored normals from source faces, avoiding unrelated source attributes when vertex numbers are reused. A focused Godot fixture checked unchanged pinned corners and custom normals, plus the existing bevel regressions; full workspace verification remains outstanding.

Convex bevel strip UVs and corner colors now blend between adjacent source faces using each reconstructed vertex's cross-section position, so neighboring strip segments share the same surface values. A focused Godot box fixture checked intermediate UV/color values and continuity; full editor verification remains outstanding.

Large convex bevel profiles now use the bounded sequential solver when their estimated plane count exceeds the convex solver budget; explicit selections share the same 256-edge safety limit as whole-object edits. A focused Godot fixture passed an eight-segment bevel on all box edges; full editor and undo verification remain outstanding.

Selection shrink now treats the outside of open mesh boundaries as unselected in vertex and edge modes, consistent with face mode. A focused Godot fixture passed all three modes on a 3-by-3 open sheet; editor interaction remains unverified.

The Arch generator now collapses a zero or effectively zero inner arc to one point instead of emitting coincident vertices and degenerate faces. A focused Godot geometry fixture validated the zero-radius arch and default basic primitives; full interactive creation remains unverified.

A focused primitive parameter sweep checked mesh validation and consistent shared-edge winding at selected arch, torus, pipe, gear, rounded-box, and staircase limits. Equivalent project regression cases were added; this does not replace interactive or visual verification.

UV editor pin checks now build one face-offset lookup per operation instead of rescanning preceding faces for each corner, reducing island drag and transform work on dense meshes. Seam hit testing also rejects clicks that miss every edge. A focused Godot fixture checked pin lookups and seam hit/miss behavior; full interactive and performance testing remain outstanding.

UV pins now hold every coincident copy of a vertex within the same connected island, so moving a corner or island cannot accidentally split a welded UV point; UV seams remain independent. A focused Godot fixture checked pin propagation across connected corners, isolation across separate islands, and an actual pinned island drag. Full editor and undo verification remain outstanding.

Pin toggling now updates every welded copy in the active UV island, including legacy cases where only one copy was pinned; it does not cross seams. A focused Godot fixture verified pin, unpin, seam isolation, and island dragging. A workspace regression was added but has not been run in the full application.

Model import now computes sibling-name counts once per parent instead of rescanning all siblings for each node. A focused Godot fixture imported an 800-child hierarchy and verified parent links and the existing component-ID format; this is not a full application performance benchmark.

Material face reassignment and removal of a used/remapping slot are temporarily guarded on imported or rigged geometry: directly changing face material IDs can otherwise discard original surface attributes, morphs, or skin data. Material parameter edits and unused trailing-slot removal remain available. Full source-surface remapping is still required to make these assignments editable safely; a focused Godot fixture checked the guard, not the full UI workflow.

Imported unrigged ArrayMesh face-material assignment and used-slot removal now rebuild surface index groups while preserving original vertex channels and blend shapes. Existing material slots remain available, and rebuilt surfaces retain their slot mapping. Ambiguous source triangles, skin bindings, line/point surfaces, excessive expansion and LOD-bearing splits remain guarded. A focused Godot fixture passed split, repeated reassignment and removal with UV2, colors and a blend shape; full editor, undo, asset reload and rigged-mesh workflows remain unverified.

Imported shading rebuilds now honor and preserve the material-slot map created by imported face reassignment, including multiple surfaces using the same slot. The mapping, UV2 and blend shape survived a focused ArrayMesh save/reload fixture; shading rebuild also retained the mapping in that fixture. Ambiguous coincident triangles remain guarded, and full workspace undo is unverified.

Repartitioned imported meshes retain logical material-slot metadata through shading rebuilds and supported modifier evaluation/application, including repeated slots and the default slot. A focused Godot fixture checked save/reload, shading rebuild and the modifier handoff; full modifier-stack and editor undo integration remain unverified.

A focused Godot fixture now exercises the actual Twist modifier on a repartitioned imported mesh with a blend shape and repeated material slots; evaluation and the material-application handoff passed. Other modifier types and full editor/undo integration remain unverified.

The focused repartitioned-mesh fixture also passed Taper, Linear Array and Radial Array evaluation with blend shapes and repeated material slots. This is limited to the exercised fixture; other modifier paths and UI undo still need verification.

Compatible rig-bound imported ArrayMesh material splits now stage a copied binding, duplicate per-surface weights and vertex influence locks, and rebuild the skin before applying the change. Incompatible or unadopted skin sources remain guarded. A focused fixture verified mapping and lock duplication with a surrogate skin renderer; the actual rig renderer, deformation, undo and full workspace still need verification.

A focused Godot fixture using the actual extracted skin-rendering and transform methods verified that compatible rigged material splits preserve two-bone weights (within Godot's weight quantization), vertex locks, mesh-to-rig transform and blend-shape arrays. Posed deformation, undo and full editor integration remain unverified.

A focused Godot fixture compared the actual CPU deformation routine before and after a compatible two-bone material split with non-identity mesh-to-rig transform, distinct bone poses and an active blend shape. Both output surfaces matched the original. The fixture uses simple root-bone rest transforms; full editor, GPU rendering and undo integration remain unverified.

Imported material splits now retain LOD triangles when they match source triangles or when their vertices identify one common material. Each output surface receives its own LOD index buffers. Splits still stop safely when the source material is ambiguous or a material would have no triangles at an existing LOD, which ArrayMesh cannot express as an empty surface. Focused Godot fixtures covered original and simplified triangles and the empty-partition guard; full workspace and rigged LOD rendering remain unverified.

A focused Godot fixture also checked that the rig skin renderer carries the split LOD index buffers into both resulting skin surfaces. A workspace test was added for assigning material to a bound imported mesh and undoing and redoing the assignment with its LODs; that full workspace test has not yet been run.

Material regions that disappear at an LOD are now represented with a non-rendering degenerate triangle instead of blocking reassignment. Base buffers receive non-rendering padding when needed to meet Godot's requirement that LOD index buffers be shorter. Repartitioning ignores this padding, so later assignments remain possible. A focused Godot fixture covered disappearance and repeated reassignment. Some subsequent imported-shading rebuilds can still reject padded LODs; full workspace and rendering checks remain open.

Imported shading rebuilds now ignore the non-rendering padding and retain disappearing LODs, adding padding back to the rebuilt index buffer as needed. A focused Godot fixture exercised this path with a blend shape. The full workspace, GPU rendering and undo workflows remain unverified.

Face material assignment and removal also support native meshes attached rigidly to a bone when the binding source still matches the editable native geometry. The operation stages a replacement source and binding, preserves the attachment transform, and records logical material slots even when slot numbers are non-contiguous. Modified, morphing, LOD-bearing or otherwise mismatched rigid sources remain guarded. A focused Godot fixture checked a quad attachment and a rejected mismatched source; editor undo and scene rendering remain unverified.

Material assignment and removal now also support compatible native meshes with painted skin weights. Editable polygon triangles are matched to their binding source, material surfaces are repartitioned, and skin weights and influence locks are copied with the surfaces. Repeated assignments remain editable; changed geometry, ambiguous triangles and incompatible sources are rejected. A focused Godot fixture checked a two-bone split, repeated assignment and stale-geometry rejection. Full editor undo and posed scene rendering remain unverified.

A focused Godot check compared the actual CPU-deformed vertices before and after a native weighted material split with two differently posed bones. It also checked a native source using a non-contiguous material slot. GPU scene rendering and the complete workspace undo workflow still require verification.

Coincident triangles no longer block material reassignment when every indistinguishable triangle receives the same target material. Conflicting assignments still stop safely because the editable faces cannot be uniquely matched to the source channels. A focused Godot fixture checked both cases and retained both triangles.

Triangle pairing now keeps explicitly marked UV seams and discontinuities in authored corner normals or colors, even when the UV positions themselves match. Compatible triangles can still be joined. A focused Godot geometry fixture checked the three boundary types and an ordinary pair; full workspace and undo interaction remain unverified.

Solidify's generated boundary walls now inherit the material slot of their adjoining source face instead of always using slot zero. A focused Godot fixture checked two disconnected faces using different slots; full modifier-stack interaction remains unverified.

Solidify at zero thickness now leaves the source unchanged instead of producing coincident shells and degenerate walls. Negative thickness reverses the completed shell's winding and corresponding corner data so the displaced exterior faces outward. A focused Godot fixture checked both directions, the zero case and side-wall materials.

Subdivision now retains its full input and reports an error if any requested level exceeds the topology budget, rather than leaving a partially subdivided result that appears complete. A focused Godot fixture exercised failure on the third level after two successful levels.

Modifier errors are shown once above the stack. An unsuccessful Bevel and non-finite modifier amount retain the input and report an error, so Apply through here cannot silently discard the failed modifier. Failed blend-shape material remapping also restores the component's previous material list. A focused Godot fixture checked successful, zero-width and failed Bevel cases; the workspace error display and material rollback need interactive verification.

Modifier evaluation now stops at the first failed operation, preserving the output of preceding operations and leaving later ones unevaluated. The stack error identifies the failed modifier and says when later modifiers were skipped. A focused Godot fixture exercised a failed Bevel and a Boolean without a cutter after an earlier edit; the full editor workflow remains unverified.

Component orientation matching now extracts proper rotation frames from scaled or mirrored transforms and applies their relative rotation without changing the subject's scale, reflection or shear. Focused Godot checks covered mirrored nonuniform scale and a sheared component; full alignment UI and undo interaction remain unverified.

The alignment menu now includes **Match world bounds**, which scales each selected component along its existing local axes to match the reference's axis-aligned world dimensions while keeping its center and handedness. It supports reachable rank-deficient and flat cases and reports when the requested bounds cannot be reached without collapsing or flipping an axis. Focused Godot checks covered rotated, mirrored, flat, constrained and impossible cases; a session undo/redo regression was added but has not been run.

Alignment now resolves component references after canceling a pending source preview and refuses to join an unrelated active gesture. An isolated Godot fixture exercised the actual alignment method on a parented component after document replacement and checked a lightweight undo; the full workspace history regression remains unverified.

Alignment and distribution now measure visible child meshes as part of a selected parent, including nested transforms, rather than using only the parent's pivot or own mesh. Position and orientation changes preserve the combined world-bounds center; hidden descendants are excluded. World-bounds scaling is rejected if the hierarchy's actual transformed bounds cannot be matched accurately. An isolated Godot fixture checked placement of a rotated hierarchy with a hidden child; full workspace undo remains unverified.

For shading, UV and other edits that rebuild a current imported mesh without blend shapes, an ambiguous surface rebuild now cancels the edit instead of silently falling back to the simpler native mesh and dropping additional imported channels. A focused Godot fixture checked an ambiguous source with a second UV set; full session interaction remains unverified.

Imported shading and UV rebuilds can now match separate topology vertices at the same position when their triangle position sets are distinct. Overlapping triangles can also be matched by their original per-corner UVs, including while those UVs are being edited. Indistinguishable overlaps and edits that independently move or delete coincident vertices remain guarded. Focused Godot fixtures verified second-UV associations, reordered UV-distinct overlaps, UV edits and the indistinguishable-overlap guard; complete workspace integration remains unverified.

Manual UV-editor gestures now rebuild current imported surfaces before committing, preserving their other channels. Bound meshes transfer weights and locks using the original per-corner UVs, then update the skin in the same undoable gesture. A failed transfer cancels the gesture. Focused isolated Godot checks covered an imported overlapping-face mesh and a two-bone binding with distinct weights; full UI gesture and history behavior remain unverified.

UV actions now refuse to join an unrelated active gesture, and cancel their new gesture if beginning it restores a different model. This prevents stale mesh references from being edited after a pending source operation is canceled. A focused Godot canvas fixture checked ordinary seam toggling, the active-gesture guard and document replacement; complete workspace UI interaction remains unverified.

Manual UV editing can now add a first UV channel to a compatible imported skin. The surface rebuild records exact source-corner indices, allowing distinct weights and influence locks on coincident vertices to be transferred even without source UVs. Unidentifiable overlapping faces remain guarded. Focused Godot checks covered UV-free skins, distinct weights and locks; real session undo/redo regressions are added but have not been run.

## Modeling reliability checkpoint — December 9, 2026

Development branch: `dev/model-workspace-reliability`. Application changes are
C#; CI builds, imports resources and executes regression scenes, without
exporting the application. See the
[code comparison](https://github.com/Hi62384/kiwi-studios-2/compare/51e7b8713d50eaac2ab9358e14f5e2a32404a750...21f1ef6f28b87e9399af65dbf77ae8471fd3d243).

- Retopology and viewport picking invalidate cached geometry and drafts when
  reference meshes, skin resources or bindings change in place. Frozen posed
  edits refuse to continue through a changed reference pose.
- Asynchronous Boolean evaluation is guarded by document, revision, selection,
  mode and gesture ownership; rejected/canceled operations preserve the
  operands. Closed, consistently oriented manifold operands and bounded input
  complexity are required.
- Voxel remeshing uses scale-normalized intersection tests and supports open
  triangle shells. Bevel and cut inputs are validated before expensive work.
  Vertex subdivision splits incident edges without changing selection mode
  before the undo snapshot.
- Imported surface and shape reconstruction preserves supported source
  channels and produces appropriate normals when position-only morphs gain
  generated topology. Unambiguous material/UV/skin associations remain a
  prerequisite for destructive edits.
- UV windows and numeric inspector drags guard their own history
  transactions, rather than canceling or committing another tool's gesture.
  History accounting includes retained imported mesh allocations; cache and
  topology budgets bound expensive work. These are memory safeguards, not a
  measured application RAM benchmark.

The branch-specific regression workflow uses Godot 4.6.1 .NET, Linux Xvfb
and Mesa GL compatibility with dummy audio. Builds and test scenes are run
serially. The [third run](https://github.com/Hi62384/kiwi-studios-2/actions/runs/48408237716)
passed the full C# build, project import, model workspace and scene
integration suites. Its geometry suite recorded 570 passing checks and
one failed vertex subdivision check; remaining suites exposed inspector,
posed extrusion, rig key-addressing and duplicate-move failures, and a
GPU silhouette coordinate mismatch. The in-place mesh/skin picking and
draft invalidation checks passed. Subsequent corrections are in
`21f1ef6f28b87e9399af65dbf77ae8471fd3d243`, with
[verification run 4](https://github.com/Hi62384/kiwi-studios-2/actions/runs/48410008180).
Use that run's actual reports for the final code checkpoint; compilation
alone is not acceptance.

This is not a declaration of full workspace completion. Arbitrary
non-manifold or ambiguous topology edits, production-quality automatic
edge-flow retopology, general curved-chart UV parameterization, and
unsafe imported-channel transfers remain constrained. The requirement
ledger still includes 49 unaudited modeling requirements (66 total);
its acceptance statuses have not been promoted based only on these
regressions. Windows/Forward+ interactive acceptance and measured RAM
usage are outstanding.
