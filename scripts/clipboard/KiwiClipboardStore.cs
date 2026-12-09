using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiClipboardStore : RefCounted
{
    private readonly ClipboardStoreOperations _operations = new();

    [Signal] public delegate void changedEventHandler();
    public string root { get; set; } = "";
    public Settings data { get; set; } = new();
    public string error { get; set; } = "";
    public bool read_only { get; set; } = false;
    public UndoRedo? history { get; set; } = new();

    public Settings _read(string path) => _operations.read(this, path);
    public bool _valid_index(Settings value) => _operations.valid_index(this, value);
    public bool _write(Settings value) => _operations.write(this, value);
    public void _assign(Settings value) => _operations.assign(this, value);
    public bool commit(string title, Settings next) => _operations.commit(this, title, next);
    internal string CommitRawFile(ClipboardRawFileQueue.Pending item) =>
        _operations.CommitRawFile(this, item.Id, item.Destination, item.Title, item.Folder, item.Source);
    public bool folder_valid(string id) => _operations.folder_valid(this, id);
    public string unique_name(string name, string folder, string skip) => _operations.unique_name(this, name, folder, skip);
    public string unique_name(string name, string folder) => unique_name(name, folder, "");
    public string _unique_in(Settings next, string name, string folder, string skip) => _operations.unique_in(this, next, name, folder, skip);
    public bool _name_exists(string name, string folder, string skip) => _operations.name_exists(this, name, folder, skip);
    public string save(Variant value, string name, string folder) => _operations.save(this, value, name, folder);
    public string save(Variant value) => save(value, "Resource", "default");
    public string save(Variant value, string name) => save(value, name, "default");
    public string entry_path(string id, bool include_deleted) => _operations.entry_path(this, id, include_deleted);
    public string entry_path(string id) => entry_path(id, false);
    public string materialize(string id, string project_root) => _operations.materialize(this, id, project_root);
    public string create_folder(string name, string parent) => _operations.create_folder(this, name, parent);
    public string create_folder(string name) => create_folder(name, "default");
    public bool rename(string id, string name) => _operations.rename(this, id, name);
    public bool move(string[] ids, string folder, bool duplicate) => _operations.move(this, ids, folder, duplicate);
    public bool move(string[] ids, string folder) => move(ids, folder, false);
    public void _duplicate_folder(Settings next, string id, string parent) => _operations.duplicate_folder(this, next, id, parent);
    public bool delete(string[] ids, bool restore) => _operations.delete(this, ids, restore);
    public bool delete(string[] ids) => delete(ids, false);
    public void _delete_children(Settings next, string id, bool deleted, Settings visited) => _operations.delete_children(next, id, deleted, visited);
    public bool set_default(string id) => _operations.set_default(this, id);
    public void save_ui(Settings state) => _operations.save_ui(this, state);
    public void close() => _operations.close(this);
    public Texture2D? icon(string id) => _operations.icon(this, id);

    public KiwiClipboardStore() : this("user://super_clipboard") { }

    internal KiwiClipboardStore(string location) => _operations.initialize(this, location);

    public static KiwiClipboardStore open_store(string location) => new(location);

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete && IsInstanceValid(history))
            history!.Free();
    }
}
