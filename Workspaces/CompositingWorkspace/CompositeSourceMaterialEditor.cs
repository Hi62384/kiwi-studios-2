using Godot;
using System;
using System.Globalization;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeSourceMaterialEditor
{
    internal static bool OpenKiwi(Window owner, ActorRegistry registry, string path, Action saved)
    {
        var dialog = new AcceptDialog { Title = path.GetFile(), OkButtonText = "Done" };
        owner.AddChild(dialog);
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(480, 405) };
        dialog.AddChild(layout);
        var model = new ActorTimeline();
        var bar = new HBoxContainer();
        layout.AddChild(bar);
        var undo = new Button { Text = "Undo" };
        var redo = new Button { Text = "Redo" };
        bar.AddChild(undo);
        bar.AddChild(redo);
        undo.Pressed += model.undo;
        redo.Pressed += model.redo;
        var inspector = new ActorInspector { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        layout.AddChild(inspector);
        inspector.setup(model, registry);
        inspector.inspect_file_resource(path);
        var timer = new Timer { OneShot = true, WaitTime = .25 };
        dialog.AddChild(timer);
        var stamp = CompositingEvaluator.TrackingFileStamp(path);
        void RefreshIfSaved()
        {
            var current = CompositingEvaluator.TrackingFileStamp(path);
            if (current == stamp) return;
            stamp = current;
            saved();
        }
        model.changed += () => timer.Start();
        timer.Timeout += RefreshIfSaved;
        dialog.TreeExiting += () =>
        {
            model.ReleaseHistory();
            model.Dispose();
            RefreshIfSaved();
        };
        if (!inspector._inspecting_file)
        {
            dialog.QueueFree();
            return false;
        }
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(570, 505));
        return true;
    }

    internal static bool Open(Window owner, ActorSceneTabs tabs, string path, Action saved)
    {
        var asset = ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
        if (asset is not (Material or KiwiTextureMaterial))
        {
            asset?.Dispose();
            return false;
        }
        string fingerprint = Godot.FileAccess.GetSha256(path);
        var dialog = new AcceptDialog { Title = path.GetFile(), OkButtonText = "Close" };
        owner.AddChild(dialog);
        dialog.TreeExiting += asset.Dispose;
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(485, 360) };
        dialog.AddChild(panel);
        var commands = new HBoxContainer();
        panel.AddChild(commands);
        var save = new Button { Text = "Save material" };
        commands.AddChild(save);
        var status = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        commands.AddChild(status);
        Func<Resource> current = () => asset;
        bool shaderParametersEdited = false;
        if (asset is KiwiTextureMaterial editable)
        {
            var browser = new TextureMaterialBrowser { value = editable, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            panel.AddChild(browser);
            current = () => browser.value ?? editable;
            browser.TreeExiting += () =>
            {
                if (!dialog.IsQueuedForDeletion()) dialog.QueueFree();
            };
        }
        else if (asset is Material material)
        {
            var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            var fields = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            panel.AddChild(scroll);
            scroll.AddChild(fields);
            if (material is ShaderMaterial { Shader: { } shader } shaded)
            {
                string source = shader.ResourcePath;
                if (source.GetExtension().ToLowerInvariant() == "gdshader")
                {
                    var open = new Button { Text = "Open shader" };
                    commands.AddChild(open);
                    open.Pressed += () =>
                    {
                        if (shaderParametersEdited)
                        {
                            status.Text = "Save the material before opening the shader.";
                            return;
                        }
                        if (tabs.open_shader(source)) owner.QueueFree();
                    };
                }
                foreach (var raw in shader.GetShaderUniformList())
                {
                    using var info = raw.AsGodotDictionary();
                    var type = (Variant.Type)info.GetValueOrDefault("type", 0).AsInt32();
                    var key = info.GetValueOrDefault("name", "").AsStringName();
                    if (key.IsEmpty) continue;
                    Variant Read()
                    {
                        var value = shaded.GetShaderParameter(key);
                        return value.VariantType == Variant.Type.Nil ? RenderingServer.ShaderGetParameterDefault(shader.GetRid(), key) : value;
                    }
                    AddField(dialog, fields, key.ToString(), type, info, Read, value =>
                    {
                        shaded.SetShaderParameter(key, value);
                        shaderParametersEdited = true;
                    });
                }
            }
            else
            {
                var properties = material.GetPropertyList();
                foreach (var entry in properties)
                {
                    using var info = entry;
                    var usage = (PropertyUsageFlags)info.GetValueOrDefault("usage", 0).AsInt32();
                    string key = info.GetValueOrDefault("name", "").AsString();
                    if ((usage & (PropertyUsageFlags.Storage | PropertyUsageFlags.Editor)) !=
                        (PropertyUsageFlags.Storage | PropertyUsageFlags.Editor) ||
                        key is "resource_name" or "resource_path" or "resource_local_to_scene" or "script" ||
                        material is BaseMaterial3D && !SurfaceFields.Contains(key)) continue;
                    var type = (Variant.Type)info.GetValueOrDefault("type", 0).AsInt32();
                    AddField(dialog, fields, key, type, info, () => material.Get(key), value => material.Set(key, value));
                }
            }
        }
        save.Pressed += () =>
        {
            if (!Godot.FileAccess.FileExists(path) || Godot.FileAccess.GetSha256(path) != fingerprint)
            {
                status.Text = "The file changed. Reopen it before saving.";
                return;
            }
            Error result = ResourceSaver.Save(current(), path);
            if (result != Error.Ok) { status.Text = "Could not save material · " + result; return; }
            fingerprint = Godot.FileAccess.GetSha256(path);
            shaderParametersEdited = false;
            status.Text = "Material saved";
            LocalProjectFilesystem.update_root_folder();
            saved();
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(620, asset is KiwiTextureMaterial ? 710 : 495));
        return true;
    }

    private static readonly string[] SurfaceFields =
    [
        "albedo_color", "albedo_texture", "metallic", "metallic_texture", "metallic_specular",
        "roughness", "roughness_texture", "emission_enabled", "emission", "emission_energy_multiplier",
        "emission_texture", "normal_enabled", "normal_scale", "normal_texture", "transparency", "cull_mode"
    ];

    private static void AddField(Window owner, Control fields, string key, Variant.Type type, Settings info,
        Func<Variant> read, Action<Variant> write)
    {
        if (type is not (Variant.Type.Bool or Variant.Type.Int or Variant.Type.Float or Variant.Type.Color or
            Variant.Type.Vector2 or Variant.Type.Vector3 or Variant.Type.Vector4 or Variant.Type.Object)) return;
        var hint = (PropertyHint)info.GetValueOrDefault("hint", 0).AsInt32();
        string hints = info.GetValueOrDefault("hint_string", "").AsString();
        if (type == Variant.Type.Object && !hints.Contains("Texture2D", StringComparison.Ordinal)) return;
        var row = new HBoxContainer();
        fields.AddChild(row);
        row.AddChild(new Label { Text = key.Capitalize(), TooltipText = key, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
        var value = read();
        if (type == Variant.Type.Bool)
        {
            var toggle = new CheckButton { ButtonPressed = value.AsBool() };
            row.AddChild(toggle);
            toggle.Toggled += next => write(next);
        }
        else if (type == Variant.Type.Color)
        {
            var picker = new ColorPickerButton { Color = value.VariantType == Variant.Type.Color ? value.AsColor() : Colors.White,
                CustomMinimumSize = new Vector2(92, 0) };
            row.AddChild(picker);
            picker.ColorChanged += next => write(next);
        }
        else if (type == Variant.Type.Int && hint == PropertyHint.Enum)
        {
            var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(115, 0) };
            row.AddChild(picker);
            int itemValue = 0;
            foreach (string token in hints.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = token.Split(':', 2);
                if (parts.Length > 1 && int.TryParse(parts[1], out int explicitValue)) itemValue = explicitValue;
                int index = picker.ItemCount;
                picker.AddItem(parts[0]);
                picker.SetItemMetadata(index, itemValue);
                if (itemValue == value.AsInt32()) picker.Select(index);
                itemValue++;
            }
            picker.ItemSelected += item => write(picker.GetItemMetadata((int)item));
        }
        else if (type is Variant.Type.Float or Variant.Type.Int)
        {
            var number = Number(row, Sample(value), type == Variant.Type.Int ? 1 : .01);
            var bounds = hints.Split(',');
            if (hint == PropertyHint.Range && bounds.Length >= 2 &&
                double.TryParse(bounds[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double min) &&
                double.TryParse(bounds[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double max) &&
                double.IsFinite(min) && double.IsFinite(max) && max >= min)
            {
                number.MinValue = min;
                number.MaxValue = max;
                if (bounds.Length > 2 && double.TryParse(bounds[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double step) && step > 0)
                    number.Step = step;
            }
            number.ValueChanged += next => write(type == Variant.Type.Int ? Variant.From((long)next) : Variant.From(next));
        }
        else if (type == Variant.Type.Object)
        {
            var pick = new Button { Text = value.VariantType == Variant.Type.Object && value.AsGodotObject() is Texture2D texture &&
                texture.ResourcePath.Length > 0 ? texture.ResourcePath.GetFile() : "Choose texture…" };
            row.AddChild(pick);
            var clear = new Button { Text = "Clear" };
            row.AddChild(clear);
            clear.Pressed += () => { write(default); pick.Text = "Choose texture…"; };
            pick.Pressed += () =>
            {
                var dialog = new FileDialog { Title = "Choose Texture", Access = FileDialog.AccessEnum.Filesystem,
                    FileMode = FileDialog.FileModeEnum.OpenFile, CurrentDir = ProjectAssetReference.Root() };
                dialog.AddFilter("*.png, *.jpg, *.jpeg, *.webp, *.tga, *.exr, *.hdr, *.tres, *.res", "Textures");
                owner.AddChild(dialog);
                dialog.Canceled += dialog.QueueFree;
                dialog.FileSelected += path =>
                {
                    dialog.QueueFree();
                    string resourcePath = ProjectSettings.LocalizePath(path);
                    var selected = ResourceLoader.Exists(resourcePath)
                        ? ResourceLoader.Load(resourcePath, "", ResourceLoader.CacheMode.Ignore) : null;
                    if (selected is Texture2D image)
                    {
                        write(image);
                        pick.Text = path.GetFile();
                        return;
                    }
                    selected?.Dispose();
                    if (path.GetExtension().ToLowerInvariant() is "tres" or "res") return;
                    using var bitmap = Image.LoadFromFile(path);
                    if (bitmap == null || bitmap.IsEmpty()) return;
                    write(ImageTexture.CreateFromImage(bitmap));
                    pick.Text = path.GetFile();
                };
                dialog.PopupCenteredRatio(.7f);
            };
        }
        else
        {
            int length = type == Variant.Type.Vector2 ? 2 : type == Variant.Type.Vector3 ? 3 : 4;
            var column = new VBoxContainer();
            row.AddChild(column);
            for (int i = 0; i < length; i++)
            {
                int component = i;
                var line = new HBoxContainer();
                column.AddChild(line);
                line.AddChild(new Label { Text = "XYZW"[i].ToString() });
                var number = Number(line, Component(value, type, i), .01);
                number.ValueChanged += next => write(WithComponent(read(), type, component, (float)next));
            }
        }
    }

    private static SpinBox Number(Node parent, double value, double step)
    {
        var spin = new SpinBox { MinValue = -1000000, MaxValue = 1000000, Value = value, Step = step, AllowGreater = true,
            AllowLesser = true, CustomMinimumSize = new Vector2(102, 0) };
        parent.AddChild(spin);
        return spin;
    }

    private static double Sample(Variant value) => value.VariantType is Variant.Type.Int or Variant.Type.Float ? value.AsDouble() : 0;
    private static float Component(Variant value, Variant.Type type, int index) => type switch
    {
        Variant.Type.Vector2 when value.VariantType == type => value.AsVector2()[index],
        Variant.Type.Vector3 when value.VariantType == type => value.AsVector3()[index],
        Variant.Type.Vector4 when value.VariantType == type => value.AsVector4()[index],
        _ => 0
    };
    private static Variant WithComponent(Variant value, Variant.Type type, int index, float next)
    {
        if (type == Variant.Type.Vector2)
        {
            var vector = value.VariantType == type ? value.AsVector2() : Vector2.Zero;
            vector[index] = next;
            return vector;
        }
        if (type == Variant.Type.Vector3)
        {
            var vector = value.VariantType == type ? value.AsVector3() : Vector3.Zero;
            vector[index] = next;
            return vector;
        }
        var result = value.VariantType == type ? value.AsVector4() : Vector4.Zero;
        result[index] = next;
        return result;
    }
}
