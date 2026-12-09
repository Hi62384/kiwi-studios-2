using Godot;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageStackEditor : Window
{
    internal static readonly GArray EFFECTS = new() { "mirror","blur","sharpen","shadow","glow","outline","curves","gradient_map","color_replace","grain","pixelate","halftone","chromatic","vignette","wave","twirl","emboss","edge_detect","motion_blur","radial_blur","kaleidoscope","ripple","scanlines" };

    internal static readonly Settings EFFECT_CATEGORIES = new()
    {
        ["Detail & blur"] = new GArray { "blur","motion_blur","radial_blur","sharpen","emboss","edge_detect" },
        ["Light & outline"] = new GArray { "shadow","glow","outline","vignette" },
        ["Distortion"] = new GArray { "mirror","wave","twirl","ripple","kaleidoscope","chromatic" },
        ["Texture & style"] = new GArray { "grain","pixelate","halftone","scanlines" },
        ["Mapping & custom"] = new GArray { "curves","gradient_map","color_replace","shader" },
    };

    internal static readonly Settings CATEGORIES = new()
    {
        ["Light & tone"] = new GArray { "brightness","exposure","contrast","gamma","shadows","midtones","highlights","black_point","white_point","lift","fade" },
        ["Color & balance"] = new GArray { "saturation","vibrance","hue","temperature","tint","cyan_red","magenta_green","yellow_blue","shadow_warmth","highlight_warmth" },
        ["Channels"] = new GArray { "red","green","blue" },
        ["Creative looks"] = new GArray { "grayscale","sepia","posterize","solarize","threshold","colorize" },
        ["Math"] = new GArray { "add","subtract","multiply","divide","power","snap","clamp","lerp","minimum","maximum","absolute","invert","smoothstep" },
    };

    internal static readonly Settings RANGES = new()
    {
        ["brightness"] = new Vector3(-1f, 1f, 0f),
        ["contrast"] = new Vector3(0f, 4f, 1f),
        ["saturation"] = new Vector3(0f, 4f, 1f),
        ["exposure"] = new Vector3(-6f, 6f, 0f),
        ["gamma"] = new Vector3(.1f, 4f, 1f),
        ["hue"] = new Vector3(-Mathf.Pi, Mathf.Pi, 0f),
        ["temperature"] = new Vector3(-1f, 1f, 0f),
        ["tint"] = new Vector3(-1f, 1f, 0f),
        ["red"] = new Vector3(0f, 4f, 1f),
        ["green"] = new Vector3(0f, 4f, 1f),
        ["blue"] = new Vector3(0f, 4f, 1f),
        ["vibrance"] = new Vector3(-1f, 2f, 0f),
        ["grayscale"] = new Vector3(0f, 1f, 1f),
        ["sepia"] = new Vector3(0f, 1f, 1f),
        ["posterize"] = new Vector3(2f, 32f, 6f),
        ["solarize"] = new Vector3(0f, 1f, .5f),
        ["shadows"] = new Vector3(-1f, 1f, 0f),
        ["highlights"] = new Vector3(-1f, 1f, 0f),
        ["black_point"] = new Vector3(0f, .95f, 0f),
        ["white_point"] = new Vector3(.05f, 2f, 1f),
    };

    internal static readonly Settings EXTRA_RANGES = new()
    {
        ["midtones"] = new Vector3(-1f, 1f, 0f),
        ["lift"] = new Vector3(-1f, 1f, 0f),
        ["fade"] = new Vector3(0f, 1f, 0f),
        ["threshold"] = new Vector3(0f, 1f, .5f),
        ["cyan_red"] = new Vector3(-1f, 1f, 0f),
        ["magenta_green"] = new Vector3(-1f, 1f, 0f),
        ["yellow_blue"] = new Vector3(-1f, 1f, 0f),
        ["shadow_warmth"] = new Vector3(-1f, 1f, 0f),
        ["highlight_warmth"] = new Vector3(-1f, 1f, 0f),
        ["colorize"] = new Vector3(0f, 1f, .5f),
    };

    public Control? workspace { get; set; }
    public string layer_id { get; set; } = "";
    public bool adjustments { get; set; }
    public LineEdit search { get; set; } = new();
    public VBoxContainer library { get; set; } = new();
    public VBoxContainer stack { get; set; } = new();
    public ImageOperationPreview preview { get; set; } = new();
    public bool whole { get; set; }
    public string _signature { get; set; } = "";
    public Settings _category_collapsed { get; set; } = new();

    private readonly ImageStackEditorOperations _operations = new();

    public static Settings effect_categories() => EFFECT_CATEGORIES.Duplicate(true);
    public static Settings adjustment_categories() => CATEGORIES.Duplicate(true);

    public Vector3 adjustment_range(string kind) => _operations.adjustment_range(kind);
    public override void _Ready() => _operations.ready(this);
    public override void _Process(double delta) => _operations.process(this);
    public override void _UnhandledKeyInput(InputEvent input) => _operations.key_input(this, input);

    public KiwiImageLayer? layer() => _operations.layer(this) as KiwiImageLayer;
    public GArray entries() => _operations.entries(this);
    public void rebuild_library() => _operations.rebuild_library(this);
    public void add_entry(string kind) => _operations.add_entry(this, kind);
    public void rebuild_stack() => _operations.rebuild_stack(this);
    public void reset_entry(int index) => _operations.reset_entry(this, index);
    public void _simple_math_fields(Node parent, Settings op) => _operations.simple_math_fields(this, parent, op);
    public void move_entry(int from, int to) => _operations.move_entry(this, from, to);
    public string signature() => _operations.signature(this);
    public void close_editor() => _operations.close_editor(this);
}
