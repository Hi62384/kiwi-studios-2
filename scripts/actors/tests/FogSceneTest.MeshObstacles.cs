using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogSceneTest
{
    private async Task LinkedMeshObstacleTimeline(ActorTimelineEditor editor, ActorData fog)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        using var box = new BoxMesh { Size = Vector3.One * 2 };
        using var source = box.SurfaceGetArrays(0);
        using var arrays = new GArray();
        arrays.Resize((int)Mesh.ArrayType.Max);
        var points = source[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        arrays[(int)Mesh.ArrayType.Vertex] = points;
        arrays[(int)Mesh.ArrayType.Index] = source[(int)Mesh.ArrayType.Index];
        using var shape = new GArray();
        shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex] = points.Select(p => p.X > 0 ? Vector3.Right : Vector3.Zero).ToArray();
        using var mesh = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
        mesh.AddBlendShape("Stretch");
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
            new Godot.Collections.Array<GArray> { shape });
        string path = $"user://fog_posed_obstacle_{ActorData.new_id()}.res";
        string textPath = path[..^4] + ".tres";
        const string slot = "fog_mesh_obstacle_0";
        Check(ResourceSaver.Save(mesh, path) == Error.Ok, "Closed morphing obstacle mesh saves");
        ActorData? actor = null;
        try
        {
            Check(ResourceSaver.Save(mesh, textPath) == Error.Ok, "Closed morphing obstacle text resource saves");
            foreach (string assetPath in new[] { path, textPath })
            {
                var loaded = KiwiModelSourceLink.load_resource(assetPath) as ArrayMesh;
                Check(loaded != null && loaded.GetSurfaceCount() == 1 && loaded.GetBlendShapeCount() == 1,
                    $"Native morph source round-trips through model source cache ({assetPath}, exists={ResourceLoader.Exists(assetPath)})");
            }
            var clip = Create(editor, "basic_mesh", new Settings
            {
                [new StringName("position")] = Vector3.Zero,
                [new StringName("rotation")] = Vector3.Zero,
                [new StringName("scale")] = Vector3.One
            });
            // Supplying mesh_path to create_actor imports a model hierarchy
            // and returns its Point3D root, not a standalone mesh actor.
            // Exercise assignment to an existing native mesh actor here.
            clip.start_time = 0; clip.duration = .5; clip.layer = editor.model.clips.Count - 1;
            actor = editor.model.actor_for_id(clip.actor_id)!;
            Check(actor.type_id.ToString() == "basic_mesh" && !actor.scene_instance_root,
                "Standalone obstacle fixture selects the actual Basic Mesh actor");
            actor.set_value("mesh_path", path);
            Check(actor.get_value("mesh_path", "").AsString() == path, "Mesh actor retains its authored resource path");
            actor.values["physics"] = new Settings { ["enabled"] = false };
            actor.values["model_shape_weights"] = new Settings { ["Stretch"] = 0.0 };
            var track = new ActorAnimationTrack { path = new[] { "model_shape_weights", "Stretch" }, label = "Obstacle stretch" };
            track.keys.Add(new ActorKeyframe { time = 0, value = 0.0 });
            track.keys.Add(new ActorKeyframe { time = .25, value = 1.0 });
            actor.animation_tracks.Add(track);
            fog.set_value("fog_obstacles", true);
            fog.set_value("fog_character_proxies", false);
            fog.set_value("fog_obstacle_motion", 1.0);
            fog.set_value(slot, actor.id);
            fog.set_value("fog_mesh_obstacle_1", actor.id);
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            physics.mark_dirty();
            Settings State() => physics.display_states[fog.id].AsGodotDictionary();
            await Seek(editor, 0);
            var initial = State()["fog_solid"].AsByteArray();
            int n = State()["fog_n"].AsInt32();
            var grid = FogTransportOperations.Topology(n).Positions;
            var size = State()["fog_size"].AsVector3();
            int center = Enumerable.Range(0, grid.Length).OrderBy(i => (grid[i]*size).DistanceSquaredTo(new Vector3(.25f,.25f,.25f))).First();
            int extended = Enumerable.Range(0, grid.Length).OrderBy(i => (grid[i]*size).DistanceSquaredTo(new Vector3(1.25f,.25f,.25f))).First();
            Check(initial[center] != 0 && initial[extended] == 0,
                $"A closed non-physics mesh occupies only its current interior (cells={initial.Count(v => v != 0)}, center={grid[center] * size}, extended={grid[extended] * size}, status={physics.status})");
            Check(FogMotionDefinition.dependencies(fog).Count(v => v == actor.id) == 1,
                "Repeated mesh links are deduplicated in scene dependencies");
            using var copy = fog.copy_actor();
            FogMotionDefinition.remap_actor(copy, new Settings { [actor.id] = "copied-obstacle" });
            Check(copy.get_value(slot).AsString() == "copied-obstacle" &&
                copy.get_value("fog_mesh_obstacle_1").AsString() == "copied-obstacle" &&
                fog.get_value(slot).AsString() == actor.id, "Copied fog remaps both posed mesh obstacle links");
            FogMotionDefinition.remap_actor(copy, new Settings(), true);
            Check(copy.get_value(slot).AsString().Length == 0 &&
                copy.get_value("fog_mesh_obstacle_1").AsString().Length == 0, "Copied fog clears unresolved external mesh links");
            await Seek(editor, .2);
            var posed = State()["fog_solid"].AsByteArray();
            var speed = State()["fog_boundary_velocity"].AsVector3Array();
            var density = State()["fog_density"].AsFloat32Array();
            Check(posed[extended] != 0 && !posed.SequenceEqual(initial) &&
                density.Where((_, i) => posed[i] != 0).All(value => value == 0),
                $"Historical blend-shape animation changes fog occupancy and displaces concentration (cells={posed.Count(v => v != 0)}, status={physics.status})");
            Check(speed.Any(v => v.X > .1f), $"Expanding posed mesh contributes an outward boundary wake (peak_x={speed.Max(v => v.X):F3})");
            await Seek(editor, 0);
            await Seek(editor, .2);
            Check(State()["fog_solid"].AsByteArray().SequenceEqual(posed) &&
                State()["fog_density"].AsFloat32Array().SequenceEqual(density) &&
                State()["fog_boundary_velocity"].AsVector3Array().SequenceEqual(speed),
                "Posed obstacle occupancy and approximate wake replay deterministically");
            string before = KiwiPhysicsSettings.fingerprint(editor.model);
            track.keys[1].value = .1;
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            physics.mark_dirty();
            await Seek(editor, .2);
            Check(State()["fog_solid"].AsByteArray()[extended] == 0 &&
                KiwiPhysicsSettings.fingerprint(editor.model) != before,
                "Editing a linked mesh deformation invalidates fog replay");
            track.keys[1].value = 1.0;
            fog.set_value("fog_obstacle_motion", 0.0);
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            physics.mark_dirty();
            await Seek(editor, .2);
            Check(State()["fog_solid"].AsByteArray().SequenceEqual(posed) &&
                State()["fog_boundary_velocity"].AsVector3Array().All(v=>v.IsZeroApprox()),
                "Disabling wake influence preserves deformed occupancy");
            await Seek(editor, .6);
            Check(State()["fog_solid"].AsByteArray().All(v=>v==0), "An inactive linked mesh no longer blocks fog");
            // Evaluate the historical source without a display runtime.
            using var past = FogActorOperations.PrepareHistoricalActorBoundary(actor, null, Transform3D.Identity, physics, 0);
            using var stretched = FogActorOperations.PrepareHistoricalActorBoundary(actor, null, Transform3D.Identity, physics, .2);
            string pastError = past.GetValueOrDefault("error", "").AsString();
            string stretchedError = stretched.GetValueOrDefault("error", "").AsString();
            Check(pastError.Length == 0 && stretchedError.Length == 0 &&
                past.ContainsKey("world_to_unit") && stretched.ContainsKey("world_to_unit") &&
                (past["world_to_unit"].AsTransform3D() * new Vector3(1.25f, .25f, .25f)).X > 1 &&
                (stretched["world_to_unit"].AsTransform3D() * new Vector3(1.25f, .25f, .25f)).X < 1,
                $"Historical mesh occupancy is available without an active visual runtime ({pastError}; {stretchedError})");

            // Normal file-drop/model insertion creates a Point3D instance
            // root containing mesh actors. An explicit link to that root
            // must use the actual child geometry, not an empty group.
            int selectedLayer = editor.model.selected_layer;
            ActorData? group = null;
            try
            {
                editor.model.selected_layer = editor.model.clips.Count + 1;
                var imported = Create(editor, "basic_mesh", new Settings { [new StringName("mesh_path")] = textPath });
                group = editor.model.actor_for_id(imported.actor_id)!;
                var child = editor.model.actors.FirstOrDefault(a => a.parent_id == group.id &&
                    a.type_id.ToString() == "basic_mesh");
                Check(group.scene_instance_root && child != null, "Native model insertion creates a group with a real mesh child");
                if (child != null)
                {
                    imported.start_time = 0;
                    imported.duration = .5;
                    var childClip = editor.model.clip_for_actor_id(child.id)!;
                    childClip.start_time = 0;
                    childClip.duration = .5;
                    // Link the hierarchy and one of its own children:
                    // the same geometry must be rasterized only once.
                    fog.set_value(slot, group.id);
                    fog.set_value("fog_mesh_obstacle_1", child.id);
                    fog.set_value("fog_obstacle_motion", 1.0);
                    editor.model.EmitSignal(ActorTimeline.SignalName.changed);
                    physics.mark_dirty();
                    await Seek(editor, 0);
                    var importedSolid = State()["fog_solid"].AsByteArray();
                    Check(importedSolid.SequenceEqual(initial) && importedSolid[center] != 0 && importedSolid[extended] == 0,
                        $"Imported model hierarchy uses child mesh occupancy (cells={importedSolid.Count(v => v != 0)}, status={physics.status})");
                    fog.set_value("fog_mesh_obstacle_1", "");
                    editor.model.EmitSignal(ActorTimeline.SignalName.changed);
                    physics.mark_dirty();
                    await Seek(editor, 0);
                    string groupSignature = KiwiPhysicsSettings.fingerprint(editor.model);
                    Vector3 originalPosition = child.get_value("position", Vector3.Zero).AsVector3();
                    child.set_value("position", originalPosition + Vector3.Right * 1.5f);
                    editor.model.EmitSignal(ActorTimeline.SignalName.changed);
                    physics.mark_dirty();
                    await Seek(editor, 0);
                    var shiftedSolid = State()["fog_solid"].AsByteArray();
                    Check(KiwiPhysicsSettings.fingerprint(editor.model) != groupSignature &&
                        shiftedSolid[center] == 0 && shiftedSolid[extended] != 0,
                        "Editing a mesh inside a linked group invalidates fog occupancy and replays the new pose");
                    child.set_value("position", originalPosition);
                    editor.model.EmitSignal(ActorTimeline.SignalName.changed);
                    physics.mark_dirty();
                    await Seek(editor, 0);
                    Check(State()["fog_solid"].AsByteArray().SequenceEqual(importedSolid),
                        "Restoring the child pose restores the group occupancy");
                    string beforeSave = physics.signature;
                    physics.invalidate_asset(textPath);
                    Check(beforeSave.Length > 0 && physics.dirty && physics.signature.Length == 0,
                        "Saving a non-physics mesh asset used by a linked fog group invalidates its replay cache");
                    await Seek(editor, .6);
                    Check(State()["fog_solid"].AsByteArray().All(v => v == 0),
                        "Expired imported hierarchy no longer blocks fog");
                }
            }
            finally
            {
                editor.model.selected_layer = selectedLayer;
                if (group != null) group.set_value("position", Vector3.Up * 20);
            }
        }
        finally
        {
            fog.set_value(slot, "");
            fog.set_value("fog_mesh_obstacle_1", "");
            fog.set_value("fog_obstacle_motion", 1.0);
            if (actor != null) actor.set_value("position", Vector3.Up * 20);
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            physics.mark_dirty();
            await Seek(editor, .6);
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(textPath);
        }
    }
}
