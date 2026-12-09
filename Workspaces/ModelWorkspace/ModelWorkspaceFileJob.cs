using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ModelWorkspaceFileJob : Node
{
    [Signal] public delegate void completedEventHandler(long result);
    private Control? _workspace;
    private RefCounted? _session;
    private string _materialComponentId = "";
    private int _materialSlot = -1;
    private bool _running;
    private readonly ModelDocumentOperations _documents = new();
    private bool Live() => GodotObject.IsInstanceValid(this) && IsInsideTree() && !IsQueuedForDeletion() && GodotObject.IsInstanceValid(_workspace) && _workspace!.IsInsideTree() && !_workspace.IsQueuedForDeletion();
    private bool Current() => Live() && _workspace!.Get("session").As<RefCounted>() == _session;
    private void Status(string text) { if (Live()) _workspace!.Get("status").As<Label>().Text = text; }
    public void start(Control workspace, string mode, string destination)
    { if (_running) return; _workspace = workspace; _session = workspace.Get("session").As<RefCounted>(); if (mode == "material") _materialComponentId = _session.Call("primary").As<Resource>()?.Get("id").AsString() ?? ""; _running = true; _ = Run(mode, destination, GetTree()); }
    public void start_material(Control workspace, string componentId, int slot)
    { if (_running) return; _workspace = workspace; _session = workspace.Get("session").As<RefCounted>(); _materialComponentId = componentId; _materialSlot = slot; _running = true; _ = Run("save_material", "", GetTree()); }
    private void Finish(Error error)
    { if (!_running) return; _running = false; EmitSignal(SignalName.completed, (long)error); if (Live()) QueueFree(); _session = null; }
    public override void _ExitTree() { if (_running) { _running = false; EmitSignal(SignalName.completed, (long)Error.Busy); } _workspace = null; _session = null; }
    private async Task<Variant> AwaitLegacy(string kind, GArray arguments)
    {
        if (!Live()) return default; var bridge = new ModelWorkspaceRequest(); AddChild(bridge); bridge.Call("run", kind, _workspace!, arguments); var returned = await ToSignal(bridge, "completed"); return returned.Length > 0 ? returned[0] : default;
    }
    private async Task Run(string mode, string destination, SceneTree tree)
    {
        Error error = Error.Busy;
        try
        {
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame); if (!Current()) return;
            if (mode == "open" || mode == "material") { error = await PickFile(mode); return; }
            if (mode == "save_material") { error = await SaveMaterial(); return; }
            if (mode == "clipboard") { error = await SaveClipboard(); return; }
            if (mode == "save_to") error = await SaveTo(destination, tree);
            else
            {
                string path = _workspace!.Get("path").AsString();
                if (mode == "save_as" || path.Length == 0)
                {
                    // The save dialog can itself save a clipboard snapshot, before SaveTo runs.
                    Variant flushed = await AwaitLegacy("flush", new GArray());
                    if (!Current() || flushed.VariantType != Variant.Type.Bool || !flushed.AsBool()) return;
                    var canvas = _workspace!.Get("canvas").As<Control>();
                    canvas.Get("rig_tool").As<RefCounted>().Call("finish", false);
                    canvas.Call("finish_transform", false); canvas.Call("finish_extrusion", false);
                    var owned = _session!; string suggested = path.Length > 0 ? path.GetFile().GetBaseName() : "Model"; var picked = await AwaitLegacy("save_as", new GArray { suggested, Callable.From(() => owned.Get("document").As<Resource>().Call("snapshot")) }); if (!Current()) return;
                    var result = picked.VariantType == Variant.Type.Dictionary ? picked.AsGodotDictionary() : new Settings(); if (!result.TryGetValue("cancelled", out var cancelled) || cancelled.AsBool()) { error = Error.Ok; return; } path = result["path"].AsString();
                }
                error = await SaveTo(path, tree);
                if (mode == "scene" && error == Error.Ok && Current() && _workspace!.Get("path").AsString().Length > 0) _workspace.EmitSignal("use_in_scene", _workspace.Get("path"));
            }
        }
        catch (Exception failure) { if (Live()) { Status("File operation failed: " + failure.Message); GD.PushError(failure.ToString()); } error = Error.Failed; }
        finally { if (GodotObject.IsInstanceValid(this)) Finish(error); }
    }
    private async Task<Error> SaveMaterial()
    {
        var document = _session!.Get("document").As<Resource>();
        var component = document.Call("component", _materialComponentId).As<Resource>();
        var slots = component?.Get("surface_materials").AsGodotArray<Material>();
        if (slots == null || (uint)_materialSlot >= (uint)slots.Count || slots[_materialSlot] is not Material material)
        { Status("That material slot is no longer available."); return Error.InvalidData; }

        string suggested = material.ResourcePath.Length > 0
            ? material.ResourcePath.GetFile().GetBaseName()
            : component!.Get("title").AsString() + " Material " + (_materialSlot + 1);
        Variant picked = await AwaitLegacy("resource_save", new GArray
        {
            "Save shared material", suggested, "tres", false, new[] { "tres", "res" }, material
        });
        if (!Current()) return Error.Busy;
        if (picked.VariantType != Variant.Type.Dictionary) return Error.Skip;
        var result = picked.AsGodotDictionary();
        if (!result.TryGetValue("cancelled", out var cancelled) || cancelled.AsBool()) return Error.Ok;
        string path = result.TryGetValue("path", out var chosen) ? chosen.AsString() : "";
        if (path.Length == 0) return Error.InvalidParameter;
        if (material.Duplicate(false) is not Material savedMaterial)
        { Status("Could not make a reusable copy of this material."); return Error.Failed; }
        var saveError = ResourceSaver.Save(savedMaterial, path);
        if (saveError != Error.Ok) { Status("Material save failed (" + (int)saveError + ")."); return saveError; }
        savedMaterial.TakeOverPath(path);
        _session.Call("begin");
        document = _session.Get("document").As<Resource>();
        component = document.Call("component", _materialComponentId).As<Resource>();
        slots = component?.Get("surface_materials").AsGodotArray<Material>();
        ulong sourceId = material.GetInstanceId();
        if (component == null || slots == null || (uint)_materialSlot >= (uint)slots.Count ||
            slots[_materialSlot]?.GetInstanceId() != sourceId ||
            !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(document), component, true))
        {
            _session.Call("commit", "Save shared material asset");
            KiwiEnvironmentAssets.invalidate(path);
            LocalProjectFilesystem.update_root_folder();
            Status("Saved " + path.GetFile() + "; the original material slot changed, so it was not relinked.");
            return Error.Ok;
        }
        foreach (Variant value in document.Get("components").AsGodotArray())
        {
            var linked = value.As<Resource>().Get("surface_materials").AsGodotArray<Material>();
            for (int index = 0; index < linked.Count; index++)
                if (linked[index]?.GetInstanceId() == sourceId) linked[index] = savedMaterial;
        }
        _session.Call("commit", "Save shared material asset");
        KiwiEnvironmentAssets.invalidate(path);
        LocalProjectFilesystem.update_root_folder();
        Status("Saved shared material " + path.GetFile());
        return Error.Ok;
    }
    private async Task<Error> SaveClipboard()
    {
        Variant flushed = await AwaitLegacy("flush", new GArray());
        if (!Current() || flushed.VariantType != Variant.Type.Bool || !flushed.AsBool()) return Error.Busy;
        var workspace = _workspace!; var canvas = workspace.Get("canvas").As<Control>();
        canvas.Get("rig_tool").As<RefCounted>().Call("finish", false);
        canvas.Call("finish_transform", false); canvas.Call("finish_extrusion", false);
        var document = _session!.Get("document").As<Resource>();
        string[] errors = _documents.validate(document);
        if (errors.Length > 0) { Status("Clipboard save cancelled: " + errors[0]); return Error.InvalidData; }
        var service = workspace.GetTree().Root.GetNodeOrNull<Node>("SuperClipboard");
        if (service == null) { Status("Super Clipboard is unavailable."); return Error.Failed; }
        var snapshot = _documents.snapshot(document);
        string title = workspace.Get("title").As<Label>().Text;
        return service.Call("quick_save", snapshot, title, "default").AsString().Length > 0 ? Error.Ok : Error.Failed;
    }
    private async Task<Error> PickFile(string mode)
    {
        var property = new ActorProperty(); property.Set("options", mode == "open" ? new Settings { ["extensions"] = new[] { "tres", "res", "mesh", "glb", "gltf", "obj", "fbx" }, ["raw_extensions"] = new[] { "glb", "gltf", "obj", "fbx" }, ["native_resource_types"] = new[] { "KiwiModelDocument", "Mesh", "PackedScene" } } : new Settings { ["extensions"] = new[] { "tres", "res" }, ["native_resource_types"] = new[] { "Material" } });
        Variant selected = await AwaitLegacy("pick_file", new GArray { property, mode == "open" ? "Open editable model or import a mesh" : "Choose Material" }); if (!Current()) return Error.Busy; string path = selected.VariantType == Variant.Type.String ? selected.AsString() : ""; if (path.Length == 0 || path == "::empty-resource::") return Error.Ok;
        if (mode == "open") _workspace!.GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_model", path);
        else if (ResourceLoader.Load(path) is Material material)
        {
            if (!ApplyLoadedMaterial(_session!, _materialComponentId, material))
            { Status("The original mesh is no longer available or editable."); return Error.Busy; }
        }
        return Error.Ok;
    }
    internal static bool ApplyLoadedMaterial(RefCounted session, string componentId, Material material)
    {
        session.Call("begin");
        try
        {
            var document = session.Get("document").As<Resource>();
            var item = document.Call("component", componentId).As<Resource>();
            if (item == null || item.Get("mesh").As<Resource>() == null ||
                !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(document), item, true))
            { session.Call("commit", "Load material"); return false; }
            item.Get("surface_materials").AsGodotArray<Material>().Add(material);
            session.Call("commit", "Load material");
            return true;
        }
        catch { session.Call("cancel"); throw; }
    }
    private async Task<Error> SaveTo(string destination, SceneTree tree)
    {
        Variant flushed = await AwaitLegacy("flush", new GArray()); if (!Current() || flushed.VariantType != Variant.Type.Bool || !flushed.AsBool()) return Error.Busy; var workspace = _workspace!; var session = _session!; var canvas = workspace.Get("canvas").As<Control>(); canvas.Get("rig_tool").As<RefCounted>().Call("finish", false); canvas.Call("finish_transform", false); canvas.Call("finish_extrusion", false);
        var document = session.Get("document").As<Resource>(); document.Get("workspace_state").AsGodotDictionary().Merge(new Settings { ["view"] = canvas.Call("capture_state"), ["panels"] = workspace.Call("_capture_panels"), ["selected"] = session.Get("selected").AsGodotArray<string>().Duplicate(), ["mode"] = session.Get("mode"), ["elements"] = session.Get("elements").AsInt32Array(), ["rig"] = workspace.Call("_rig_state") }, true); string[] errors = _documents.validate(document); if (errors.Length > 0) { Status("Save cancelled: " + errors[0]); return Error.InvalidData; }
        canvas.Call("request_sync"); while (Current() && canvas.Get("_pending_sync").AsBool()) { canvas.Call("sync"); await ToSignal(tree, SceneTree.SignalName.ProcessFrame); } if (!Current()) return Error.Busy; long revision = session.Get("revision").AsInt64(); var saved = _documents.snapshot(session.Get("document").As<Resource>());
        if (DisplayServer.GetName() != "headless")
        {
            // A minimized/static editor may not schedule another post-draw signal.
            // Preview uploads already yielded a frame; explicitly render them now.
            RenderingServer.ForceSync(); RenderingServer.ForceDraw(false); if (!Live()) return Error.Busy;
            if (Current()) { using var bitmap = canvas.Get("viewport").As<SubViewport>().GetTexture().GetImage(); double factor = Math.Min(240.0 / bitmap.GetWidth(), 180.0 / bitmap.GetHeight()); bitmap.Resize(Math.Max(1, (int)Math.Round(bitmap.GetWidth() * factor, MidpointRounding.AwayFromZero)), Math.Max(1, (int)Math.Round(bitmap.GetHeight() * factor, MidpointRounding.AwayFromZero)), Image.Interpolation.Lanczos); saved.Set("preview", default(Variant)); saved.Set("preview_png", bitmap.SavePngToBuffer()); }
        }
        if (!Live()) return Error.Busy; Error error = ResourceSaver.Save(saved, destination);
        if (error == Error.Ok)
        {
            KiwiEnvironmentAssets.invalidate(destination);
            KiwiModelSourceLink.Operations.publish_saved(destination, saved);
            if (session.Get("revision").AsInt64() == revision) session.Set("dirty", false); if (Current()) { workspace.Set("path", destination); workspace.Set("source", destination); Status("Saved " + destination); } workspace.EmitSignal("model_saved", destination, session); LocalProjectFilesystem.update_root_folder();
        }
        else Status("Save failed (" + (int)error + ")."); if (Live()) workspace.Set("_refresh_pending", true); return error;
    }
}
