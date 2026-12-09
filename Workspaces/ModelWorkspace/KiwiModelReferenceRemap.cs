using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelReferenceRemap : RefCounted
{
    public static void component(KiwiModelComponent item, Settings mapping)
    {
        using var operations = new ModelReferenceRemap();
        operations.component(item, mapping);
    }

    public static void _structure(Settings settings, Settings mapping)
    {
        using var operations = new ModelReferenceRemap();
        operations._structure(settings, mapping);
    }

    public static void terrain(Resource source, Settings mapping)
    {
        using var operations = new ModelReferenceRemap();
        operations.terrain(source, mapping);
    }

}
