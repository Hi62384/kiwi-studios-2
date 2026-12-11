using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentSession : KiwiModelSession
{
    private readonly EnvironmentSessionOperations _environment = new();

    public Settings _terrain_stroke { get; set; } = new();
    public Settings _scatter_stroke { get; set; } = new();

    public KiwiEnvironmentSession() => document = new KiwiEnvironmentDocument();

    public KiwiEnvironmentDocument? environment() => _environment.environment(this) as KiwiEnvironmentDocument;
    public override void commit(string label) => _environment.commit(this, label);
    public override long _signature(KiwiModelDocument data) => _environment.signature(data);
    public KiwiModelComponent? add_terrain() => _environment.add_terrain(this) as KiwiModelComponent;
    public KiwiModelComponent? add_group(string name) => _environment.add_group(this, name) as KiwiModelComponent;
    public KiwiModelComponent? add_group() => add_group("Group");
    public KiwiEnvironmentDocument? selected_environment() => _environment.selected_environment(this) as KiwiEnvironmentDocument;
    public string insert_environment(KiwiEnvironmentDocument source, Vector3 origin) => _environment.insert_environment(this, source, origin);
    public string insert_environment(KiwiEnvironmentDocument source) => insert_environment(source, Vector3.Zero);
    public string place_asset(string path, Vector3 point, Vector3 normal, bool align) => _environment.place_asset(this, path, point, normal, align);
    public string place_asset(string path, Vector3 point) => place_asset(path, point, Vector3.Up, false);
    public string place_asset(string path, Vector3 point, Vector3 normal) => place_asset(path, point, normal, false);
    public string add_scatter(string terrain_id, string asset) => _environment.add_scatter(this, terrain_id, asset);
    public string promote_scatter(string layer_id, string identity, Settings placement) => _environment.promote_scatter(this, layer_id, identity, placement);
    public string finish_scatter_promotion(string group_id, bool restore) => _environment.finish_scatter_promotion(this, group_id, restore);
    public override void duplicate_selected(bool preview)
    {
        if(_gesture.Count>0){last_edit_error="Finish the current edit before duplicating.";return;}
        _environment.duplicate_selected(this, preview);
        if(preview&&_gesture.Count>0)_gesture["duplicate_preview"]=true;
    }
    public bool begin_scatter(string id) => _environment.begin_scatter(this, id);
    public void paint_scatter(Vector2 point, double radius, bool erase) => _environment.paint_scatter(this, point, radius, erase);
    public bool paint_scatter_density(Vector2 point,double radius,double strength,double falloff,int mode,int palette,double target,bool square) => _environment.paint_scatter_density(this,point,radius,strength,falloff,mode,palette,target,square);
    public void _apply_scatter_regions(string id, Godot.Collections.Array<Vector3> paint, Godot.Collections.Array<Vector3> erase) => _environment.apply_scatter_regions(this, id, (GArray)paint, (GArray)erase);
    public void finish_scatter(bool cancelled) => _environment.finish_scatter(this, cancelled);
    public void finish_scatter() => finish_scatter(false);
    public bool begin_terrain(string id, bool material) => _environment.begin_terrain(this, id, material);
    public bool begin_terrain(string id) => begin_terrain(id, false);
    public void sculpt(Vector2 center, double radius, double amount, double falloff, int operation, double flatten, Settings options) => _environment.sculpt(this, center, radius, amount, falloff, operation, flatten, options);
    public void sculpt(Vector2 center, double radius, double amount, double falloff, int operation) => sculpt(center, radius, amount, falloff, operation, 0, new Settings());
    public void sculpt(Vector2 center, double radius, double amount, double falloff, int operation, double flatten) => sculpt(center, radius, amount, falloff, operation, flatten, new Settings());
    public void patch_editable(string id, Settings samples) => _environment.patch_editable(this, id, samples);
    public void apply_terrain(string id, Settings samples, bool material) => _environment.apply_terrain(this, id, samples, material);
    public void apply_terrain(string id, Settings samples) => apply_terrain(id, samples, false);
    public void finish_terrain(bool cancelled) => _environment.finish_terrain(this, cancelled);
    public void finish_terrain() => finish_terrain(false);
    public void regenerate_terrain(string id, Settings settings, bool reset_edits) => _environment.regenerate_terrain(this, id, settings, reset_edits);
    public void regenerate_terrain(string id, Settings settings) => regenerate_terrain(id, settings, false);
    public override string delete_selected() => _environment.delete_selected(this);
}
