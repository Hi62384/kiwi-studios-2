using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiRigUI : RefCounted
{
    private readonly RigUiToolbar _toolbar = new();
    private readonly RigUiInspector _inspector = new();

    public KiwiModelWorkspace? workspace { get; private set; }
    public RigBindingWorker? _binder { get; private set; }
    public RefCounted? job => IsInstanceValid(_binder) ? _binder!.Get("job").As<RefCounted>() : null;
    public Variant worker => IsInstanceValid(_binder) ? _binder!.Get("worker") : default;
    public string method { get; set; } = "Automatic";
    public int chain_count { get; set; } = 6;
    public int test_axis { get; set; } = 2;

    internal void Initialize(KiwiModelWorkspace owner)
    {
        workspace = owner;
        _binder = new RigBindingWorker { Name = "RigBindingWorker" };
        owner.AddChild(_binder);
        _binder.configure(owner);
        _binder.Connect("updated", new Callable(this, nameof(refresh)));
    }

    public KiwiRigEditor? editor() => (workspace?.canvas.rig_tool as KiwiRigViewport)?.editor;
    public void refresh() => _toolbar.refresh(workspace!);
    public void set_mode(string value) => _toolbar.set_mode(workspace!, value);
    public void quick_rig() => _toolbar.quick_rig(workspace!, this);
    public void templates() => _toolbar.templates(workspace!, this);
    public void build_context(HBoxContainer parent) => _toolbar.build_context(workspace!, this, parent);
    public void build_properties(VBoxContainer parent) => _inspector.build_properties(workspace!, this, parent);
    public void weight_controls(VBoxContainer parent) => _inspector.weight_controls(workspace!, this, parent);
    public void more_menu() => _toolbar.more_menu(workspace!, this);

    public Variant bind_async(string style) => GodotAsyncResult.Start(Bind(style));

    private async Task<bool> Bind(string style)
    {
        var current = editor();
        if (current == null || !IsInstanceValid(_binder) || !_binder!.start_binding(current._native, style))
            return false;
        await ToSignal(_binder, RigBindingWorker.SignalName.finished);
        return true;
    }

    public void cancel_job()
    {
        if (IsInstanceValid(_binder))
            _binder!.cancel_job();
    }

    public Variant save_preset() => GodotAsyncResult.Start(SavePreset());

    private async Task<bool> SavePreset()
    {
        var current = editor();
        if (current?.rig() is not KiwiModelComponent rig || !ProjectFileThumbnailRequest.Current(workspace!))
            return false;
        // Capture once: a large reusable armature can contain substantial
        // per-bone metadata, and the picker already holds the resource used by
        // the eventual save.
        var preset = current.preset();
        var request = ActorProjectResourceSaveDialog.pick(workspace!, "Save reusable armature", rig.title,
            "tres", false, System.Array.Empty<string>(), Variant.From(preset));
        var picked = await GodotRequest.Resolve(workspace!, request);
        if (!ProjectFileThumbnailRequest.Current(workspace!) || editor() != current ||
            picked.VariantType != Variant.Type.Dictionary)
            return false;
        var selection = picked.AsGodotDictionary();
        if (!selection.GetValueOrDefault("cancelled", true).AsBool())
        {
            var error = ResourceSaver.Save(preset, selection["path"].AsString());
            current.message = error == Error.Ok ? "Rig preset saved." : $"Save failed ({(int)error}).";
            LocalProjectFilesystem.update_root_folder();
            refresh();
            return error == Error.Ok;
        }
        refresh();
        return false;
    }

    public Variant load_preset() => GodotAsyncResult.Start(LoadPreset());

    private async Task<bool> LoadPreset()
    {
        var current = editor();
        if (current == null || !ProjectFileThumbnailRequest.Current(workspace!))
            return false;
        var property = new ActorProperty
        {
            options = new Settings
            {
                ["extensions"] = new[] { "tres", "res" },
                ["native_resource_types"] = new[] { "KiwiRigPreset" },
            },
        };
        var request = ActorProjectFilePicker.pick(workspace!, property, "Load and fit a reusable armature", false);
        string path = (await GodotRequest.Resolve(workspace!, request)).AsString();
        if (!ProjectFileThumbnailRequest.Current(workspace!) || editor() != current ||
            string.IsNullOrEmpty(path) || path == ActorProjectFilePicker.EMPTY_RESOURCE)
            return false;
        var resource = ResourceLoader.Load(path);
        bool success = resource != null && current.load_preset(resource);
        if (!success)
            current.message = "Invalid rig preset.";
        refresh();
        return success;
    }
}
