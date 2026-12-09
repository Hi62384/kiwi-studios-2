using Godot;
using Settings = Godot.Collections.Dictionary;

internal partial class ParticleRecipePreview : Control
{
    internal bool CanvasSpace { get; init; }
    private ParticleEmitterStack? _particles;
    private Settings? _values;
    private int _recipe = -2;
    private double _time;

    public override void _Ready()
    {
        var view = new SubViewport
        {
            Name = "PreviewViewport",
            Size = new Vector2I(384, 264),
            OwnWorld3D = true,
            World2D = new World2D(),
            TransparentBg = CanvasSpace,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        AddChild(view);
        var background = new ColorRect { Color = new Color("#101821"), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var image = new TextureRect
        {
            Texture = view.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(image);
        image.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var data = new ActorData { id = "effect_preview", type_id = CanvasSpace ? "particles_2d" : "particles_3d" };
        ActorRuntime runtime = CanvasSpace ? new ActorUIRuntime { actor = data } : new ActorRuntime { actor = data };
        view.AddChild(runtime);
        if (runtime is ActorUIRuntime ui)
        {
            ui.anchor.Position = new Vector2(192, 148);
            ui.anchor.Scale = Vector2.One * .65f;
            ui.particles_2d!.Emitting = false;
            ui.particles_2d.Visible = false;
        }
        else
        {
            view.FindWorld3D().Environment = new Environment
            {
                BackgroundMode = Environment.BGMode.Color, BackgroundColor = new Color("#101821")
            };
            var lens = new Camera3D { Current = true, Fov = 55 };
            view.AddChild(lens);
            lens.LookAtFromPosition(new Vector3(3, 2.2f, 5.6f), new Vector3(0, .55f, 0));
        }
        _particles = new ParticleEmitterStack(runtime);
        SetProcess(false);
    }

    internal void ShowRecipe(int recipe)
    {
        if (recipe == _recipe || _particles == null) return;
        _recipe = recipe;
        _values?.Dispose();
        _values = new Settings();
        if (recipe >= 0)
        {
            var emitters = ParticleEffectRecipes.Create(recipe, CanvasSpace);
            using var rows = new Settings();
            var order = new string[emitters.Length];
            for (int i = 0; i < order.Length; i++)
            {
                order[i] = $"preview_{recipe}_{i}";
                rows[order[i]] = emitters[i];
                emitters[i].Dispose();
            }
            using var stack = new Settings { ["order"] = order, ["rows"] = rows };
            _values[ParticleEmitterStack.Property] = stack;
        }
        Restart();
        SetProcess(recipe >= 0);
    }

    internal void Restart()
    {
        _time = 0;
        _particles?.Hide();
        if (_values != null && _particles != null)
        {
            _particles.Update(_values, 0);
            _particles.Seek(0, true);
        }
    }

    public override void _Process(double delta)
    {
        _time += delta;
        if (_time >= 4.5) Restart();
        else if (_values != null && _particles != null)
        {
            _particles.Update(_values, _time);
            _particles.Seek(_time, true);
        }
    }

    public override void _ExitTree() => _values?.Dispose();
}
