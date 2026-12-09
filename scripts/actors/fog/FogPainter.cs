using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogPainter : Window
{
    private static readonly FogPainterOperations Operations = new();
    public ActorInspector? host { get; set; }
    public ActorData? actor { get; set; }
    public ActorObjectData? field { get; set; }
    public ActorObjectDefinition? definition { get; set; }
    public Control? view { get; set; }
    public int axis { get; set; } = 2;
    public double depth { get; set; } = .5;
    public double radius { get; set; } = 3.0;
    public double strength { get; set; } = .5;
    public double target_density { get; set; } = 1.0;
    public double spacing { get; set; } = .25;
    public double falloff { get; set; } = 1.0;
    public int paint_mode { get; set; } = 0;
    public bool symmetry_x { get; set; }
    public bool symmetry_y { get; set; }
    public bool symmetry_z { get; set; }
    public int grid_size { get; set; } = 32;
    public bool painting { get; set; } = false;
    public Settings before { get; set; } = new();
    public Vector2 last { get; set; } = Vector2.Inf;
    public Vector2 cursor { get; set; } = new Vector2(-100f, -100f);
    public Image? image { get; set; }
    public ImageTexture? texture { get; set; }
    internal ShaderMaterial? preview_material { get; set; }
    internal ulong next_preview_check { get; set; }

    public void setup(ActorInspector inspector, ActorData owner_actor, ActorObjectData target, ActorObjectDefinition object_definition) => Operations.setup(this, inspector, owner_actor, target, object_definition);

    public void refresh() => Operations.refresh(this);

    public Vector3I point(int x, int y) => Operations.point(this, x, y);

    public void _draw() => Operations.draw(this);

    public void _input_slice(InputEvent input) => Operations.input_slice(this, input);

    public override void _UnhandledKeyInput(InputEvent input) => Operations.unhandled_key_input(this, input);
    public override void _Process(double delta) => Operations.sync_preview(this);

    public void dab(Vector2 position) => Operations.dab(this, position);

    public void commit() => Operations.commit(this);

    public void _close() => Operations.close(this);
}
