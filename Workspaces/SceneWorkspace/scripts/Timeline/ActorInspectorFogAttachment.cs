using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class ActorInspectorOperations
{
    private void AddFogBoneAttachment(Control owner, VBoxContainer parent, ActorData fog, ActorTimeline timeline)
        => AddFogBoneSelector(owner, parent, timeline, "FogExclusionBone", "Rig attachment",
            () => fog.get_value("fog_exclusion_actor", "").AsString(),
            () => fog.get_value("fog_exclusion_bone", "").AsString(),
            name => _batch.edit(Ui<RefCounted>(owner, "property_batch"), fog, "fog_exclusion_bone", name));

    private void AddFogSourceBoneAttachment(Control owner, VBoxContainer parent, ActorData fog, ActorTimeline timeline,
        Resource source, Resource definition)
    {
        string Target()
        {
            string authored = _data.object_get_value(source, "source_actor", "").AsString();
            using var links = fog.get_value("fog_motion_links", new Settings()).AsGodotDictionary();
            return links.GetValueOrDefault(authored, authored).AsString();
        }
        AddFogBoneSelector(owner, parent, timeline, "FogSourceBone", "Rig attachment", Target,
            () => _data.object_get_value(source, "source_bone", "").AsString(),
            name => _timeline.edit_object_property(timeline, fog, source, definition, "source_bone", name));
    }

    private static void AddFogBoneSelector(Control owner, VBoxContainer parent, ActorTimeline timeline, string name,
        string caption, Func<string> targetId, Func<string> currentBone, Action<string> chooseBone)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = caption });
        var picker = new OptionButton
        {
            Name = name, FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        row.AddChild(picker);
        var names = new List<string>();
        string source = "", missing = "";
        long signature = 0;

        void Update()
        {
            string id = targetId();
            var rig = id.Length > 0 ? timeline.actor_for_id(id) : null;
            row.Visible = rig?.type_id.ToString() == "skeleton_rig";
            if (!row.Visible || rig == null) return;
            using var bones = rig.get_value("rig_bones", new GArray()).AsGodotArray();
            string current = currentBone();
            long key = GD.Hash(bones);
            if (source != id || signature != key || current.Length > 0 && !names.Contains(current) ||
                missing.Length > 0 && missing != current)
            {
                source = id;
                signature = key;
                missing = "";
                names.Clear();
                names.Add("");
                picker.Clear();
                picker.AddItem("Actor origin");
                foreach (var value in bones)
                {
                    using var bone = value.AsGodotDictionary();
                    string name = bone.GetValueOrDefault("name", "").AsString();
                    if (name.Length == 0) continue;
                    names.Add(name);
                    picker.AddItem(name);
                }
                if (current.Length > 0 && !names.Contains(current))
                {
                    missing = current;
                    names.Add(current);
                    picker.AddItem("Missing bone · " + current);
                    picker.SetItemDisabled(picker.ItemCount - 1, true);
                }
            }
            picker.Select(Math.Max(0, names.IndexOf(current)));
        }

        picker.ItemSelected += index =>
        {
            if (index >= 0 && index < names.Count) chooseBone(names[(int)index]);
        };
        Update();
        owner.Get("_updaters").AsGodotArray().Add(Callable.From(Update));
    }
}
