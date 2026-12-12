using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentScatterOperations : RefCounted
{
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static long Hash(Variant value)=>unchecked((uint)GD.Hash(value));
    private static bool ScriptType(Resource value,string path){var script=value.GetScript().As<Script>();while(script!=null){if(script.ResourcePath==path||script.ResourcePath==LegacyResourceLoader.NativeScriptPath(path))return true;script=script.GetBaseScript();}return false;}
    public long signature(Resource owner)
    {using var values=new GArray();foreach(string key in new[]{"terrain_id","palette","region","density","minimum_distance","seed","scale_range","yaw_range","align_normal","height_range","slope_range","budget","paint_regions","erase_regions","exclude_polygons","include_polygons","exclusion_margin","patch_scale","patch_strength","use_anchors","anchor_points","anchor_ids","anchor_height_mode","collisions","biome_ids","minimum_biome_weight","cluster_count","cluster_radius","temperature_range","humidity_range","shore_range","water_depth_range","overrides","surface_domain"})values.Add(owner.Get(key));
        if (owner is KiwiEnvironmentScatter { ecology_layer.Length: > 0 } scatter)
        {
            values.Add(scatter.ecology_layer);
            values.Add(scatter.ecology_mode);
            values.Add(scatter.ecology_radius);
            if (scatter.UsesCanopy) values.Add(scatter.canopy_height);
            values.Add(scatter.ecology_strength);
        }
        if (owner is KiwiEnvironmentScatter additional && additional.ecology_relations.Count>0)
            values.Add(additional.ecology_relations);
        if (owner is KiwiEnvironmentScatter { ground_filter: > 0 } ground)
        {
            values.Add(ground.ground_filter);
            values.Add(ground.ground_coverage);
        }
        if (owner is KiwiEnvironmentScatter habitat && habitat.sunlight_range != new Vector2(0, 1))
            values.Add(habitat.sunlight_range);
        if (owner is KiwiEnvironmentScatter { terrain_erosion_filter: > 0 } erosion)
        { values.Add(erosion.terrain_erosion_filter); values.Add(erosion.terrain_erosion_range); values.Add(erosion.terrain_erosion_falloff); }
        if(owner is KiwiEnvironmentScatter brush&&(brush.density_base_weight!=1||brush.density_strokes.Count>0))
        { values.Add(brush.density_base_weight); values.Add(brush.density_strokes); }
        if(owner is KiwiEnvironmentScatter placement)
        {
            if(placement.GridActive){values.Add("grid");values.Add(placement.grid_spacing);values.Add(placement.grid_jitter);}
            if(placement.MeshSurface)values.Add(placement.mesh_surface_faces);
        }
        return Hash(values);}
    public long render_signature(Resource owner)=>Hash(new GArray {owner.Get("render_cluster_size"),owner.Get("render_distance"),owner.Get("lod_enabled"),owner.Get("lod_bias"),owner.Get("stream_instances")});
    public int unique_anchor_count(Resource owner)=>owner.Get("anchor_ids").AsStringArray().Distinct(StringComparer.Ordinal).Count();
    public string[] validate(Resource owner)
    {
        double D(string key)=>owner.Get(key).AsDouble();var errors=new List<string>();int heightMode=owner.Get("anchor_height_mode").AsInt32();if(heightMode is <0 or >2)errors.Add("Choose terrain, offset or authored anchor height.");
        var region = owner.Get("region").AsRect2();
        if (owner is KiwiEnvironmentScatter er && (er.terrain_erosion_filter is < 0 or > 3 || !er.terrain_erosion_range.IsFinite() || er.terrain_erosion_range.X < 0 || er.terrain_erosion_range.X > er.terrain_erosion_range.Y || !float.IsFinite(er.terrain_erosion_falloff) || er.terrain_erosion_falloff<0))
            errors.Add("Choose a valid terrain erosion filter and range.");
        if (!region.Position.IsFinite() || !region.Size.IsFinite() || !region.End.IsFinite() || region.Size.X == 0 || region.Size.Y == 0 ||
            !float.IsFinite(region.Size.X * region.Size.Y))
            errors.Add("Scatter region needs finite, nonzero dimensions.");
        if (!double.IsFinite(D("minimum_distance")) || D("minimum_distance") < 0 ||
            !double.IsFinite(D("cluster_radius")) || D("cluster_radius") < 0 ||
            !double.IsFinite(D("minimum_biome_weight")) || D("minimum_biome_weight") is < 0 or > 1)
            errors.Add("Scatter spacing, cluster radius, and biome threshold need valid finite values.");
        else if (region.Position.IsFinite() && region.End.IsFinite())
        {
            double grid = Math.Max(.001, D("minimum_distance")) / Math.Sqrt(2);
            double extent = Math.Max(Math.Max(Math.Abs((double)region.Position.X), Math.Abs((double)region.Position.Y)),
                Math.Max(Math.Abs((double)region.End.X), Math.Abs((double)region.End.Y)));
            if (extent / grid >= long.MaxValue - 4096.0)
                errors.Add("Scatter region is too far from the origin for the selected spacing.");
        }
        foreach (string key in new[] { "scale_range", "yaw_range", "height_range", "slope_range", "temperature_range", "humidity_range", "shore_range", "water_depth_range" })
            if (!owner.Get(key).AsVector2().IsFinite()) errors.Add("Scatter ranges must be finite.");
        if(!double.IsFinite(D("render_cluster_size"))||D("render_cluster_size")<0||D("render_cluster_size")>4096||!double.IsFinite(D("render_distance"))||D("render_distance")<0||!double.IsFinite(D("lod_bias"))||D("lod_bias")<.05||D("lod_bias")>16)errors.Add("Scatter rendering needs a valid cluster size, distance and detail bias.");
        if (owner is KiwiEnvironmentScatter ecology)
        {
            if(ecology.ecology_relations.Count>KiwiEnvironmentScatter.MaxExtraRelations)
                errors.Add("A scatter layer supports up to eight companion relationships.");
            if(ecology.ecology_layer.Length>0&&!ecology.PrimaryRelation.Valid)
                errors.Add("Choose a valid layer relationship, radius and strength.");
            foreach(var value in ecology.ecology_relations)
            {
                if(value.VariantType!=Variant.Type.Dictionary){errors.Add("Companion rules must be dictionaries.");continue;}
                using var entry=value.AsGodotDictionary();
                if(!ScatterRelation.From(entry).Valid)errors.Add("Choose valid companion relationship parameters.");
            }
            if(ecology.surface_domain!=0&&ecology.Relations().Any(rule=>rule.Canopy||rule.Roots))
                errors.Add("Canopy shade and root relationships use terrain surfaces.");
        }
        if (owner is KiwiEnvironmentScatter { ground_filter: not 0 } ground &&
            (ground.ground_filter is < 1 or > 2 || !float.IsFinite(ground.ground_coverage) || ground.ground_coverage is < 0 or > 1))
            errors.Add("Choose a valid ground coverage filter.");
        if (owner is KiwiEnvironmentScatter habitat && (!habitat.sunlight_range.IsFinite() ||
            habitat.sunlight_range.X < 0 || habitat.sunlight_range.Y > 1 || habitat.sunlight_range.X > habitat.sunlight_range.Y))
            errors.Add("Sunlight limits must be ordered between 0 and 1.");
        if(D("density")<0||!double.IsFinite(D("density")))errors.Add("Scatter density must be a finite positive value.");var palette=owner.Get("palette").AsGodotArray();if(palette.Count==0)errors.Add("Choose at least one scatter asset.");
        if(owner is KiwiEnvironmentScatter brush)
        {
            if(!float.IsFinite(brush.density_base_weight)||brush.density_base_weight<0||brush.density_base_weight>1)
                errors.Add("Density base weight must be between zero and one.");
            if(brush.density_strokes.Count>ScatterDensityField.MaxStrokes)errors.Add("Density brush stroke budget exceeded.");
            else foreach(var value in brush.density_strokes)
            {
                if(value.VariantType!=Variant.Type.Dictionary){errors.Add("Invalid density brush stroke.");break;}
                using var row=value.AsGodotDictionary();
                if(!ScatterDensityField.Stroke.Read(row).Valid(palette.Count)){errors.Add("Invalid density brush parameters.");break;}
            }
        }
        if(owner is KiwiEnvironmentScatter placement)
        {
            if(placement.surface_domain is < 0 or > 4 || placement.distribution_mode is < 0 or > 1)
                errors.Add("Choose a valid scatter surface and distribution.");
            if(!double.IsFinite(placement.grid_spacing)||placement.grid_spacing<.001||
                !float.IsFinite(placement.grid_jitter)||placement.grid_jitter is <0 or >1)
                errors.Add("Grid spacing must be finite and positive; jitter must be between zero and one.");
            else if(placement.GridActive&&!ScatterCandidateGrid.TryCreate(region.Abs(),placement.grid_spacing,placement.seed,out _))
                errors.Add("The grid contains too many cells or has invalid dimensions.");
            if(placement.MeshSurface)
            {
                if(placement.use_anchors)errors.Add("Mesh snapshot placement cannot also use path anchors.");
                if(!ScatterMeshSurface.Valid(placement.mesh_surface_faces))
                    errors.Add("Capture a nondegenerate mesh with no more than 100,000 triangles.");
            }
        }
        var anchors=owner.Get("anchor_points").AsGodotArray();var ids=owner.Get("anchor_ids").AsStringArray();if(anchors.Count>20000||(ids.Length>0&&ids.Length!=anchors.Count))errors.Add("Anchor placement needs matching IDs and no more than 20,000 points.");if(ids.Length>0&&unique_anchor_count(owner)!=ids.Length)errors.Add("Placement anchor IDs must be unique.");
        if(ids.Any(string.IsNullOrWhiteSpace))errors.Add("Placement anchor IDs cannot be empty.");
        foreach(var value in anchors)
        {
            var pose=value.AsTransform3D();
            if(!pose.IsFinite() || Math.Abs(pose.Basis.Determinant())<1e-8f)
            { errors.Add("Placement anchors need finite transforms with nonzero scale."); break; }
            if (double.IsFinite(D("minimum_distance")) && D("minimum_distance") >= 0)
            {
                double grid = Math.Max(.001, D("minimum_distance")) / Math.Sqrt(2);
                if (Math.Max(Math.Abs((double)pose.Origin.X), Math.Abs((double)pose.Origin.Z)) / grid >= long.MaxValue - 4096.0)
                { errors.Add("A placement anchor is too far from the origin for the selected spacing."); break; }
            }
        }
        var excluded=owner.Get("exclude_polygons").AsGodotArray();var included=owner.Get("include_polygons").AsGodotArray();if(excluded.Count+included.Count>16384)errors.Add("Scatter masks exceed the editable polygon budget.");
        if(!double.IsFinite(D("exclusion_margin"))||D("exclusion_margin")<0||!double.IsFinite(D("patch_scale"))||D("patch_scale")<0||!double.IsFinite(D("patch_strength"))||D("patch_strength")<0||D("patch_strength")>1)errors.Add("Scatter clearing and margin settings must be finite and within their ranges.");
        foreach(var value in excluded.Concat(included)){var polygon=value.AsVector2Array();if(polygon.Length<3||polygon.Length>1024)errors.Add("Scatter masks need 3 to 1024 vertices.");foreach(var point in polygon)if(!point.IsFinite())errors.Add("Scatter mask points must be finite.");}
        foreach(var value in palette)
        {
            var source=Get(value.AsGodotDictionary(),"source", "");bool path=source.VariantType is Variant.Type.String or Variant.Type.StringName&&source.AsString().Length>0;var resource=source.VariantType==Variant.Type.Object?source.AsGodotObject() as Resource:null;
            if(resource!=null&&ScriptType(resource,"res://Workspaces/EnvironmentWorkspace/environment_document.gd")||!(resource!=null&&ScriptType(resource,"res://Workspaces/ModelWorkspace/model_document.gd")||path))errors.Add("Scatter palette contains an empty or unsupported source.");
            using var paletteEntry=value.AsGodotDictionary();
            if(paletteEntry.TryGetValue("habitat",out var profile))
            {
                if(profile.VariantType!=Variant.Type.Dictionary)errors.Add("Species habitat settings must be a dictionary.");
                else
                {
                    using var data=profile.AsGodotDictionary();
                    if(!new ScatterSpeciesHabitat(data).Valid)errors.Add("Species habitat ranges, growth and placement values are invalid.");
                }
            }
            if(!ScatterVariantGroups.Valid(paletteEntry))errors.Add("Structural variant family, form or influence is invalid.");
            var weight = Get(paletteEntry, "weight", 1.0);
            if (weight.VariantType is not (Variant.Type.Int or Variant.Type.Float) ||
                !double.IsFinite(weight.AsDouble()) || weight.AsDouble() < 0)
                errors.Add("Scatter palette weights must be finite and nonnegative.");
        }
        using var overrides = owner.Get("overrides").AsGodotDictionary();
        int lockedCount = 0;
        foreach (var entry in overrides)
        {
            if (entry.Value.VariantType != Variant.Type.Dictionary)
            { errors.Add("Scatter instance overrides must be dictionaries."); break; }
            using var replacement = entry.Value.AsGodotDictionary();
            bool locked = Get(replacement,"locked",false).AsBool() && !Get(replacement,"deleted",false).AsBool();
            if (locked && (++lockedCount > 20000 || string.IsNullOrWhiteSpace(entry.Key.AsString()) || !replacement.ContainsKey("transform")))
            { errors.Add("Locked instances need unique identities, transforms, and no more than 20,000 live entries."); break; }
            if (!replacement.TryGetValue("transform", out var transform)) continue;
            if (transform.VariantType != Variant.Type.Transform3D || !transform.AsTransform3D().IsFinite() ||
                Math.Abs(transform.AsTransform3D().Basis.Determinant()) < 1e-8f)
            { errors.Add("Scatter instance overrides need finite transforms with nonzero scale."); break; }
        }
        return errors.ToArray();
    }
    public Settings mask_index(Resource owner)
    {
        var cells=new Settings();var large=new GArray();double margin=owner.Get("exclusion_margin").AsDouble();
        foreach(var value in owner.Get("exclude_polygons").AsGodotArray())
        {
            var polygon=value.AsVector2Array();if(polygon.Length<3)continue;var bounds=new Rect2(polygon[0],Vector2.Zero);foreach(var point in polygon)bounds=bounds.Expand(point);bounds=bounds.Grow((float)(margin+.001));
            var first=bounds.Position/16;var last=bounds.End/16;
            if(!first.IsFinite()||!last.IsFinite()||Math.Abs((double)first.X)>=int.MaxValue-1.0||Math.Abs((double)first.Y)>=int.MaxValue-1.0||
                Math.Abs((double)last.X)>=int.MaxValue-1.0||Math.Abs((double)last.Y)>=int.MaxValue-1.0)
            {large.Add(polygon);continue;}
            var low=(Vector2I)first.Floor();var high=(Vector2I)last.Floor();
            long width=(long)high.X-low.X+1,height=(long)high.Y-low.Y+1;
            if(width<=0||height<=0||width>256||height>256||width*height>256){large.Add(polygon);continue;}for(int y=low.Y;y<=high.Y;y++)for(int x=low.X;x<=high.X;x++){var cell=new Vector2I(x,y);if(!cells.TryGetValue(cell,out var list)){list=new GArray();cells[cell]=list;}list.AsGodotArray().Add(polygon);}
        }
        return new Settings {["cells"]=cells,["large"]=large};
    }
    public bool excluded(Resource owner,Vector2 point,Settings index)
    {
        if(!point.IsFinite())return true;
        var cells=index["cells"].AsGodotDictionary();var position=point/16;
        bool indexable=Math.Abs((double)position.X)<int.MaxValue-1.0&&Math.Abs((double)position.Y)<int.MaxValue-1.0;
        var candidates=indexable&&cells.TryGetValue((Vector2I)position.Floor(),out var local)?local.AsGodotArray():new GArray();double margin=owner.Get("exclusion_margin").AsDouble();
        foreach(var value in candidates.Concat(index["large"].AsGodotArray())){var polygon=value.AsVector2Array();if(Geometry2D.IsPointInPolygon(point,polygon))return true;for(int edge=0;edge<polygon.Length;edge++)if(point.DistanceTo(Geometry2D.GetClosestPointToSegment(point,polygon[edge],polygon[(edge+1)%polygon.Length]))<=margin)return true;}return false;
    }
}
