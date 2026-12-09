using Godot;
using System.Threading;
using Settings = Godot.Collections.Dictionary;

public partial class RigWeightJob : RefCounted
{
    public Godot.Collections.Array<Settings> tasks { get; set; } = new();
    public string method { get; set; } = "Smooth";
    public int influences { get; set; } = 4;
    internal KiwiRigBinding? TransferSource { get; set; }
    internal string Failure { get; private set; } = "";
    private int _cancelled;
    // Resolve on construction in the main thread, before the UI starts its worker.
    private readonly RigWeighting _weighting = new();
    public void cancel() => Interlocked.Exchange(ref _cancelled, 1);
    public bool is_cancelled() => Volatile.Read(ref _cancelled) != 0;
    public Settings run()
    {
        var result = new Settings();
        Settings Abort()
        {
            // Every result here was created by this job. Once the batch is
            // rejected, release those native resources instead of leaving
            // their wrappers alive until a later garbage collection.
            foreach (var entry in result)
                if (entry.Value.AsGodotObject() is KiwiRigBinding binding && GodotObject.IsInstanceValid(binding)) binding.Dispose();
            result.Clear();
            result.Dispose();
            return new Settings();
        }
        try
        {
            var transfer = TransferSource == null ? null : RigWeightTransfer.Create(TransferSource, is_cancelled);
            if (TransferSource != null && transfer == null)
            {
                Failure = "Transfer needs a valid soft-bound source, valid influence-lock records, and at most 100,000 triangles.";
                return Abort();
            }
            foreach (var task in tasks)
            {
                if (is_cancelled()) return Abort();
                var mesh = task["source"].As<Mesh>();
                var transform = task["transform"].AsTransform3D();
                string taskMethod=task.TryGetValue("method",out var requestedMethod)?requestedMethod.AsString():method;
                var binding = transfer != null ? transfer.Transfer(mesh, transform, is_cancelled) :
                    _weighting.compute(mesh, task["bones"].AsGodotArray(), transform, taskMethod, influences, 8, this);
                if (binding == null)
                {
                    if (transfer != null) Failure = "Could not find a usable source surface. No weights were changed.";
                    else if (!is_cancelled()) Failure = _weighting.LastError.Length>0?_weighting.LastError:"Could not calculate weights. Check that the mesh vertices, bind transform, and bone rest transforms are finite and valid.";
                    return Abort();
                }
                result[task["id"].AsString()] = binding;
            }
            return is_cancelled() ? Abort() : result;
        }
        catch
        {
            using var discarded = Abort();
            throw;
        }
    }
}
