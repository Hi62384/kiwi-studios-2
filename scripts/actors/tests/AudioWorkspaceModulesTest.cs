using Godot;
using System;
using System.Linq;

public partial class AudioWorkspaceModulesTest : Node
{
    public override void _Ready()
    {
        const string folder = "res://Workspaces/AudioWorkspace";
        int failures = 0;
        int inspected = 0;
        foreach (string file in DirAccess.GetFilesAt(folder).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)))
        {
            string className = file.GetBaseName();
            Type? type = typeof(KiwiAudioWorkspace).Assembly.GetType(className);
            if (type == null || type.IsAbstract || !typeof(GodotObject).IsAssignableFrom(type))
                continue;
            inspected++;
            if (GD.Load<CSharpScript>(folder.PathJoin(file))?.CanInstantiate() == true)
                continue;
            failures++;
            GD.Print("FAIL ", file);
        }
        if (inspected == 0)
        {
            failures++;
            GD.Print("FAIL No native audio modules were inspected");
        }
        GD.Print($"ALL_MODULES count={inspected} failures={failures}");
        GetTree().Quit(failures);
    }
}
