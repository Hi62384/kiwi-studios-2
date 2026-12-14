using Godot;
using System;
using System.Linq;
using System.Threading;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void RecordSavedReconstruction(MotionTrackingDocument project, string id, string assetPath,
        string title, string kind, double time, long signature, int units,
        Godot.Collections.Array<Settings>? sources = null)
    {
        if (document != project || !IsInsideTree()) return;
        var before = project.Snapshot();
        project.RecordReconstructionAsset(id, assetPath, title, kind, time, signature, units, sources);
        Commit(before, true);
    }

    private void OpenReconstructionAssets()
    {
        if (_work != null) return;
        var project = document;
        var dialog = new ConfirmationDialog { Title = "Reconstruction assets", OkButtonText = "Close" };
        AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(600, 380) };
        dialog.AddChild(panel);
        panel.AddChild(new Label { Text = "Saved reconstruction results are independent files. Source changes do not delete them.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var items = new ItemList { CustomMinimumSize = new Vector2(0, 210), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        panel.AddChild(items);
        var detail = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 75) };
        panel.AddChild(detail);
        var buttons = new HBoxContainer();
        panel.AddChild(buttons);
        var inspect = new Button { Text = "Preview mesh", Disabled = true };
        var relink = new Button { Text = "Relink asset…", Disabled = true };
        var remove = new Button { Text = "Remove reference", Disabled = true,
            TooltipText = "Remove this entry without deleting the saved file." };
        buttons.AddChild(inspect); buttons.AddChild(relink); buttons.AddChild(remove);

        int Selected()
        {
            var selected = items.GetSelectedItems();
            return selected.Length == 1 && selected[0] < project.reconstruction_assets.Count ? selected[0] : -1;
        }
        bool Exists(string value) => value.Length > 0 && Godot.FileAccess.FileExists(value);
        string Units(int units) => units switch { 1 => "meters", 2 => "relative scale", 3 => "approximate learned depth", _ => "unspecified" };
        void Select()
        {
            int i = Selected();
            inspect.Disabled = relink.Disabled = remove.Disabled = i < 0;
            if (i < 0) { detail.Text = "Select an asset to inspect its saved path, source frame and calibration status."; return; }
            var row = project.reconstruction_assets[i];
            string assetPath = row.GetValueOrDefault("path", "").AsString();
            string kind = row.GetValueOrDefault("kind", "").AsString();
            bool exists = Exists(assetPath);
            inspect.Text = kind == "depth" ? "Edit depth" : "Preview mesh";
            inspect.Disabled = !exists || kind == "depth" && !KiwiFootageDepthMap.IsResourcePath(assetPath);
            long signature = row.GetValueOrDefault("source_signature", 0L).AsInt64();
            string status = signature == 0 ? "Source identity unverified" : signature == ReconstructionSource(project)
                ? "Source settings match" : "Source or calibration has changed; saved result retained";
            detail.Text = $"{assetPath}\n{row.GetValueOrDefault("time", 0.0).AsDouble():F3}s · {Units(row.GetValueOrDefault("depth_units", 0).AsInt32())} · {(exists ? status : "File missing — relink or keep the reference")}";
        }
        void Populate()
        {
            items.Clear();
            foreach (var row in project.reconstruction_assets)
            {
                string assetPath = row.GetValueOrDefault("path", "").AsString();
                items.AddItem(row.GetValueOrDefault("title", "Reconstruction").AsString() + " · " +
                    row.GetValueOrDefault("kind", "").AsString().Replace('_', ' ') + (Exists(assetPath) ? "" : " · missing"));
            }
            Select();
        }
        items.ItemSelected += _ => Select();
        inspect.Pressed += async () =>
        {
            int i = Selected();
            if (project != document || i < 0) return;
            var row = project.reconstruction_assets[i];
            string assetPath = row.GetValueOrDefault("path", "").AsString();
            if (!Exists(assetPath)) { Select(); return; }
            if (row.GetValueOrDefault("kind", "").AsString() == "depth")
            {
                if (KiwiFootageDepthMap.LoadAsset(assetPath) is not { } depth)
                { detail.Text = "The saved depth map is not readable."; return; }
                dialog.QueueFree();
                OpenDepthEditor(assetPath, depth);
                return;
            }
            using var mesh = ResourceLoader.Load<ArrayMesh>(assetPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            if (mesh == null || mesh.GetSurfaceCount() == 0) { detail.Text = "The saved asset is not a readable reconstruction mesh."; return; }
            bool points = mesh.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Points;
            await ShowGeometryPreview(new MeshInstance3D { Mesh = mesh }, mesh.GetAabb(), points, CancellationToken.None,
                points ? null : tabs => tabs.open_model(assetPath), saving: false);
        };
        relink.Pressed += () =>
        {
            int index = Selected();
            if (index < 0) return;
            string id = project.reconstruction_assets[index].GetValueOrDefault("id", "").AsString();
            var picker = new FileDialog { Title = "Relink saved reconstruction", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile, Filters = new[] { "*.res, *.tres, *.exr ; Reconstruction assets" } };
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += replacement =>
            {
                picker.QueueFree();
                if (document != project || !GodotObject.IsInstanceValid(dialog)) return;
                var row = project.reconstruction_assets.FirstOrDefault(r => r.GetValueOrDefault("id", "").AsString() == id);
                if (row == null || !Exists(replacement)) return;
                bool depth = row.GetValueOrDefault("kind", "").AsString() == "depth";
                bool compatible = false;
                if (depth && replacement.GetExtension().Equals("exr", StringComparison.OrdinalIgnoreCase))
                {
                    using var image = Image.LoadFromFile(replacement);
                    compatible = image != null && !image.IsEmpty();
                }
                else if (replacement.GetExtension().Equals("res", StringComparison.OrdinalIgnoreCase) ||
                    replacement.GetExtension().Equals("tres", StringComparison.OrdinalIgnoreCase))
                {
                    using var resource = ResourceLoader.Load(replacement, cacheMode: ResourceLoader.CacheMode.Ignore);
                    compatible = depth ? resource is KiwiFootageDepthMap : resource is ArrayMesh;
                    if (compatible && resource!.HasMeta("reconstruction_asset_id"))
                        compatible = resource.GetMeta("reconstruction_asset_id").AsString() == id;
                }
                if (!compatible) { detail.Text = "This file does not match the saved reconstruction type or identity."; return; }
                var before = project.Snapshot();
                row["path"] = replacement;
                Commit(before, true);
                Populate();
            };
            picker.PopupCentered(new Vector2I(650, 440));
        };
        remove.Pressed += () =>
        {
            int i = Selected();
            if (document != project || i < 0) return;
            var before = project.Snapshot();
            project.reconstruction_assets.RemoveAt(i);
            Commit(before, true);
            Populate();
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        Populate();
        dialog.PopupCentered();
    }
}
