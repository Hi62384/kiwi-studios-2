using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiRigTemplates : RefCounted
{
    public static KiwiModelComponent? create(string kind, Aabb bounds, int count)
    {
        using var operations = new RigTemplates();
        return operations.create(kind, bounds, count) as KiwiModelComponent;
    }
    public static KiwiModelComponent? create(string kind, Aabb bounds) => create(kind, bounds, 6);

    public static Settings categories() => new()
    {
        ["Humanoid"] = new GArray { "Humanoid","Simple humanoid","Humanoid with fingers and toes" },
        ["Animals"] = new GArray { "Quadruped","Bird","Fish","Snake","Insect","Spider" },
        ["Flexible"] = new GArray { "Tail","Tentacle","Flexible chain","Branch","Long neck" },
        ["Mechanical"] = new GArray { "Hinged arm","Rotating shaft","Slider","Robot arm","Rigid assembly" },
    };
}
