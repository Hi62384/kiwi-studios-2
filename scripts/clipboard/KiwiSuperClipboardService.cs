using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiSuperClipboardService : Node
{
    private readonly SuperClipboardOperations _operations = new();
    private readonly ClipboardRawFileQueue _fileCopies = new();
    internal event Action? CopyQueueChanged;
    internal bool HasPendingCopies => _fileCopies.HasCancelableWork;

    internal void CancelPendingCopies()
    {
        if (!HasPendingCopies) return;
        _fileCopies.CancelPending();
        notify("Canceled pending clipboard copies. Temporary renders were retained in their workspace render folders.");
        CopyQueueChanged?.Invoke();
    }

    public KiwiClipboardStore? store { get; set; }
    public Control? window { get; set; }
    public CanvasLayer? layer { get; set; }
    public Label? toast { get; set; }
    public PanelContainer toast_panel { get; set; } = new();
    public Timer toast_timer { get; set; } = new();

    public override void _Ready()
    {
        _operations.ready(this);
        SetProcess(false);
    }
    public override void _Input(InputEvent input) => _operations.input(this, input);
    public void toggle() => _operations.toggle(this);
    public void notify(string message, bool failed) => _operations.notify(this, message, failed);
    public void notify(string message) => notify(message, false);
    public string quick_save(Variant value, string title, string folder) => _operations.quick_save(this, value, title, folder);
    public string quick_save(Variant value) => quick_save(value, "Resource", "default");
    public string quick_save(Variant value, string title) => quick_save(value, title, "default");
    public void save_file(string path, string title, string folder)
    {
        string extension = path.GetExtension().ToLowerInvariant();
        System.IO.FileInfo file;
        try { file = new System.IO.FileInfo(ProjectSettings.GlobalizePath(path)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or System.IO.PathTooLongException or System.Security.SecurityException)
        {
            notify("The clipboard source path is invalid or inaccessible.", true);
            return;
        }
        bool background = KiwiClipboardSnapshot.RawExtensions.Contains(extension)
            && !KiwiClipboardSnapshot.has_adapter(extension) && file.Exists && (file.Length >= 16 * 1024 * 1024 || _fileCopies.HasWork);
        if (!background || store == null)
        {
            quick_save(path, title, folder);
            return;
        }
        if (store.read_only || !store.folder_valid(folder))
        {
            notify("Choose an existing writable clipboard folder.", true);
            return;
        }
        string id = Guid.NewGuid().ToString("N");
        string destination = store.root.PathJoin("objects").PathJoin(id).PathJoin("resource." + extension);
        _fileCopies.Enqueue(new ClipboardRawFileQueue.Pending(file.FullName, title, folder, id, destination,
            file.Length, file.LastWriteTimeUtc));
        notify("Copying to Super Clipboard · " + title);
        SetProcess(true);
        CopyQueueChanged?.Invoke();
    }

    // Call only for application-owned temporary render files. Failed or canceled
    // copies leave the render in place so the user can recover it.
    internal bool SaveTemporaryFile(string path,string title)
    {
        if(store==null || store.read_only || !store.folder_valid("default"))return false;
        try
        {
            var file=new System.IO.FileInfo(ProjectSettings.GlobalizePath(path));
            string extension=file.Extension.TrimStart('.').ToLowerInvariant();
            var roots=new[]{"user://audio_workspace/rendered","user://compositing_workspace/clipboard_renders","user://scene_export/clipboard_renders"};
            bool owned=false;
            foreach(string root in roots)
            {
                string directory=System.IO.Path.GetFullPath(ProjectSettings.GlobalizePath(root)).TrimEnd(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar;
                if(file.FullName.StartsWith(directory,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)){owned=true;break;}
            }
            if(!owned||!file.Exists||!KiwiClipboardSnapshot.RawExtensions.Contains(extension))return false;
            string id=Guid.NewGuid().ToString("N");
            string destination=store.root.PathJoin("objects").PathJoin(id).PathJoin("resource."+extension);
            _fileCopies.Enqueue(new ClipboardRawFileQueue.Pending(file.FullName,title,"default",id,destination,file.Length,file.LastWriteTimeUtc,true));
            notify("Copying to Super Clipboard · "+title);SetProcess(true);CopyQueueChanged?.Invoke();return true;
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return false; }
    }

    public override void _Process(double delta)
    {
        _fileCopies.Process((item, error) =>
        {
            bool copied = error.Length == 0;
            if (error.Length == 0 && store != null)
            {
                string id = store.CommitRawFile(item);
                if (id.Length > 0)
                {
                    if(item.DeleteSourceOnCommit)
                    {
                        try { var original=new System.IO.FileInfo(item.Source);if(original.Exists&&original.Length==item.SourceLength&&original.LastWriteTimeUtc==item.SourceModifiedUtc)original.Delete(); }
                        catch(Exception failure) when(failure is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                    }
                    notify("Saved to Super Clipboard · " + item.Title);
                    return;
                }
                error = store.error;
            }
            else if (copied) error = "The clipboard is no longer available.";
            if (copied) ClipboardRawFileQueue.RemoveUncommitted(item);
            if(item.DeleteSourceOnCommit)error+=" The rendered file remains at: "+item.Source;
            notify(error, true);
        });
        if (!_fileCopies.HasWork)
        {
            SetProcess(false);
            CopyQueueChanged?.Invoke();
        }
    }
    public string import_item(string id) => _operations.import_item(this, id);
    public Settings drag_payload(string[] ids) => _operations.drag_payload(this, ids);
    public void save_active_document() => _operations.save_active_document(this);
    public override void _ExitTree()
    {
        _fileCopies.Close();
        _operations.exit_tree(this);
    }

    internal static KiwiSuperClipboardService? Instance { get; set; }

    public static KiwiSuperClipboardService? active() => IsInstanceValid(Instance) ? Instance : null;
}
