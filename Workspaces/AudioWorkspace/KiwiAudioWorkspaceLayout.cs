using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioWorkspaceLayout : Node
{
    public VBoxContainer? automation_panel { get; set; }
    public HFlowContainer? clip_actions { get; set; }
    public CenterContainer? empty_state { get; set; }
    public Button? detail_button { get; set; }
    public Button? busy_button { get; set; }
    public ScrollContainer? inspector_scroll { get; set; }
    public string inspector_view { get; set; } = "";
    public Settings folds { get; set; } = new();
    public Settings _menus { get; set; } = new();
    private readonly AudioWorkspaceLayoutOperations _operations = new();

    public Node workspace() => GetParent();
    public MenuButton menu(Node parent, string label, GArray items) => _operations.menu(this, parent, label, items);
    private static GArray Item(string text, Action action) => new() { text, Callable.From(action) };
    private static GArray Section(string title, params Variant[] items) => new() { title, new GArray(items) };
    private static GArray Command(Node owner, string name, string text, params Variant[] arguments)
        => Item(text, () => owner.Call(name, arguments));

    public void header(Node parent)
    {
        var w = workspace();
        KiwiAudioEditSession Session() => w.Get("session").As<KiwiAudioEditSession>();
        KiwiAudioPlayback Playback() => w.Get("playback").As<KiwiAudioPlayback>();
        KiwiAudioOptionalWorkflows Optional() => w.Get("_optional_tools").As<KiwiAudioOptionalWorkflows>();
        Control Element(string key) => w.Get(key).As<Control>();

        var sections = new GArray
        {
            Section("File",
                "COMPOSITION", Command(w, "open_dialog", "Open composition…"), Command(w, "save", "Save composition"),
                Item("Save to Super Clipboard", () =>
                {
                    w.Call("capture_state");
                    KiwiSuperClipboardService.active()?.Call("quick_save", Session().document.snapshot(), Session().document.title);
                }),
                Command(w, "review_portable_copy", "Collect portable copy…"),
                "AUDIO", Command(w, "import_audio", "Import audio…"), Command(w, "export_dialog", "Export audio…"),
                Command(w, "send_to_scene", "Use audio in Scene"),
                "SAFETY", Command(w, "review_recovery", "Recovery checkpoints…"),
                Command(w, "recover_disk_takes", "Recover recorded takes…"), Command(w, "missing_media_dialog", "Repair missing media…")),
            Section("Edit",
                Command(w, "undo", "Undo · Ctrl+Z"), Command(w, "redo", "Redo · Ctrl+Shift+Z"),
                "CLIPS", Item("Copy · Ctrl+C", () => Session().copy()),
                Item("Paste at playhead · Ctrl+V", () => Session().paste(Playback().position, Session().selected_track)),
                Item("Duplicate · Ctrl+D", () => Session().duplicate_selected()),
                Item("Delete · Delete", () => Session().delete_selected()),
                Item("Split at playhead · S", () => Session().split_selected(Playback().position)),
                Item("Crossfade selected clips", () => Session().crossfade_selected())),
            Section("Add",
                Command(w, "import_audio", "Import audio file…"), Command(w, "add_track_dialog", "Track…"),
                Command(w, "new_pattern", "Instrument pattern", false), Command(w, "new_pattern", "Drum pattern", true),
                Command(w, "music_dialog", "Generate music…"), Command(w, "add_marker", "Marker at playhead")),
            Section("Tools",
                "PROJECT", Command(w, "conductor_dialog", "Tempo & time signature…"), Command(w, "arrangement_dialog", "Arrangement…"),
                "PROCESSING", Command(w, "add_effect_dialog", "Add effect…"), Command(w, "effect_chain_dialog", "Effect chain presets…"),
                Command(w, "review_dialogue_batch", "Review dialogue cleanup…"), Command(w, "modulation_matrix_dialog", "Modulation matrix…"),
                "OPTIONAL SPEECH", Item("Transcribe selected clip locally", () => Optional().transcribe()),
                Item("Review saved transcript", () => Optional().review_saved_transcript()),
                Item("Generate cloud speech (opt-in)…", () => Optional().speech()), Command(w, "provider_status", "Speech tool setup…"),
                "MORE", Command(w, "command_palette", "Search all commands… · Ctrl+K"), Command(w, "customize_shortcuts", "Customize shortcuts…")),
            Section("View",
                Item("Sounds library", () => Element("library").Visible = !Element("library").Visible),
                Item("Inspector", () => { if (inspector_scroll != null) inspector_scroll.Visible = !inspector_scroll.Visible; }),
                "EDITORS", Item("Audio / waveform", () => show_detail(0)), Item("Notes / piano roll", () => show_detail(1)),
                Item("Drums / step sequencer", () => show_detail(2)), Item("Effects", () => show_detail(3)),
                Item("Mixer", () => show_detail(4)), Item("Cleanup & analysis", () => show_detail(5)),
                Item("Hide editor", () => Element("bottom").Hide()),
                "ADVANCED", Item("Automation controls", toggle_automation), Command(w, "fit_timeline", "Fit timeline"))
        };
        _operations.header(this, parent, sections);
    }

    public HBoxContainer group(Node parent) => _operations.group(this, parent);
    public void toggle_automation() => _operations.toggle_automation(this);
    public void show_detail(int index) => _operations.show_detail(this, index);
    public void detail_controls(Node parent) => _operations.detail_controls(this, parent);
    public void install_empty_state()
    {
        var w = workspace();
        _operations.install_empty_state(this, new GArray {
            Command(w, "new_pattern", "Instrument pattern", false),
            Command(w, "new_pattern", "Drum pattern", true),
            Command(w, "music_dialog", "Generate music…")
        });
    }
    public VBoxContainer fold(Node parent, string key, string label) => fold(parent, key, label, false);
    public VBoxContainer fold(Node parent, string key, string label, bool open) => _operations.fold(this, parent, key, label, open);
    public void organize_inspector() => _operations.organize_inspector(this);
    public void selected() => _operations.selected(this);
    public void sync() => _operations.sync(this);
    public void _dispatch_menu(Settings callbacks, int id)
    {
        if (!callbacks.TryGetValue(id, out var callback)) return;
        using var args = new GArray();
        EngineVariantDispatch.InvokeCallable(callback, args);
    }
}
