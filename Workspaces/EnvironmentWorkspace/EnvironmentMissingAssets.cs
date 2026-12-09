using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentWorkspaceOperations
{
    private readonly record struct MissingEnvironmentAsset(string Component, string Biome, bool Climate);

    private void ShowMissingEnvironmentAssets(Control owner)
    {
        var session = Session(owner);
        var document = Document(session);
        var sceneTree = owner.GetTree();
        var dialog = new AcceptDialog { Title = "Missing Environment Assets", OkButtonText = "Close" };
        owner.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(530, 245) };
        dialog.AddChild(panel);
        var list = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        panel.AddChild(list);
        var footer = new HBoxContainer();
        panel.AddChild(footer);
        var notice = new Label { Text = "Checking authored links…", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        footer.AddChild(notice);
        var inspect = new Button { Text = "Open Inspector", Disabled = true };
        footer.AddChild(inspect);
        var items = new List<MissingEnvironmentAsset>();
        bool Current() => GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion() &&
            owner.IsInsideTree() && Session(owner) == session && Document(session) == document;
        void Open()
        {
            if (!Current()) return;
            var selection = list.GetSelectedItems();
            if (selection.Length == 0) return;
            var item = items[selection[0]];
            if (item.Component.Length > 0 && _documents.component(document, item.Component) == null) return;
            using var selected = session.Get("selected").AsGodotArray();
            selected.Clear();
            if (item.Component.Length > 0) selected.Add(item.Component);
            owner.Set("_settings_mode", item.Component.Length == 0);
            owner.Set("_climate_mode", item.Climate);
            Field<ScrollContainer>(owner, "_right").Show();
            if (item.Biome.Length > 0)
            {
                using var expanded = State(owner, "_expanded_landforms");
                expanded[item.Biome] = true;
            }
            session.EmitSignal("changed");
            dialog.QueueFree();
        }
        inspect.Pressed += Open;
        list.ItemSelected += _ => inspect.Disabled = false;
        list.ItemActivated += _ => Open();
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(625, 365));
        Scan();

        async void Scan()
        {
            var seen = new Dictionary<string, bool>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            void Check(Variant value, string caption, string component = "", string biome = "", bool climate = false)
            {
                if (value.VariantType is not (Variant.Type.String or Variant.Type.StringName)) return;
                string path = value.AsString();
                if (!seen.TryGetValue(path, out bool missing)) seen[path] = missing = MissingAsset(path);
                if (!missing) return;
                items.Add(new MissingEnvironmentAsset(component, biome, climate));
                list.AddItem(caption + " · " + path.GetFile());
                list.SetItemTooltip(list.ItemCount - 1, path);
            }

            Check(document.Get("environment_source"), "World / sky");
            if (document.Get("climate").As<Resource>() is { } climate)
                Check(climate.Get("thunder_audio"), "Thunder audio", climate: true);
            using var components = document.Get("components").AsGodotArray();
            using var metadata = document.Get("component_settings").AsGodotDictionary();
            for (int index = 0; index < components.Count; index++)
            {
                if (index % 64 == 0)
                {
                    await owner.ToSignal(sceneTree, SceneTree.SignalName.ProcessFrame);
                    if (!Current()) return;
                }
                if (components[index].As<Resource>() is not { } component) continue;
                string id = component.Get("id").AsString(), title = component.Get("title").AsString();
                using var parameters = component.Get("parameters").AsGodotDictionary();
                if (Get(parameters, "module_linked", false).AsBool())
                    Check(Get(parameters, "architecture_module_source"), title + " / Linked model", id);
                if (!metadata.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
                using var options = raw.AsGodotDictionary();
                Check(Get(options, "source"), title + " / Model", id);
                Check(Get(options, "material"), title + " / Ground material", id);
                Check(Get(options, "paint_material"), title + " / Paint material", id);
                if (Get(options, "scatter").As<Resource>() is KiwiEnvironmentScatter scatter)
                    foreach (var member in scatter.palette)
                    {
                        if (member.VariantType != Variant.Type.Dictionary) continue;
                        using var entry = member.AsGodotDictionary();
                        Check(Get(entry, "source"), title + " / Scatter palette", id);
                    }
                if (Get(options, "terrain").As<Resource>() is not KiwiEnvironmentTerrain terrain) continue;
                Check(terrain.puddle_mask_path, title + " / Puddle mask", id);
                if (terrain.hydrology is KiwiTerrainHydrology water)
                    Check(water.material_asset, title + " / Water material", id);
                if (terrain.biomes is not KiwiTerrainBiomes biomes) continue;
                foreach (var rule in biomes.definitions)
                {
                    if (rule.VariantType != Variant.Type.Dictionary) continue;
                    using var definition = rule.AsGodotDictionary();
                    if (Get(definition, "materials").VariantType != Variant.Type.Array) continue;
                    using var materials = definition["materials"].AsGodotArray();
                    string biome = Get(definition, "id", "").AsString();
                    string caption = title + " / " + Get(definition, "name", "Biome").AsString();
                    foreach (var material in materials)
                    {
                        if (material.VariantType == Variant.Type.Dictionary)
                        {
                            using var binding = material.AsGodotDictionary();
                            Check(Get(binding, "source"), caption, id, biome);
                        }
                        else Check(material, caption, id, biome);
                    }
                }
            }
            notice.Text = items.Count == 0 ? "No missing authored asset links found." : $"{items.Count} missing links";
        }
    }
}
