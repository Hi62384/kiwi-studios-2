using System;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ClipboardLibraryTest
{
    private static ActorObjectData LoadObject(string path) =>
        ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);

    private static string TexturePath(ActorObjectData material) =>
        material.values[new StringName("albedo_texture")].As<ActorObjectReference>().embedded!.values[new StringName("source")].AsString();

    private static void Write(string path, string contents)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file == null) throw new InvalidOperationException($"Could not write {path}");
        file.StoreString(contents);
    }

    private void Persistence()
    {
        using var store = KiwiClipboardStore.open_store("user://clipboard_fixture/library_" + ActorData.new_id());
        try
        {
            Check(store.folder_valid("default") && Entries(store).Count == 0, "An independent library begins with the Default folder");
            string source = store.root.PathJoin("source.png");
            using var bitmap = Image.CreateEmpty(8, 6, false, Image.Format.Rgba8);
            bitmap.Fill(new Color(.2f, .7f, .4f, .8f));
            bitmap.SavePng(source);
            using var texture = new ActorObjectData
            {
                type_id = "image", values = new Settings { [new StringName("source")] = source }
            };
            using var material = new ActorObjectData
            {
                type_id = "material", values = new Settings
                {
                    [new StringName("albedo_texture")] = ActorObjectReference.from_object(texture), [new StringName("roughness")] = .35
                }
            };
            string id = store.save(material, "Leaf material");
            Check(id.Length > 0 && store.data["default_slot"].AsString() == id, "Saving a material creates a Default Slot snapshot");
            using var snapshot = LoadObject(store.entry_path(id));
            Check(snapshot != null && snapshot.type_id == new StringName("material"), "Snapshot retains its native editable resource type");
            string copied = TexturePath(snapshot!);
            Check(copied != source && FileAccess.FileExists(copied), "Embedded texture dependencies are copied");
            DirAccess.RemoveAbsolute(source);
            using var restored = Image.LoadFromFile(copied);
            Check(Math.Abs(restored.GetPixel(0, 0).G - .7f) < .005f, "Original media can disappear without breaking the snapshot");

            string folder = store.create_folder("Materials", "");
            string nested = store.create_folder("Plants", folder);
            string payload = store.entry_path(id);
            Check(store.move(new[] { id }, nested) && store.rename(id, "Fresh leaf"), "Resources can move into nested folders and be renamed");
            Check(store.entry_path(id) == payload && payload.Length > 0, "Renaming and moving keep the stored payload");
            using (var reopened = KiwiClipboardStore.open_store(store.root))
            {
                var entry = Entries(reopened)[id].AsGodotDictionary();
                Check(entry["name"].AsString() == "Fresh leaf" && entry["folder"].AsString() == nested,
                    "Reopening restores persistent names and folders");
                reopened.close();
            }
            Check(!store.move(new[] { folder }, nested) && store.folder_valid(folder), "Folder cycles are rejected");
            store.set_default(id);
            store.delete(new[] { id });
            Check(store.entry_path(id).Length == 0 && store.entry_path(id, true).Length > 0, "Deletion retains recoverable bytes");
            store.history!.Undo();
            Check(store.entry_path(id).Length > 0, "Library deletion undoes independently");
            store.history.Redo();
            store.delete(new[] { id }, true);
            Check(store.entry_path(id).Length > 0, "Deleted entries can be restored");

            string firstProject = store.root.PathJoin("Project A");
            string secondProject = store.root.PathJoin("Project B");
            DirAccess.MakeDirRecursiveAbsolute(firstProject);
            DirAccess.MakeDirRecursiveAbsolute(secondProject);
            string first = store.materialize(id, firstProject);
            string second = store.materialize(id, secondProject);
            Check(first.Length > 0 && second.Length > 0 && first != second, "Each project receives its own copy");
            Check(store.materialize(id, secondProject) == second, "Repeated imports reuse project-local dependencies");
            using var local = LoadObject(second);
            Check(FileOperations.is_path_inside(secondProject, TexturePath(local)), "Imported dependencies stay inside the destination project");
            local.values[new StringName("roughness")] = .9;
            ResourceSaver.Save(local, second);
            using var original = LoadObject(store.entry_path(id));
            Check(Mathf.IsEqualApprox(original.values[new StringName("roughness")].AsDouble(), .35), "Project edits leave the snapshot intact");

            Check(store.save(material, "Broken material").Length == 0 && Entries(store).Count == 1,
                "Missing dependencies are rejected without creating a broken shortcut");
            string next = store.save(original, "Another material");
            Check(next.Length > 0 && Entries(store).Count == 2 && store.data["default_slot"].AsString() == next,
                "Quick save retains old entries and changes the Default Slot");
            store.set_default(id);
            using (var reopened = KiwiClipboardStore.open_store(store.root))
            {
                Check(reopened.data["default_slot"].AsString() == id, "Manual Default Slot selection persists");
                reopened.close();
            }
            int count = Entries(store).Count;
            store.move(new[] { id }, nested, true);
            Check(Entries(store).Count == count + 1, "Duplicating retains both entries");

            var actor = new ActorData
            {
                type_id = "basic_shape", id = ActorData.new_id(), values = new Settings
                {
                    [new StringName("position")] = new Vector3(1, 2, 3),
                    [new StringName("material")] = ActorObjectReference.from_object(original)
                }
            };
            actor.animation_tracks.Add(new ActorAnimationTrack { path = new[] { "position" } });
            using var scene = new ActorSceneData();
            scene.actors.Add(actor);
            string sceneId = store.save(scene, "Reusable scene");
            using var loadedScene = ResourceLoader.Load<ActorSceneData>(store.entry_path(sceneId), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(sceneId.Length > 0 && loadedScene.actors[0].animation_tracks.Count == 1, "Scene snapshots preserve actor animation resources");
            using var document = new KiwiImageDocument();
            document.layers.Add(new KiwiImageLayer { label = "Editable" });
            Check(store.save(document, "Editable image").Length > 0, "Image snapshots keep their layers");

            var before = store.data.Duplicate(true);
            Write(store.root.PathJoin("index.json"), "interrupted metadata");
            using (var recovered = KiwiClipboardStore.open_store(store.root))
            {
                Check(Entries(recovered).Count > 0 && recovered.error.Contains("Recovered", StringComparison.Ordinal),
                    "Damaged metadata restores a validated backup");
                recovered.close();
            }
            Write("user://clipboard_restart_path.txt", store.root);
            Check(store.save("user://missing_clipboard_media.png", "Broken").Length == 0, "Missing media reports an error");
            string future = store.root.PathJoin("newer-version");
            DirAccess.MakeDirRecursiveAbsolute(future);
            before["version"] = 999;
            string json = Json.Stringify(before);
            string index = future.PathJoin("index.json");
            string serialized = Json.Stringify(new Settings { ["payload"] = json, ["checksum"] = json.Sha256Text() });
            Write(index, serialized);
            using var protectedStore = KiwiClipboardStore.open_store(future);
            try
            {
                Check(protectedStore.read_only && protectedStore.save(original, "No overwrite").Length == 0 &&
                    FileAccess.GetFileAsString(index) == serialized, "A future metadata version remains read-only");
            }
            finally
            {
                protectedStore.close();
            }
        }
        finally
        {
            store.close();
        }
    }
}
