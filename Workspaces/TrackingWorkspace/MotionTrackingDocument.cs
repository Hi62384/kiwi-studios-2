using Godot;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class MotionTrackingDocument : Resource
{
    [Export] public string title { get; set; } = "Untitled Tracking";
    [Export] public string reconstruction_id { get; set; } = System.Guid.NewGuid().ToString("N");
    [Export] public int reconstruction_schema { get; set; } = 1;
    // Lightweight references only; dense maps/meshes stay in independent files.
    [Export] public Godot.Collections.Array<Settings> reconstruction_assets { get; set; } = new();
    [Export] public string footage { get; set; } = "";
    [Export] public string source_scene_id { get; set; } = "";
    [Export] public string linked_actor_id { get; set; } = "";
    [Export] public Godot.Collections.Array<Settings> tracks { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> planar_samples { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> planar_original_samples { get; set; } = new();
    [Export] public Settings planar_smoothing_settings { get; set; } = new();
    [Export] public Rect2 feature_region { get; set; }
    [Export] public Godot.Collections.Array<Rect2> camera_exclusion_regions { get; set; } = new();
    [Export] public double[] shot_cuts { get; set; } = System.Array.Empty<double>();
    [Export] public Rect2 planar_reference { get; set; }
    [Export] public Rect2 object_region { get; set; }
    [Export] public double object_reference_time { get; set; }
    [Export] public int object_model { get; set; } = (int)FootageObjectMotion.Model.Similarity;
    [Export] public Godot.Collections.Array<Settings> object_samples { get; set; } = new();
    [Export] public Godot.Collections.Array<MotionObjectTrack> object_tracks { get; set; } = new();
    [Export] public string selected_object_id { get; set; } = "";
    [Export] public Godot.Collections.Array<Settings> camera_samples { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> camera_original_samples { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> camera_original_points { get; set; } = new();
    [Export] public Settings camera_smoothing_settings { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> reconstructed_points { get; set; } = new();
    [Export] public double camera_fov { get; set; } = 50;
    [Export] public double camera_aspect { get; set; } = 16.0 / 9;
    [Export] public Vector2 camera_principal { get; set; } = Vector2.One / 2;
    [Export] public Vector2 camera_radial { get; set; }
    [Export] public Vector2 camera_tangential { get; set; }
    [Export(PropertyHint.Enum, "Rectilinear,Fisheye")] public int camera_projection { get; set; }
    [Export] public bool metric_scale_known { get; set; }
    [Export] public Vector2 calibration_size { get; set; } = new(2, 1);
    [Export] public Transform3D calibration_plane { get; set; } = Transform3D.Identity;
    [Export] public Settings calibration_report { get; set; } = new();
    [Export] public Settings planar_proxy_draft { get; set; } = new();
    [Export] public double cursor { get; set; }
    [Export] public string selected_track { get; set; } = "";
    [Export] public long source_modified { get; set; }
    [Export] public long source_bytes { get; set; }
    [Export] public Vector2I source_frame_size { get; set; }
    [Export] public double source_frame_rate { get; set; }
    [Export] public double source_duration { get; set; }

    public MotionTrackingDocument Snapshot() => new()
    {
        ResourceName = ResourceName, ResourceLocalToScene = ResourceLocalToScene,
        title = title, footage = footage, source_scene_id = source_scene_id, linked_actor_id = linked_actor_id,
        reconstruction_id = reconstruction_id, reconstruction_schema = reconstruction_schema,
        reconstruction_assets = reconstruction_assets.Duplicate(true),
        tracks = tracks.Duplicate(true), planar_samples = planar_samples.Duplicate(true), planar_original_samples = planar_original_samples.Duplicate(true), planar_smoothing_settings = planar_smoothing_settings.Duplicate(true), shot_cuts = (double[])shot_cuts.Clone(),
        feature_region = feature_region, camera_exclusion_regions = new Godot.Collections.Array<Rect2>(camera_exclusion_regions),
        planar_reference = planar_reference, object_region = object_region, object_reference_time = object_reference_time,
        object_model = object_model, object_samples = object_samples.Duplicate(true),
        object_tracks = new Godot.Collections.Array<MotionObjectTrack>(object_tracks.Select(track => track.Snapshot())),
        selected_object_id = selected_object_id, camera_samples = camera_samples.Duplicate(true), camera_original_samples = camera_original_samples.Duplicate(true), camera_original_points = camera_original_points.Duplicate(true), camera_smoothing_settings = camera_smoothing_settings.Duplicate(true),
        reconstructed_points = reconstructed_points.Duplicate(true), camera_fov = camera_fov, camera_aspect = camera_aspect,
        camera_principal = camera_principal, camera_radial = camera_radial, camera_tangential = camera_tangential, camera_projection = camera_projection,
        calibration_size = calibration_size, metric_scale_known = metric_scale_known,
        calibration_plane = calibration_plane, calibration_report = calibration_report.Duplicate(true),
        planar_proxy_draft = planar_proxy_draft.Duplicate(true), cursor = cursor, selected_track = selected_track,
        source_modified = source_modified, source_bytes = source_bytes, source_frame_size = source_frame_size,
        source_frame_rate = source_frame_rate, source_duration = source_duration
    };

    internal string ReconstructionAssetId(string assetPath)
    {
        var existing = reconstruction_assets.FirstOrDefault(row => row.GetValueOrDefault("path", "").AsString() == assetPath);
        return existing?.GetValueOrDefault("id", "").AsString() is { Length: > 0 } id
            ? id : System.Guid.NewGuid().ToString("N");
    }

    internal void RecordReconstructionAsset(string id, string assetPath, string name, string kind,
        double time, long signature, int units, Godot.Collections.Array<Settings>? sources = null)
    {
        var entry = new Settings
        {
            ["id"] = id, ["path"] = assetPath, ["title"] = name, ["kind"] = kind,
            ["time"] = time, ["source_signature"] = signature, ["depth_units"] = units,
            ["footage"] = footage, ["fov"] = camera_fov, ["aspect"] = camera_aspect,
            ["principal"] = camera_principal, ["radial"] = camera_radial, ["tangential"] = camera_tangential,
            ["projection"] = camera_projection, ["sources"] = sources?.Duplicate(true) ?? new Godot.Collections.Array<Settings>()
        };
        var primary = sources?.FirstOrDefault(row => row.GetValueOrDefault("primary", false).AsBool() &&
            row.GetValueOrDefault("verified_depth", false).AsBool());
        if (primary != null)
        {
            // For aligned shots the active editor's footage and lens may be
            // unrelated to the verified representative source of this mesh.
            foreach (string field in new[] { "footage", "fov", "aspect", "principal", "radial", "tangential", "projection" })
                if (primary.TryGetValue(field, out var value)) entry[field] = value;
        }
        for (int i = 0; i < reconstruction_assets.Count; i++)
        {
            if (reconstruction_assets[i].GetValueOrDefault("id", "").AsString() != id) continue;
            reconstruction_assets[i] = entry;
            return;
        }
        reconstruction_assets.Add(entry);
    }

    internal void AssignEditedDepthIdentity(KiwiFootageDepthMap copy, KiwiFootageDepthMap parent, string id)
    {
        copy.SetMeta("reconstruction_asset_id", id);
        copy.SetMeta("reconstruction_document_id", reconstruction_id);
        copy.SetMeta("reconstruction_parent_asset_id",
            parent.HasMeta("reconstruction_asset_id") ? parent.GetMeta("reconstruction_asset_id").AsString() : "");
    }

    internal void RecordEditedDepthAsset(string id, string path, string parentPath, KiwiFootageDepthMap asset)
    {
        var parent = reconstruction_assets.FirstOrDefault(row =>
            row.GetValueOrDefault("path", "").AsString() == parentPath);
        long signature = parent?.GetValueOrDefault("source_signature", 0L).AsInt64() ?? 0;
        var sources = new Godot.Collections.Array<Settings>
        {
            new Settings { ["footage"] = asset.FootagePath, ["map"] = parentPath,
                ["original_depth"] = asset.OriginalDepthPath, ["time"] = asset.SourceTime,
                ["pose"] = asset.CameraPose, ["depth_units"] = asset.DepthUnits }
        };
        RecordReconstructionAsset(id, path, path.GetFile().GetBaseName(), "depth", asset.SourceTime,
            signature, asset.DepthUnits, sources);
        var entry = reconstruction_assets.First(row => row["id"].AsString() == id);
        // A corrected copy may have come from a different shot or an offline
        // asset; retain its measured lens instead of the active editor's lens.
        entry["footage"] = asset.FootagePath;
        entry["fov"] = asset.VerticalFov;
        entry["aspect"] = asset.LensAspect;
        entry["principal"] = asset.Principal;
        entry["radial"] = asset.Radial;
        entry["tangential"] = asset.Tangential;
        entry["projection"] = asset.ProjectionModel;
    }

    internal MotionObjectTrack? ObjectTrack(string id = "")
    {
        if (object_tracks.Count == 0) return null;
        string selected = id.Length == 0 ? selected_object_id : id;
        return object_tracks.FirstOrDefault(track => track.id == selected) ??
            (id.Length == 0 ? object_tracks[0] : null);
    }

    internal MotionObjectTrack? AdoptLegacyObject()
    {
        var active = ObjectTrack();
        if (active != null || !object_region.HasArea()) return active;
        active = new MotionObjectTrack { title = "Object 1", region = object_region, reference_time = object_reference_time,
            model = object_model, samples = object_samples };
        object_tracks.Add(active);
        selected_object_id = active.id;
        object_region = default;
        object_reference_time = 0;
        object_samples = new();
        return active;
    }
}
