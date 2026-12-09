using Godot;
using System.Threading.Tasks;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ModelWorkspaceRequest : Node
{
    [Signal] public delegate void completedEventHandler(Variant result);
    private bool _resolved;

    public async void run(string kind, Control workspace, GArray arguments)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!ProjectFileThumbnailRequest.Current(this) || !ProjectFileThumbnailRequest.Current(workspace))
        {
            Complete(default);
            return;
        }

        Variant result = kind switch
        {
            "world_flush" => await WorldEdit.Flush(arguments[0].As<KiwiModelSession>()),
            "world_edit" => await WorldEdit.Request(arguments[0].As<KiwiEnvironmentSession>(),
                arguments[1].AsString(), arguments[2].As<Resource>(), arguments[3].AsString()),
            "resource_save" => await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(workspace,
                arguments[0].AsString(), arguments[1].AsString(), arguments[2].AsString(), false,
                arguments[3].AsStringArray(), arguments[4])),
            "flatten_image" => await GodotRequest.Resolve(this, arguments[0].As<KiwiImageRenderer>().flattened()),
            "thumbnail" => Variant.From(await ProjectFileThumbnailRequest.Load(this, arguments[0].AsString())),
            "flush" => await NaturalEdit.Flush(workspace),
            "pick_file" => await GodotRequest.Resolve(this, ActorProjectFilePicker.pick(workspace,
                arguments[0].As<ActorProperty>(), arguments[1].AsString(),
                arguments.Count > 2 && arguments[2].AsBool())),
            "save_as" => await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(workspace,
                "Save editable 3D model", arguments[0].AsString(), "tres", false,
                new[] { "tres", "res" }, arguments[1])),
            _ => default,
        };
        Complete(result);
    }

    public async void world_edit_now(KiwiEnvironmentSession session, string id, Resource desired, string label) =>
        Complete(await WorldEdit.Request(session, id, desired, label));

    public async void world_flush_now(KiwiModelSession session) => Complete(await WorldEdit.Flush(session));

    public override void _ExitTree()
    {
        if (_resolved)
            return;
        _resolved = true;
        EmitSignal(SignalName.completed, default(Variant));
    }

    private void Complete(Variant result)
    {
        if (_resolved || !ProjectFileThumbnailRequest.Current(this))
            return;
        _resolved = true;
        EmitSignal(SignalName.completed, result);
        QueueFree();
    }
}
