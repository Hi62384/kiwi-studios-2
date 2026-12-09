using Godot;
using System;
using System.Threading.Tasks;

internal static class ProjectFileThumbnailRequest
{
    internal static async Task<Texture2D?> Load(Node requester, string path)
    {
        using var fileOperations = new FileOperationsNative();
        using var plan = fileOperations.thumbnail_plan(path);
        if (plan.TryGetValue("texture", out var texture)) return texture.As<Texture2D>();
        var tree = requester.GetTree();
        if (tree == null) return null;

        if (plan.TryGetValue("render", out var render))
            return await ThumbnailRenderer.Capture(requester, render.AsString(), plan["resource"].As<Resource>());
        if (!plan.ContainsKey("video")) return null;
        var preview = ActorVideo.frame(path, 0, false);
        ulong deadline = Time.GetTicksMsec() + 10000;
        while (preview == null && Time.GetTicksMsec() < deadline && ActorVideo.info(path).Count > 0)
        {
            await requester.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!Current(requester)) return null;
            preview = ActorVideo.frame(path, 0, false);
        }
        return preview ?? GD.Load<Texture2D>("res://resources/Images/ActorIcons/Video.svg");
    }

    internal static bool Current(Node requester)
        => GodotObject.IsInstanceValid(requester) && requester.IsInsideTree() && !requester.IsQueuedForDeletion();
}
