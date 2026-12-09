using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ClipboardLibraryTest
{
    private async Task EnvironmentPortability()
    {
        using var store = KiwiClipboardStore.open_store("user://environment_clipboard_" + ActorData.new_id());
        string folder = store.root.PathJoin("originals");
        DirAccess.MakeDirRecursiveAbsolute(folder);
        using var model = new KiwiModelSession();
        model.add("Box", new Settings { ["size"] = Vector3.One });
        string meshPath = folder.PathJoin("Rock.tres");
        string imagePath = folder.PathJoin("Ground.png");
        if (ResourceSaver.Save(model.document, meshPath) != Error.Ok) throw new InvalidOperationException("Fixture model save failed.");
        using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        image.Fill(Colors.Chocolate);
        if (image.SavePng(imagePath) != Error.Ok) throw new InvalidOperationException("Fixture texture save failed.");
        using var session = new KiwiEnvironmentSession();
        var terrain = session.add_terrain()!;
        var document = session.environment()!;
        document.component_settings[terrain.id].AsGodotDictionary()["material"] = imagePath;
        session.place_asset(meshPath, new Vector3(1, 0, 2));
        string placed = session.primary()!.id;
        session.add_scatter(terrain.id, meshPath);
        string scatterId = session.primary()!.id;
        KiwiEnvironmentRuntime? runtime = null;
        try
        {
            string saved = store.save(document, "Reusable environment");
            Check(saved.Length > 0, "Clipboard captures a complete environment with model, texture and scatter dependencies");
            var component = session.selected_environment()!;
            Check(component.components.Count == 2 && component.terrain(terrain.id) != null,
                "Extracting a scatter component includes its terrain dependency");
            using var inserted = new KiwiEnvironmentSession();
            string error = inserted.insert_environment(component, new Vector3(3, 0, 0));
            var imported = inserted.environment()!;
            var scatter = imported.component_settings.Values.Select(value => value.AsGodotDictionary())
                .First(settings => settings.ContainsKey("scatter"))["scatter"].As<KiwiEnvironmentScatter>();
            Check(error.Length == 0 && scatter.terrain_id != terrain.id && imported.terrain(scatter.terrain_id) != null,
                "Inserting a reusable component remaps terrain links under a movable parent");
            inserted.undo();
            Check(inserted.document.components.Count == 0, "Component insertion undoes as one action");
            inserted.redo();
            Check(inserted.document.components.Count == 3, "Redo restores hierarchy and generators");

            var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(store.entry_path(saved), cacheMode: ResourceLoader.CacheMode.Ignore);
            DirAccess.RemoveAbsolute(meshPath);
            DirAccess.RemoveAbsolute(imagePath);
            KiwiEnvironmentAssets.clear_caches();
            Check(reopened != null && reopened.validate().Length == 0 && reopened.components.Count == 3,
                "Portable resources retain valid hierarchy after removing original files");
            var settings = reopened!.component_settings;
            string copied = settings[placed].AsGodotDictionary()["source"].AsString();
            var parts = KiwiEnvironmentAssets.load_parts(copied)["parts"].AsGodotArray();
            Check(copied != meshPath && parts.Count == 1 && parts[0].AsGodotDictionary()["mesh"].As<Mesh>().GetFaces().Length == 36,
                "Portable model reference resolves the actual copied geometry");
            var material = KiwiEnvironmentAssets.material(settings[terrain.id].AsGodotDictionary()["material"]) as StandardMaterial3D;
            Check(material?.AlbedoTexture != null, "Portable ground texture resolves after removing the original");
            var shared = settings[scatterId].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(shared.terrain_id == terrain.id && shared.palette[0].AsGodotDictionary()["source"].AsString() == copied,
                "Scatter retains the original terrain links and shares the copied resource");
            runtime = new KiwiEnvironmentRuntime();
            AddChild(runtime);
            runtime.configure(reopened);
            Check(runtime.errors.Length == 0 && runtime.instances > 0, "The shared runtime renders the copied portable environment");
            inserted._undo.Clear();
            inserted._redo.Clear();
        }
        finally
        {
            runtime?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            model._undo.Clear();
            model._redo.Clear();
            session._undo.Clear();
            session._redo.Clear();
            store.close();
        }
    }
}
