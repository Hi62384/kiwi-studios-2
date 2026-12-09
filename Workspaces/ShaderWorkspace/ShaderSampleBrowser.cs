using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ShaderSampleBrowser : HSplitContainer
{
    private readonly ShaderBrowserOperations _nativeOperations = new();
    internal Func<string, bool> CopyText { get; set; } = ClipboardText.TryCopy;

    public const string PREFS = "user://shader_library.cfg";
    public const string CACHE = "user://shader_library_previews/";
    public const string CACHE_VERSION = "6";
    [Signal] public delegate void open_requestedEventHandler(Settings entry);
    public bool templates_only { get; set; } = false;
    public string preferences_path { get; set; } = PREFS;
    public Godot.Collections.Array<Settings> entries { get; set; } = new();
    public string[] favorites { get; set; } = Array.Empty<string>();
    public string[] recent { get; set; } = Array.Empty<string>();
    public Settings selected { get; set; } = new();
    public LineEdit search { get; set; } = new();
    public OptionButton type_filter { get; set; } = new();
    public OptionButton category_filter { get; set; } = new();
    public OptionButton collection_filter { get; set; } = new();
    public GridContainer grid { get; set; } = new();
    public ScrollContainer card_scroll { get; set; } = new();
    public Label count { get; set; } = new();
    public Label heading { get; set; } = new();
    public Label description { get; set; } = new();
    public CodeEdit source { get; set; } = new();
    public TextureRect preview_display { get; set; } = new();
    public Label preview_error { get; set; } = new();
    public VBoxContainer uniforms { get; set; } = new();
    public OptionButton geometry { get; set; } = new();
    public Button? favorite { get; set; }
    public Button? apply { get; set; }
    public Label status { get; set; } = new();
    public ShaderSamplePreview? live { get; set; }
    public ShaderSamplePreview? thumbnail { get; set; }
    public Settings _cards { get; set; } = new();
    public Settings _textures { get; set; } = new();
    public Settings _failures { get; set; } = new();
    public bool _thumbnail_busy { get; set; } = false;
    public long _selection_revision { get; set; } = 0;
    public bool _selection_busy { get; set; } = false;
    public double _apply_timer { get; set; } = 0.0;

    public override void _Ready() => _nativeOperations.ready(this);
    public override void _Draw() => _nativeOperations.draw(this);
    public StyleBoxFlat _box(Color background, Color border) => _nativeOperations.box(background,border);
    public void _build_sidebar() => _nativeOperations.build_sidebar(this);
    public void _build_content() => _nativeOperations.build_content(this);
    public static bool matches(Settings entry, string query, string kind, string category, bool templates, int collection, string[] favorite_ids, string[] recent_ids)
    {
        using var operations = new ShaderBrowserOperations();
        return operations.matches(entry,query,kind,category,templates,collection,favorite_ids,recent_ids);
    }
    public void refresh() => _nativeOperations.refresh(this);
    public void _add_card(Settings entry) => _nativeOperations.add_card(this,entry);
    public void set_templates(bool value) => _nativeOperations.set_templates(this,value);
    public void _select(Settings entry) => _nativeOperations.select(this,entry);
    public void _build_uniforms() => _nativeOperations.build_uniforms(this);
    public override void _Process(double delta) => _nativeOperations.process(this,delta);
    public void _render_thumbnail(Settings entry) => _nativeOperations.render_thumbnail(this,entry);
    public string _cache_key(Settings entry) => _nativeOperations.cache_key(entry);
    public void _visibility_changed() => _nativeOperations.visibility_changed(this);
    public void _preview_input(InputEvent input) => _nativeOperations.preview_input(this,input);
    public void _copy() => _nativeOperations.copy(this);
    public void _open() => _nativeOperations.open(this);
    public void _save_file() => _nativeOperations.save_file(this);
    public static Error write_shader_copy(string path, string code)
    {
        using var operations = new ShaderBrowserOperations();
        return operations.write_shader_copy(path,code);
    }
    public void _refresh_apply() => _nativeOperations.refresh_apply(this);
    public void _apply() => _nativeOperations.apply(this);
    public void _commit_apply(Settings target, Settings entry) => _nativeOperations.commit_apply(this,target,entry);
    public void _toggle_favorite() => _nativeOperations.toggle_favorite(this);
    public void _mark_used() => _nativeOperations.mark_used(this);
    public void _load_preferences() => _nativeOperations.load_preferences(this);
    public void _save_preferences() => _nativeOperations.save_preferences(this);
    public Button _button(string label, Variant action)
    {
        var button = new Button { Text = label };
        EngineVariantDispatch.Call(button, "connect", new GArray { "pressed", action });
        return button;
    }
}
