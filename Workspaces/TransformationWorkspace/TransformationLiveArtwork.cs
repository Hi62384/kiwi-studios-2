using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class KiwiTransformationRenderer
{
    private sealed class LiveArtworkEntry
    {
        public int Signature;
        public KiwiTransformationState? Prepared;
        public bool Pending;
        public bool Started;
        public string Error = "";
        public long Used;
        public KiwiTransformationState State = null!;
        public KiwiTransformationImage2D Document = null!;
    }

    private readonly Dictionary<ulong, LiveArtworkEntry> _liveArtwork = new();
    private readonly HashSet<ulong> _requiredLiveArtwork = new();
    private sealed class TextureWatch
    {
        public WeakReference<Texture2D> Texture = null!;
        public Action Changed = null!;
        public long Stamp;
        public long Used;
    }
    private readonly Dictionary<ulong, TextureWatch> _liveTextureWatches = new();
    private readonly HashSet<ulong> _requiredLiveTextures = new();
    private long _liveArtworkClock;
    private long _liveArtworkGeneration;
    private long _liveTextureClock;
    private long _liveTextureStamp;
    private bool _collectingLiveTextures;
    private bool _liveRefreshPending;
    private int _liveArtworkRunning;
    internal bool HasPendingLiveArtwork
    {
        get { foreach (var entry in _liveArtwork.Values) if (entry.Pending) return true; return false; }
    }
    internal string LiveArtworkError
    {
        get
        {
            foreach (ulong id in _requiredLiveArtwork)
                if (_liveArtwork.TryGetValue(id, out var entry) && entry.Error.Length > 0) return entry.Error;
            return "";
        }
    }

    private long WatchLiveTexture(Texture2D? texture)
    {
        if (texture == null || !GodotObject.IsInstanceValid(texture)) return 0;
        ulong id = texture.GetInstanceId();
        if (_collectingLiveTextures) _requiredLiveTextures.Add(id);
        if (_liveTextureWatches.TryGetValue(id, out var previous))
        {
            if (previous.Texture.TryGetTarget(out var tracked) && GodotObject.IsInstanceValid(tracked) && tracked == texture)
            { previous.Used = ++_liveTextureClock; return previous.Stamp; }
            if (tracked != null && GodotObject.IsInstanceValid(tracked)) tracked.Changed -= previous.Changed;
            _liveTextureWatches.Remove(id);
        }
        var watch = new TextureWatch { Texture = new WeakReference<Texture2D>(texture),
            Stamp = ++_liveTextureStamp, Used = ++_liveTextureClock };
        watch.Changed = () =>
        {
            watch.Stamp = ++_liveTextureStamp;
            if (_liveRefreshPending || !GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            _liveRefreshPending = true;
            Callable.From(() =>
            {
                _liveRefreshPending = false;
                if (GodotObject.IsInstanceValid(this) && IsInsideTree())
                    cache.EmitSignal(KiwiTransformationMorphCache.SignalName.prepared);
            }).CallDeferred();
        };
        texture.Changed += watch.Changed;
        _liveTextureWatches[id] = watch;
        return watch.Stamp;
    }

    internal int LiveArtworkSignature(KiwiTransformationState state, KiwiTransformationImage2D document)
    {
        var artwork = state.artwork!;
        var values = new Godot.Collections.Array { state.id, state.revision, artwork.texture,
            WatchLiveTexture(artwork.texture), artwork.paint_base, WatchLiveTexture(artwork.paint_base), artwork.dimensions };
        var required = new HashSet<string>(StringComparer.Ordinal);
        foreach (var region in state.artwork.live_paint)
        {
            if (!string.IsNullOrEmpty(region.template_id)) required.Add(region.template_id);
            values.Add(new Godot.Collections.Array { region.id, region.template_id, region.coverage, region.raster,
                region.coordinates, WatchLiveTexture(region.coverage), WatchLiveTexture(region.raster),
                WatchLiveTexture(region.coordinates), region.coordinate_rect, region.mapping, region.opacity });
        }
        foreach (var template in document.live_materials)
        {
            if (!required.Contains(template.id)) continue;
            values.Add(new Godot.Collections.Array { template.id, template.visible, template.label });
            var seen = new HashSet<ulong>();
            var material = template.material;
            while (material != null && GodotObject.IsInstanceValid(material) && seen.Add(material.GetInstanceId()))
            {
                values.Add(new Godot.Collections.Array { material.material_id, material.format_version, material.image, material.mix_mask,
                    material.coverage, material.source, material.parameters,
                    WatchLiveTexture(material.image), WatchLiveTexture(material.mix_mask),
                    WatchLiveTexture(material.coverage), WatchLiveTexture(material.source),
                    material.texture_size, material.rotation, material.alignment, material.application, material.spacing,
                    material.jitter, material.random_rotation, material.random_scale, material.follow_direction,
                    material.direction_smoothing, material.mapping_origin, material.tint_strength, material.tiling,
                    material.blending, material.mix_amount, material.mix_distribution, material.mix_mask,
                    material.relief, material.relief_softness, material.light_direction, material.highlight, material.shadow,
                    material.surface_mapping, material.triplanar_sharpness, material.metallic });
                material = material.secondary;
            }
        }
        return GD.Hash(values);
    }

    internal KiwiTransformationState ResolveLiveArtwork(KiwiTransformationState state, KiwiTransformationImage2D document)
    {
        if (state.artwork == null || state.artwork.live_paint.Count == 0 || !IsInsideTree() || DisplayServer.GetName() == "headless")
            return state;
        ulong id = state.GetInstanceId();
        _requiredLiveArtwork.Add(id);
        int signature = LiveArtworkSignature(state, document);
        if (!_liveArtwork.TryGetValue(id, out var entry) || entry.Signature != signature)
        {
            entry = new LiveArtworkEntry { Signature = signature, Pending = true, State = state, Document = document };
            _liveArtwork[id] = entry;
        }
        entry.Used = ++_liveArtworkClock;
        StartPendingLiveArtwork();
        return entry.Prepared ?? state;
    }

    // Ghosts and matching panels request states outside the animation frame.
    // They should benefit from the same preparation without permanently
    // pinning every state the user has visited in the preview cache.
    internal KiwiTransformationState ResolveAuxiliaryLiveArtwork(KiwiTransformationState state, KiwiTransformationImage2D document,
        KiwiTransformationState? companion = null)
    {
        if (companion != null && !GodotObject.IsInstanceValid(companion)) companion = null;
        if (_collectingLiveTextures)
        {
            if (companion != null && companion != state) ResolveLiveArtwork(companion, document);
            return ResolveLiveArtwork(state, document);
        }
        ulong id = state.GetInstanceId();
        bool alreadyRequired = _requiredLiveArtwork.Contains(id);
        ulong companionId = companion != null && GodotObject.IsInstanceValid(companion) ? companion.GetInstanceId() : 0;
        bool companionRequired = companionId != 0 && _requiredLiveArtwork.Contains(companionId);
        var previousTextures = new HashSet<ulong>(_requiredLiveTextures);
        _collectingLiveTextures = true;
        try
        {
            if (companionId != 0 && companion != state) ResolveLiveArtwork(companion!, document);
            var result = ResolveLiveArtwork(state, document);
            // Keep every texture in this request watched while trimming; a
            // live-painted state can itself use more than the normal LRU size.
            TrimLiveArtwork();
            TrimLiveTextureWatches();
            return result;
        }
        finally
        {
            _collectingLiveTextures = false;
            if (!alreadyRequired) _requiredLiveArtwork.Remove(id);
            if (companionId != 0 && !companionRequired) _requiredLiveArtwork.Remove(companionId);
            _requiredLiveTextures.Clear();
            _requiredLiveTextures.UnionWith(previousTextures);
        }
    }

    // Keep every state needed by the current frame resident. An eight-entry
    // LRU alone continually evicts visible artwork in scenes with more than
    // four morphing components, causing repeated GPU captures and flicker.
    internal void BeginLiveArtworkFrame()
    {
        _requiredLiveArtwork.Clear();
        _requiredLiveTextures.Clear();
        _collectingLiveTextures = true;
    }

    internal void EndLiveArtworkFrame()
    {
        _collectingLiveTextures = false;
        var obsolete = new List<ulong>();
        foreach (var pair in _liveArtwork)
            if (!_requiredLiveArtwork.Contains(pair.Key) && pair.Value.Pending && !pair.Value.Started)
                obsolete.Add(pair.Key);
        foreach (ulong id in obsolete) _liveArtwork.Remove(id);
        TrimLiveArtwork();
        TrimLiveTextureWatches();
    }

    private void TrimLiveTextureWatches()
    {
        int capacity = Math.Max(64, _requiredLiveTextures.Count);
        while (_liveTextureWatches.Count > capacity)
        {
            ulong oldest = 0; long used = long.MaxValue;
            foreach (var pair in _liveTextureWatches)
                if (!_requiredLiveTextures.Contains(pair.Key) && pair.Value.Used < used)
                { oldest = pair.Key; used = pair.Value.Used; }
            if (oldest == 0) break;
            var watch = _liveTextureWatches[oldest];
            if (watch.Texture.TryGetTarget(out var texture) && GodotObject.IsInstanceValid(texture))
                texture.Changed -= watch.Changed;
            _liveTextureWatches.Remove(oldest);
        }
    }

    private void StartPendingLiveArtwork()
    {
        while (_liveArtworkRunning < 2 && IsInsideTree())
        {
            LiveArtworkEntry? next = null;
            foreach (var entry in _liveArtwork.Values)
                if (entry.Pending && !entry.Started && (next == null || entry.Used > next.Used)) next = entry;
            if (next == null) return;
            next.Started = true;
            _liveArtworkRunning++;
            _ = PrepareLiveArtwork(next.State, next.Document, next, _liveArtworkGeneration);
        }
    }

    private async Task PrepareLiveArtwork(KiwiTransformationState state, KiwiTransformationImage2D document,
        LiveArtworkEntry entry, long generation)
    {
        KiwiImageRenderer? renderer = null;
        try
        {
            var artwork = state.artwork!;
            var source = artwork.texture;
            Vector2I size = source != null ? (Vector2I)source.GetSize() : (Vector2I)artwork.dimensions.Ceil();
            if (size.X < 1 || size.Y < 1 || size.X > 8192 || size.Y > 8192 || (long)size.X * size.Y > 16777216)
            { entry.Error = "Live-painted artwork exceeds the supported image size."; return; }
            Vector2 dimensions = artwork.dimensions;
            if (!dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.X > 8192 || dimensions.Y > 8192 ||
                (double)dimensions.X * dimensions.Y > 16777216)
            { entry.Error = "Live-painted artwork has invalid dimensions."; return; }
            var temporary = new KiwiImageDocument { canvas_size = ((Vector2I)dimensions.Ceil()).Max(Vector2I.One) };
            foreach (var template in document.live_materials) temporary.live_materials.Add(template);
            var layer = artwork.copy_layer();
            layer.parent_id = "";
            layer.position = Vector2.Zero;
            layer.rotation = 0;
            layer.properties.Remove("basis_x"); layer.properties.Remove("basis_y");
            layer.properties["flip_x"] = false; layer.properties["flip_y"] = false;
            temporary.layers.Add(layer);
            renderer = new KiwiImageRenderer();
            AddChild(renderer);
            renderer.sync(temporary);
            using var image = await renderer.ReadSource(layer);
            if (image == null || image.IsEmpty())
            { entry.Error = "Live-painted artwork could not be captured."; return; }
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() ||
                generation != _liveArtworkGeneration || !_liveArtwork.TryGetValue(state.GetInstanceId(), out var current) ||
                !ReferenceEquals(current, entry) || entry.Signature != LiveArtworkSignature(state, document)) return;
            var prepared = state.copy_state();
            prepared.artwork!.texture = ImageTexture.CreateFromImage(image);
            prepared.artwork.paint_base = prepared.artwork.texture;
            entry.Prepared = prepared;
        }
        catch (Exception error)
        {
            entry.Error = "Live-painted artwork could not be prepared: " + error.Message;
            GD.PushWarning("Could not prepare live-painted transformation artwork: " + error.Message);
        }
        finally
        {
            entry.Pending = false;
            _liveArtworkRunning = Math.Max(0, _liveArtworkRunning - 1);
            if (GodotObject.IsInstanceValid(renderer)) renderer!.QueueFree();
            if (GodotObject.IsInstanceValid(this) && IsInsideTree() && generation == _liveArtworkGeneration)
            {
                TrimLiveArtwork();
            }
            // A capture can fail before reaching its first await (for example,
            // invalid dimensions). Starting another job recursively from that
            // failure can overflow the stack on documents with many states.
            if (GodotObject.IsInstanceValid(this) && IsInsideTree())
                Callable.From(() =>
                {
                    if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
                    if (generation == _liveArtworkGeneration)
                        cache.EmitSignal(KiwiTransformationMorphCache.SignalName.prepared);
                    StartPendingLiveArtwork();
                }).CallDeferred();
        }
    }

    private void TrimLiveArtwork()
    {
        int capacity = Math.Max(8, _requiredLiveArtwork.Count);
        while (_liveArtwork.Count > capacity)
        {
            ulong oldest = 0; long used = long.MaxValue;
            foreach (var pair in _liveArtwork)
                // An auxiliary ghost can become obsolete before its capture
                // starts. Drop old queued entries as well as completed ones;
                // otherwise rapidly switching states queues every old ghost.
                if (!_requiredLiveArtwork.Contains(pair.Key) && (!pair.Value.Pending || !pair.Value.Started) && pair.Value.Used < used)
                { oldest = pair.Key; used = pair.Value.Used; }
            if (oldest == 0) break;
            _liveArtwork.Remove(oldest);
        }
    }

    private void ClearLiveArtwork()
    {
        _liveArtworkGeneration++;
        _liveArtwork.Clear();
        _requiredLiveArtwork.Clear();
        _requiredLiveTextures.Clear();
        _collectingLiveTextures = false;
        foreach (var watch in _liveTextureWatches.Values)
            if (watch.Texture.TryGetTarget(out var texture) && GodotObject.IsInstanceValid(texture)) texture.Changed -= watch.Changed;
        _liveTextureWatches.Clear();
    }

    public override void _ExitTree() => ClearLiveArtwork();
}
