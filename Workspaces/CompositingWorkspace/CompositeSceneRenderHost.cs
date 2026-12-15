using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

internal partial class CompositeSceneRenderHost : Node
{
    internal const string Waiting = "Waiting for the scene render:";
    internal enum Pass { Beauty, Depth, Shadow, Normals, Motion, Reflection, Specular, Emission, ObjectIds, MaterialIds, Volumetric, Setup, OccluderDepth }
    internal enum Quality { Final, Fast, Balanced, Detailed }
    internal readonly record struct ReflectionOptions(string Receiver, float Roughness, float Fresnel);
    internal readonly record struct CaptureResult(Image? Frame, string Error, IReadOnlyDictionary<string, int>? Identities = null,
        CompositeShotInspection.Overlay? Overlay = null, Image? ReceiverDepth = null);
    internal readonly record struct CalibratedCamera(Transform3D Pose, FootageCameraCalibration.Intrinsics Lens);
    private readonly record struct Request(string Path, ulong Modified, long Bytes, int SourceVersion, double Time, Vector2I Size, Pass View,
        double Interval, ReflectionOptions Reflection, Quality RenderQuality, CalibratedCamera? Camera, bool ReceiverDepth);
    private sealed class SceneSources((ulong Modified, long Length) stamp, string[] paths)
    {
        internal readonly (ulong Modified, long Length) Stamp = stamp;
        internal readonly string[] Paths = paths;
        internal ulong NextCheck;
        internal int Version;
    }

    private readonly Dictionary<string, SceneSources> _sceneSources = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private const int SceneDependencyLimit = 128;
    private readonly Dictionary<Request, (CaptureResult Capture, long Bytes, LinkedListNode<Request> Recency)> _frames = new();
    private readonly LinkedList<Request> _captureRecency = new();
    internal const long FrameCacheBudget = 256L * 1024 * 1024;
    private long _frameBytes;
    internal long CachedBytes => _frameBytes;
    internal int CachedCaptureCount => _frames.Count;
    internal long CaptureCacheHits { get; private set; }
    internal long CaptureEvictions { get; private set; }
    private long _passStarted;
    internal readonly record struct PassTiming(string Path, double Time, double Milliseconds);
    private readonly Dictionary<Pass, PassTiming> _passTimings = new();
    internal IReadOnlyDictionary<Pass, PassTiming> PassTimings => _passTimings;
    private readonly Queue<Request> _queue = new();
    private readonly ActorSceneExportOperations _render = new();
    internal CompositeFootageFrames Footage { get; } = new();
    private ActorFootagePlayback? _actorFootage;
    internal ActorFootagePlayback ActorFootage => _actorFootage ??= new ActorFootagePlayback(this);
    private SubViewport? _viewport;
    private ActorTimelineEditor? _editor;
    private ActorRegistry? _registry;
    private Camera3D? _fallback, _shotCamera;
    private string _depthCameraLabel = "";
    private Camera3D? _depthCamera;
    private Compositor? _previousCompositor;
    private readonly CompositeGeometryCapture.CaptureResources _captureResources = new();
    private CompositeGeometryCapture? _capture;
    private CompositePlanarReflection? _reflection;
    private Image? _reflectionForeground;
    private readonly List<GeometryInstance3D> _reflectionDepthOnly = new();
    private bool _capturingMirror;
    private Image? _shadowed;
    private Image? _receiverDepth;
    private CompositeShotInspection.Overlay? _shotOverlay;
    private CompositeGeometryCapture.RenderBytes? _withVolumes;
    private readonly List<Action> _restorePass = new();
    private StandardMaterial3D? _occluderMaterial;
    private IReadOnlyDictionary<string, int>? _objectPalette;
    private IReadOnlyDictionary<string, int>? _materialPalette;
    private IReadOnlyDictionary<string, string> _authoredMaterials = new Dictionary<string, string>();
    private Request? _active;
    private Request? _loaded;
    private (double Time, Vector2I Size, int VideoPixels, bool IncludePlates)? _readyPose;
    private (double Time, int MaxPixels)? _videoSample;
    private readonly Dictionary<(string Path, double Time), ImageTexture> _videoTextures = new();
    private readonly Dictionary<(string Edit, string Path, double Time), Texture2D> _editedVideoTextures = new();
    private bool _sought;
    private int _draws;
    private ulong _deadline;

    internal static bool Pending(string message) => message.StartsWith(Waiting, StringComparison.Ordinal)
        || message.StartsWith("Waiting for the requested video frame:", StringComparison.Ordinal)
        || message.StartsWith(CompositingEvaluator.WaitingForInpaint, StringComparison.Ordinal)
        || message.StartsWith(CompositingEvaluator.WaitingForLearnedFlow, StringComparison.Ordinal);

    internal static string PassUnavailable(Pass view)
    {
        if (DisplayServer.GetName() == "headless") return "Live scene rendering needs a graphics device.";
        if (view is Pass.Depth or Pass.OccluderDepth && RenderingServer.GetRenderingDevice() == null)
            return "Scene depth requires a RenderingDevice renderer such as Forward+.";
        if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus") return "";
        return view switch
        {
            Pass.Normals => "Scene normals require Forward+.",
            Pass.Motion => "Scene motion requires Forward+.",
            Pass.Reflection => "Planar scene reflections require Forward+.",
            Pass.Specular => "Scene specular requires Forward+.",
            Pass.Emission => "Scene material emission requires Forward+.",
            Pass.ObjectIds => "Scene Object IDs require Forward+.",
            Pass.MaterialIds => "Scene Material IDs require Forward+.",
            Pass.Volumetric => "Scene Volumetrics require Forward+.",
            _ => ""
        };
    }

    internal static Pass? NodePass(string kind) => kind switch
    {
        "Scene Depth" => Pass.Depth, "Occlusion Proxy Depth" => Pass.OccluderDepth,
        "Scene Normals" => Pass.Normals, "Scene Motion" => Pass.Motion,
        "Scene Shadows" => Pass.Shadow, "Scene Reflections" => Pass.Reflection,
        "Scene Specular" => Pass.Specular, "Scene Emission" => Pass.Emission,
        "Scene Object IDs" => Pass.ObjectIds, "Scene Material IDs" => Pass.MaterialIds,
        "Scene Volumetrics" => Pass.Volumetric,
        _ => null
    };

    internal CaptureResult Frame(string path, double time, Vector2I size, Pass view = Pass.Beauty,
        double interval = 0, ReflectionOptions reflection = default, Quality quality = Quality.Final, CalibratedCamera? calibrated = null, bool receiverDepth = false)
    {
        try
        {
            var absolute = ProjectSettings.GlobalizePath(path);
            var source = new FileInfo(absolute);
            if (!source.Exists) return new(null, "The linked Kiwi scene file is missing.");
            if (!double.IsFinite(time) || time < 0 || size.X is < 1 or > 8192 || size.Y is < 1 or > 8192)
                return new(null, "The linked scene time or render size is outside the supported range.");
            string unavailable = PassUnavailable(view);
            if (unavailable.Length > 0) return new(null, unavailable);
            if (view == Pass.Motion && (!double.IsFinite(interval) || interval <= 0))
                return new(null, "Scene motion needs a valid frame interval.");
            if (calibrated is { } shot && (!FootageCameraCalibration.Valid(shot.Lens) ||
                Math.Abs(shot.Lens.Aspect / ((double)size.X / size.Y) - 1) > .02))
                return new(null, "The scene viewport does not match the solved camera aspect.");
            if (calibrated != null && view == Pass.Motion)
                return new(null, "Use sampled shutter motion for a calibrated shot.");
            var stamp = (Modified: (ulong)source.LastWriteTimeUtc.Ticks, Length: source.Length);
            var request = new Request(path, stamp.Modified, stamp.Length, SourceVersion(path, stamp),
                time, size, view, interval, reflection, quality, calibrated, receiverDepth);
            if (_frames.TryGetValue(request, out var cached))
            {
                // Dictionary enumeration order is not an eviction policy:
                // removing and reinserting can reuse the same storage slot.
                // Keep recently consumed passes alive across pending graph retries.
                _captureRecency.Remove(cached.Recency);
                _captureRecency.AddLast(cached.Recency);
                CaptureCacheHits++;
                return cached.Capture;
            }
            if (_active != request && !_queue.Contains(request))
            {
                if (_queue.Count >= 12) _queue.Dequeue();
                _queue.Enqueue(request);
            }
            return new(null, Waiting + " " + path.GetFile());
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return new(null, error.Message);
        }
    }

    internal int SourceVersion(string path, (ulong Modified, long Length) stamp)
    {
        if (stamp.Modified == 0) return 0;
        var sources = GetSceneSources(path, stamp);
        ulong now = Time.GetTicksMsec();
        if (now < sources.NextCheck) return sources.Version;
        string root = ProjectAssetReference.Root();
        int version = DependencyVersion(sources.Paths);
        if (sources.NextCheck != 0 && sources.Version != version)
        {
            // A changed material, model or shader can also introduce new dependencies.
            _sceneSources.Remove(SceneKey(path));
            sources = GetSceneSources(path, stamp);
            version = DependencyVersion(sources.Paths);
        }
        sources.NextCheck = now + 500;
        return sources.Version = version;

        int DependencyVersion(IEnumerable<string> paths)
        {
            var hash = new HashCode();
            foreach (string reference in paths)
            {
                string resolved = CompositeSourceAssets.Resolve(reference, root);
                hash.Add(resolved, _sceneSources.Comparer);
                hash.Add(CompositingEvaluator.TrackingFileStamp(resolved));
                if (CompositeSourceAssets.HasImportSettings(resolved))
                    hash.Add(CompositingEvaluator.TrackingFileStamp(resolved + ".import"));
            }
            return hash.ToHashCode();
        }
    }

    internal IEnumerable<string> EditableSourcePaths(string path)
    {
        var stamp = CompositingEvaluator.TrackingFileStamp(path);
        return stamp.Modified == 0 ? Array.Empty<string>() : GetSceneSources(path, stamp).Paths;
    }

    private SceneSources GetSceneSources(string path, (ulong Modified, long Length) stamp)
    {
        string key = SceneKey(path);
        if (!_sceneSources.TryGetValue(key, out var sources) || sources.Stamp != stamp)
        {
            using var resource = ResourceLoader.Exists(path)
                ? ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            string[] paths = resource is ActorSceneData scene
                ? CollectSceneDependencies(path, scene) : [];
            if (_sceneSources.Count >= 32 && !_sceneSources.ContainsKey(key))
                _sceneSources.Remove(_sceneSources.Keys.First());
            _sceneSources[key] = sources = new SceneSources(stamp, paths);
        }
        return sources;
    }

    private static string SceneKey(string path) => ProjectSettings.GlobalizePath(path).SimplifyPath();

    private string[] CollectSceneDependencies(string scenePath, ActorSceneData scene)
    {
        string root = ProjectAssetReference.Root();
        var seen = new HashSet<string>(_sceneSources.Comparer) { SceneKey(scenePath) };
        var paths = new List<string>();
        AddDependencies(scenePath);
        foreach (string reference in CompositeSourceAssets.SceneReferences(scene, includeRenderMedia: true))
            Add(reference);
        for (int index = 0; index < paths.Count && paths.Count < SceneDependencyLimit; index++)
            AddDependencies(paths[index]);
        return paths.ToArray();

        void AddDependencies(string path)
        {
            if (path.GetExtension().ToLowerInvariant() is not ("tres" or "res" or "tscn" or "scn" or
                "material" or "mesh" or "gdshader" or "gdshaderinc") && !CompositeSourceAssets.IsModelPath(path)) return;
            string local = ProjectSettings.LocalizePath(path);
            if (!ResourceLoader.Exists(local)) return;
            foreach (string dependency in ResourceLoader.GetDependencies(local))
            {
                int separator = dependency.LastIndexOf("::", StringComparison.Ordinal);
                Add(separator >= 0 ? dependency[(separator + 2)..] : dependency);
                if (paths.Count >= SceneDependencyLimit) break;
            }
        }

        void Add(string reference)
        {
            if (paths.Count >= SceneDependencyLimit || reference.Length == 0 ||
                reference.GetExtension().ToLowerInvariant() is "cs" or "gd" or "gdextension") return;
            string path = CompositeSourceAssets.Resolve(reference, root);
            if (path.Length != 0 && seen.Add(path)) paths.Add(path);
        }
    }

    private void Load(Request request)
    {
        ReleaseScene();
        using var scene = ResourceLoader.Load<ActorSceneData>(request.Path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        if (scene == null) throw new InvalidOperationException("The linked resource could not be read as a Kiwi scene.");
        _authoredMaterials = CompositeMaterialIds.AuthoredMaterials(scene.actors);
        _viewport = new SubViewport
        {
            OwnWorld3D = true, TransparentBg = true, Size = request.Size,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
        };
        _viewport.SetMeta("kiwi_scene_frame_capture", true);
        _viewport.SetMeta("kiwi_final_growth", true);
        _viewport.SetMeta(ActorVideo.RenderFrames, Callable.From<string, double, Variant>((path, time) =>
            _videoTextures.TryGetValue(VideoKey(path, time), out var texture) ? Variant.From(texture) : default));
        _viewport.SetMeta(ActorVideo.RenderFootageEdits, Callable.From<string, string, double, Variant>((edit, path, time) =>
            _editedVideoTextures.TryGetValue((edit, path, Math.Round(time, 6)), out var texture) ? Variant.From(texture) : default));
        AddChild(_viewport);
        var holder = new Node3D { Name = "Actors" };
        _viewport.AddChild(holder);
        var free = new Node3D { Transform = scene.editor_camera_transform };
        _viewport.AddChild(free);
        var head = new Node3D { Rotation = scene.editor_camera_head_rotation };
        free.AddChild(head);
        _fallback = new Camera3D { Rotation = scene.editor_camera_lens_rotation, CullMask = 1 };
        head.AddChild(_fallback);
        _fallback.MakeCurrent();
        // Scene and viewport reloads share the same registered actor definitions.
        // Reloading the catalog during capture can race Godot's resource handle cleanup.
        if (_registry == null)
        {
            using var definitions = new ActorDefinitionOperations();
            var registry = new ActorRegistry();
            try
            {
                definitions.register_basic_actors(registry);
                _registry = registry;
            }
            catch
            {
                registry.Dispose();
                throw;
            }
        }
        _editor = new ActorTimelineEditor
        {
            canvas = new ActorTimelineCanvas { playhead = 0 },
            audio_recorder = new ActorAudioRecorder(),
            screen_recorder = new ActorScreenRecorder(),
            runtime_holder = holder,
            registry = _registry,
            exporting = true
        };
        foreach (var actor in scene.actors) _editor.model.actors.Add((ActorData)actor.Duplicate(true));
        foreach (var clip in scene.clips) _editor.model.clips.Add((ActorClip)clip.Duplicate(true));
        _loaded = request;
        _editor._sync_runtimes();
    }

    public override void _Process(double delta)
    {
        if (_active == null)
        {
            if (!_queue.TryDequeue(out var next)) return;
            _active = next;
            _passStarted = Stopwatch.GetTimestamp();
            _depthCameraLabel = "";
            _deadline = Time.GetTicksMsec() + 35000;
            _draws = 0;
            _sought = false;
        }
        var request = _active.Value;
        try
        {
            if (Time.GetTicksMsec() >= _deadline)
                throw new TimeoutException("The linked Kiwi scene timed out while preparing its frame.");
            if (_loaded is not { } loaded || loaded.Path != request.Path || loaded.Modified != request.Modified ||
                loaded.Bytes != request.Bytes || loaded.SourceVersion != request.SourceVersion)
                Load(request);
            var viewport = _viewport!;
            var editor = _editor!;
            if (!_sought)
            {
                if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Live scene rendering requires a graphics device.");
                bool motion = request.View == Pass.Motion;
                if (motion && request.Time < request.Interval - .000001)
                {
                    Finish(Image.CreateEmpty(request.Size.X, request.Size.Y, false, Image.Format.Rgbaf), "");
                    return;
                }
                bool priming = motion && _capture == null;
                if (motion && !priming && !_capture!.Primed) return;
                double sampleTime = priming ? Math.Max(0, request.Time - request.Interval) : request.Time;
                var rasterSize = request.View == Pass.Shadow && request.RenderQuality == Quality.Fast &&
                    request.Size.X % 2 == 0 && request.Size.Y % 2 == 0
                    ? new Vector2I(request.Size.X / 2, request.Size.Y / 2)
                    : request.Size;
                viewport.ScreenSpaceAA = (request.View is Pass.Beauty or Pass.Reflection or Pass.Setup) &&
                    (request.RenderQuality is Quality.Detailed or Quality.Final) &&
                    RenderingServer.GetCurrentRenderingMethod() == "forward_plus"
                    ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
                int videoPixels = request.RenderQuality is Quality.Fast or Quality.Balanced
                    ? request.Size.X * request.Size.Y : int.MaxValue;
                bool includePlates = request.View == Pass.Setup;
                if (_readyPose != (sampleTime, rasterSize, videoPixels, includePlates))
                {
                    _readyPose = null;
                    if (!PrepareSceneVideos(editor, request.Path, sampleTime, videoPixels, includePlates)) return;
                    viewport.Size = rasterSize;
                    editor.canvas!.playhead = sampleTime;
                    editor._evaluate_runtimes();
                    if (editor.physics.Get("pending").AsBool()) return;
                    using var scenes = _render.environment_targets(editor);
                    using var status = _render.environment_status(scenes);
                    if (status["error"].AsString() is { Length: > 0 } error) throw new InvalidOperationException(error);
                    if (!status["ready"].AsBool()) return;
                    _readyPose = (sampleTime, rasterSize, videoPixels, includePlates);
                }
                var camera = _render.render_camera_for_time(editor, viewport, _fallback, sampleTime);
                if (request.Camera is { } solved)
                {
                    // Reuse one camera in the isolated viewport. Preserve the
                    // scene's lighting/exposure, but not its authored pose.
                    if (_shotCamera == null)
                    {
                        _shotCamera = new Camera3D { Name = "CalibratedShotCamera" };
                        viewport.AddChild(_shotCamera);
                    }
                    var shot = _shotCamera;
                    shot.CullMask = camera?.CullMask ?? uint.MaxValue;
                    shot.Environment = camera?.Environment;
                    shot.Attributes = camera?.Attributes;
                    shot.KeepAspect = Camera3D.KeepAspectEnum.Height;
                    float near = camera?.Near ?? .05f, far = camera?.Far ?? 4000f;
                    float fov = (float)solved.Lens.VerticalFov;
                    if (solved.Lens.Principal.IsEqualApprox(Vector2.One * .5f))
                        shot.SetPerspective(fov, near, far);
                    else
                    {
                        float height = 2 * near * Mathf.Tan(Mathf.DegToRad(fov) * .5f);
                        var principal = solved.Lens.Principal;
                        var shift = new Vector2((.5f - principal.X) * height * (float)solved.Lens.Aspect,
                            (principal.Y - .5f) * height);
                        shot.SetFrustum(height, shift, near, far);
                    }
                    shot.GlobalTransform = solved.Pose;
                    shot.MakeCurrent();
                    camera = shot;
                }
                if (request.View is Pass.Depth or Pass.OccluderDepth)
                    _depthCameraLabel = camera == null ? "No active camera" : camera == _fallback
                        ? "Editor camera" : CompositeObjectIds.ActorFor(camera)?.actor?.display_name ?? camera.Name.ToString();
                if (request.View == Pass.Setup && camera != null)
                    _shotOverlay = CaptureShotOverlay(viewport, camera, camera == _fallback);
                viewport.GetNodeOrNull<Node>("KiwiEnvironmentWorld")?.Call("_process", 0.0);
                viewport.GetNodeOrNull<Node>("KiwiFogEnvironment")?.Call("_process", 0.0);
                using var runtimeTools = new TimelineEditorOperations();
                runtimeTools.sync_particle_seeks(editor);
                if (!includePlates) HideCompositingPlates(viewport);
                int proxyCount = PrepareOcclusionGeometry(viewport, request.View, camera,
                    request.View == Pass.Reflection && request.RenderQuality != Quality.Fast);
                if (request.View == Pass.OccluderDepth && proxyCount == 0)
                {
                    _shotOverlay = new CompositeShotInspection.Overlay(
                        $"“{request.Path.GetFile()}” at {request.Time:F3} s · No visible occlusion proxies at this time.", []);
                    Finish(Image.CreateEmpty(request.Size.X, request.Size.Y, false, Image.Format.Rf), "");
                    return;
                }
                if (motion && !priming)
                {
                    if (camera != _depthCamera)
                    {
                        Finish(Image.CreateEmpty(request.Size.X, request.Size.Y, false, Image.Format.Rgbaf), "");
                        return;
                    }
                    _capture!.Arm();
                }
                else if (request.View is Pass.Depth or Pass.OccluderDepth or Pass.Normals or Pass.Motion or Pass.Specular or Pass.Emission or Pass.ObjectIds or Pass.MaterialIds)
                {
                    if (camera == null) throw new InvalidOperationException("No camera is available for the geometry pass.");
                    var world = viewport.FindWorld3D();
                    if (request.View == Pass.Normals && camera.Environment == null &&
                        world?.Environment == null && world?.FallbackEnvironment == null)
                    {
                        _restorePass.Add(() => { if (IsInstanceValid(camera)) camera.Environment = null; });
                        camera.Environment = new Godot.Environment();
                    }
                    AttachCapture(camera, request.View switch
                    {
                        Pass.Normals => CompositeGeometryCapture.Data.Normals,
                        Pass.Motion => CompositeGeometryCapture.Data.Motion,
                        Pass.Specular => CompositeGeometryCapture.Data.Specular,
                        Pass.Emission or Pass.ObjectIds or Pass.MaterialIds => CompositeGeometryCapture.Data.Emission,
                        _ => CompositeGeometryCapture.Data.Depth
                    });
                }
                if (request.View == Pass.Shadow)
                {
                    if (camera == null) throw new InvalidOperationException("No camera is available for the shadow pass.");
                    if (ShadowPass(viewport, camera) is { } warning)
                    {
                        FinishEmptyCatcher(request, warning);
                        return;
                    }
                    if (request.ReceiverDepth) _receiverDepth = ShadowReceiverDepth(viewport, camera, request.Size);
                }
                if (request.View == Pass.Volumetric)
                {
                    if (camera == null) throw new InvalidOperationException("No camera is available for the volumetric pass.");
                    BeginVolumetricCapture(viewport, camera);
                }
                if (request.View is Pass.Emission or Pass.ObjectIds or Pass.MaterialIds && camera != null)
                {
                    if (request.View == Pass.ObjectIds) _objectPalette ??= CompositeObjectIds.Palette(editor.model.actors);
                    var materials = request.View == Pass.MaterialIds ? new CompositeMaterialIds(viewport, _authoredMaterials) : null;
                    _materialPalette = materials?.Identities;
                    CompositeEmissionPass.Prep(viewport, camera, _restorePass,
                        request.View == Pass.ObjectIds ? _objectPalette : null, materials);
                    HideCanvasLayers(viewport);
                }
                if (request.View != Pass.Shadow)
                {
                    foreach (var child in viewport.FindChildren("*", "MeshInstance3D", true, false))
                    {
                        if (child is not MeshInstance3D { Visible: true } receiver ||
                            !receiver.HasMeta(BasicActorOperations.ShadowCatcher)) continue;
                        _restorePass.Add(() => { if (IsInstanceValid(receiver)) receiver.Visible = true; });
                        receiver.Visible = false;
                    }
                }
                if (request.View == Pass.Reflection)
                {
                    if (camera == null) throw new InvalidOperationException("No camera is available for the reflection pass.");
                    if (BeginReflection(viewport, camera, request.Size, request.Reflection.Receiver,
                        request.RenderQuality == Quality.Fast, request.ReceiverDepth) is { } warning)
                    {
                        FinishEmptyCatcher(request, warning);
                        return;
                    }
                }
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
                _sought = !priming;
                return;
            }
            if (request.View is Pass.Depth or Pass.OccluderDepth or Pass.Normals or Pass.Motion or Pass.Specular or Pass.Emission or Pass.ObjectIds or Pass.MaterialIds)
            {
                if (_capture?.Failure is { } error) throw new InvalidOperationException(error);
                if (_capture?.Result is { } data && _depthCamera != null)
                {
                    var output = request.View is Pass.Depth or Pass.OccluderDepth ? LinearizeDepth(data, _depthCamera) :
                        Image.CreateFromData(data.Size.X, data.Size.Y, false, Image.Format.Rgbaf, data.Data);
                    Finish(output, "");
                }
                return;
            }
            if (request.View == Pass.Reflection)
            {
                if (_capture?.Failure is { } error) throw new InvalidOperationException(error);
                if (_capture?.Result is { } reflectionDepth && _depthCamera != null && _reflection != null)
                {
                    if (!_capturingMirror)
                    {
                        var source = _depthCamera;
                        _reflectionForeground = LinearizeDepth(reflectionDepth, source);
                        ReleaseCapture();
                        CaptureMirror(viewport, source, _reflection);
                        return;
                    }
                    using var mirror = viewport.GetTexture().GetImage();
                    if (mirror == null || mirror.IsEmpty()) throw new InvalidOperationException("The reflected camera returned an empty frame.");
                    using var depth = LinearizeDepth(reflectionDepth, _depthCamera);
                    Finish(_reflection.Resolve(mirror, depth, _reflectionForeground, request.Reflection.Roughness, request.Reflection.Fresnel), "");
                }
                return;
            }
            if (request.View == Pass.Volumetric)
            {
                if (_capture?.Failure is { } error) throw new InvalidOperationException(error);
                if (_capture?.Result is { } volume && _depthCamera is { } camera)
                {
                    if (_withVolumes == null)
                    {
                        _withVolumes = volume;
                        ReleaseCapture();
                        if (camera.Environment != null) camera.Environment.VolumetricFogEnabled = false;
                        AttachCapture(camera, CompositeGeometryCapture.Data.Color);
                    }
                    else Finish(VolumetricDifference(_withVolumes, volume), "");
                }
                return;
            }
            if (++_draws < 4) return;
            var image = viewport.GetTexture().GetImage();
            if (image == null || image.IsEmpty()) throw new InvalidOperationException("The linked scene returned an empty frame.");
            if (request.View == Pass.Shadow)
            {
                if (_shadowed == null)
                {
                    _shadowed = image;
                    foreach (var child in viewport.FindChildren("*", "Light3D", true, false))
                    {
                        if (child is not Light3D { ShadowEnabled: true } light) continue;
                        _restorePass.Add(() => { if (IsInstanceValid(light)) light.ShadowEnabled = true; });
                        light.ShadowEnabled = false;
                    }
                    _draws = 0;
                    return;
                }
                using (image)
                {
                    var shadows = ShadowDifference(_shadowed, image);
                    if (shadows.GetSize() != request.Size)
                        shadows.Resize(request.Size.X, request.Size.Y, Image.Interpolation.Bilinear);
                    Finish(shadows, "");
                }
                return;
            }
            Finish(image, "");
        }
        catch (Exception error)
        {
            if (error is NullReferenceException) GD.PushError(error.ToString());
            Finish(null, error.Message);
            ReleaseScene();
        }
    }

    private void AttachCapture(Camera3D camera, CompositeGeometryCapture.Data data)
    {
        _depthCamera = camera;
        _previousCompositor = camera.Compositor;
        _capture = new CompositeGeometryCapture(data, _captureResources);
        var effects = new Godot.Collections.Array<CompositorEffect>();
        if (_previousCompositor != null && data != CompositeGeometryCapture.Data.Emission)
            foreach (var effect in _previousCompositor.CompositorEffects) effects.Add(effect);
        effects.Add(_capture);
        camera.Compositor = new Compositor { CompositorEffects = effects };
    }

    private static (string Path, double Time) VideoKey(string path, double time) => (path, Math.Round(time, 6));

    private bool PrepareSceneVideos(ActorTimelineEditor editor, string scene, double time, int maxPixels, bool includePlates)
    {
        if (_videoSample != (time, maxPixels))
        {
            _videoSample = (time, maxPixels);
            _videoTextures.Clear();
            _editedVideoTextures.Clear();
        }
        bool ready = true;
        using var videos = _render.video_targets(editor, time, includePlates);
        foreach (var item in videos)
        {
            using var frame = item.AsGodotDictionary();
            string path = frame["path"].AsString();
            double localTime = frame["time"].AsDouble();
            string edit = frame.GetValueOrDefault("edit", "").AsString();
            if (edit.Length > 0)
            {
                var editedKey = (edit, path, Math.Round(localTime, 6));
                if (_editedVideoTextures.ContainsKey(editedKey)) continue;
                int axis = Math.Min(Math.Max(_active?.Size.X ?? 640, _active?.Size.Y ?? 640), 4096);
                var edited = ActorFootage.Frame(edit, path, localTime, axis, _active?.RenderQuality ?? Quality.Final);
                if (edited.Texture != null) _editedVideoTextures.Add(editedKey, edited.Texture);
                else if (Pending(edited.Error)) ready = false;
                else throw new InvalidOperationException($"Scene “{scene.GetFile()}”, footage edit “{edit.GetFile()}”. {edited.Error}");
                continue;
            }
            var key = VideoKey(path, localTime);
            if (_videoTextures.ContainsKey(key)) continue;
            var decoded = Footage.Frame(path, localTime, maxPixels, inputColor: CompositeInputColor.Profile.Srgb);
            if (decoded.Image is { } pixels) _videoTextures.Add(key, ImageTexture.CreateFromImage(pixels));
            else if (Pending(decoded.Error)) ready = false;
            else throw new InvalidOperationException($"Scene “{scene.GetFile()}”, video “{path.GetFile()}”. {decoded.Error}");
        }
        return ready;
    }

    private string? BeginReflection(SubViewport viewport, Camera3D camera, Vector2I extent, string? receiverId, bool fast, bool receiverDepth)
    {
        string backFacing = "";
        var meshes = viewport.FindChildren("*", "MeshInstance3D", true, false);
        foreach (var node in meshes)
        {
            if (node is not MeshInstance3D { Mesh: PlaneMesh plane } receiver ||
                !receiver.HasMeta(BasicActorOperations.ReflectionCatcher) || !receiver.IsVisibleInTree()) continue;
            var actor = (receiver.GetParent() as BasicActorRuntime)?.actor;
            if (!string.IsNullOrEmpty(receiverId) && actor?.id != receiverId) continue;
            var reflection = new CompositePlanarReflection(camera, receiver, plane, extent);
            if (!reflection.FacesCamera)
            {
                backFacing = actor?.display_name ?? receiver.Name.ToString();
                continue;
            }
            _reflection = reflection;
            if (receiverDepth) _receiverDepth = reflection.ReceiverDepth(extent, camera.Near, camera.Far);
            if (fast) CaptureMirror(viewport, camera, reflection);
            else AttachCapture(camera, CompositeGeometryCapture.Data.Depth);
            HideCanvasLayers(viewport);
            return null;
        }
        if (backFacing.Length > 0) return $"Reflection Catcher “{backFacing}” faces away from the camera.";
        return string.IsNullOrEmpty(receiverId) ? "No active Reflection Catcher in the scene." :
            "The requested Reflection Catcher is absent or inactive at this frame.";
    }

    private void CaptureMirror(SubViewport viewport, Camera3D source, CompositePlanarReflection reflection)
    {
        // Reconstructed foreground proxies block the reflection on the
        // original-camera depth pass; they must not appear in mirror beauty.
        foreach (var geometry in _reflectionDepthOnly)
            if (IsInstanceValid(geometry)) geometry.Visible = false;
        var mirrored = reflection.CreateCamera(source, viewport);
        _restorePass.Add(() =>
        {
            if (IsInstanceValid(source)) source.MakeCurrent();
            if (!IsInstanceValid(mirrored)) return;
            mirrored.GetParent()?.RemoveChild(mirrored);
            mirrored.QueueFree();
        });
        AttachCapture(mirrored, CompositeGeometryCapture.Data.Depth);
        _capturingMirror = true;
    }

    private static Image LinearizeDepth(CompositeGeometryCapture.RenderBytes raw, Camera3D camera)
    {
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(raw.Data);
        double near = camera.Near, far = camera.Far;
        bool orthogonal = camera.Projection == Camera3D.ProjectionType.Orthogonal;
        bool validProjection = double.IsFinite(near) && double.IsFinite(far) && far > near &&
            (orthogonal || near > 0);
        for (int i = 0; i < pixels.Length; i++)
        {
            float d = pixels[i];
            if (!validProjection || !(d > 0 && d <= 1))
            {
                pixels[i] = 0;
                continue;
            }
            double meters = orthogonal ? far - d * (far - near) : near * far / (near + d * (far - near));
            pixels[i] = meters > 0 ? (float)meters : 0;
        }
        return Image.CreateFromData(raw.Size.X, raw.Size.Y, false, Image.Format.Rf, raw.Data);
    }

    private void Finish(Image? image, string error)
    {
        var shotOverlay = _shotOverlay;
        _shotOverlay = null;
        if (_viewport != null) _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        ReleaseCapture();
        var receiverDepth = image != null ? _receiverDepth : null;
        if (receiverDepth != null) _receiverDepth = null;
        RestorePass();
        long bytes = image == null ? 0 : (long)image.GetWidth() * image.GetHeight() *
            (image.GetFormat() switch { Image.Format.Rgbaf => 16, Image.Format.Rgbah => 8, _ => 4 });
        if (receiverDepth != null) bytes += (long)receiverDepth.GetWidth() * receiverDepth.GetHeight() * sizeof(float);
        var request = _active!.Value;
        if (bytes > FrameCacheBudget)
        {
            image?.Dispose();
            receiverDepth?.Dispose();
            image = receiverDepth = null;
            bytes = 0;
            error = "Scene capture exceeds the bounded frame cache. Reduce the render resolution.";
        }
        RemoveCapture(request);
        while (_captureRecency.First is { } oldest &&
            (_frames.Count >= 12 || _frameBytes + bytes > FrameCacheBudget))
        {
            RemoveCapture(oldest.Value);
            CaptureEvictions++;
        }
        if (image != null && _depthCameraLabel.Length > 0)
        {
            string detail = $"Depth camera · {_depthCameraLabel}";
            shotOverlay = shotOverlay == null ? new CompositeShotInspection.Overlay(detail, []) :
                shotOverlay with { Summary = shotOverlay.Summary + "\n" + detail };
        }
        if (image != null && _editor?.physics.status is { Length: > 0 } physicsWarning)
        {
            string detail = $"“{request.Path.GetFile()}” · {physicsWarning}";
            shotOverlay = shotOverlay == null ? new CompositeShotInspection.Overlay(detail, []) :
                shotOverlay with { Summary = shotOverlay.Summary + "\n" + detail };
        }
        if (image != null)
            _passTimings[request.View] = new PassTiming(request.Path, request.Time,
                Stopwatch.GetElapsedTime(_passStarted).TotalMilliseconds);
        var identities = request.View switch { Pass.ObjectIds => _objectPalette, Pass.MaterialIds => _materialPalette, _ => null };
        _frames[request] = (new CaptureResult(image, error, identities, shotOverlay, receiverDepth),
            bytes, _captureRecency.AddLast(request));
        _materialPalette = null;
        _frameBytes += bytes;
        _active = null;
    }

    private void FinishEmptyCatcher(Request request, string warning)
    {
        _shotOverlay = new CompositeShotInspection.Overlay(
            $"“{request.Path.GetFile()}” at {request.Time:F3} s · {warning}", []);
        Finish(Image.CreateEmpty(request.Size.X, request.Size.Y, false, Image.Format.Rgbaf), "");
    }

    private static Image ShadowReceiverDepth(SubViewport viewport, Camera3D camera, Vector2I extent)
    {
        byte[] bytes = new byte[checked(extent.X * extent.Y * sizeof(float))];
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes);
        foreach (var child in viewport.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (child is not MeshInstance3D { Mesh: PlaneMesh plane } catcher ||
                !catcher.HasMeta(BasicActorOperations.ShadowCatcher) || !catcher.IsVisibleInTree() ||
                (catcher.Layers & camera.CullMask) == 0) continue;
            var receiver = new CompositePlanarReflection(camera, catcher, plane, viewport.Size);
            receiver.AccumulateReceiverDepth(samples, extent, camera.Near, camera.Far);
        }
        return Image.CreateFromData(extent.X, extent.Y, false, Image.Format.Rf, bytes);
    }

    private string? ShadowPass(SubViewport viewport, Camera3D camera)
    {
        var environment = camera.Environment;
        _restorePass.Add(() => { if (IsInstanceValid(camera)) camera.Environment = environment; });
        camera.Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Disabled
        };
        string backFacing = "";
        int receivers = 0;
        var view = camera.GetCameraTransform();
        var geometryNodes = viewport.FindChildren("*", "GeometryInstance3D", true, false);
        foreach (var child in geometryNodes)
        {
            if (child is not GeometryInstance3D geometry || !geometry.IsVisibleInTree()) continue;
            if (geometry is MeshInstance3D catcher && catcher.HasMeta(BasicActorOperations.ShadowCatcher))
            {
                var transform = catcher.GlobalTransform;
                var normal = transform.Basis.Z.Cross(transform.Basis.X);
                var direction = camera.Projection == Camera3D.ProjectionType.Orthogonal ? view.Basis.Z :
                    view.Origin - transform.Origin;
                if (normal.Dot(direction) <= 0)
                    backFacing = (catcher.GetParent() as BasicActorRuntime)?.actor?.display_name ?? catcher.Name.ToString();
                else receivers++;
                var material = catcher.MaterialOverride;
                _restorePass.Add(() => { if (IsInstanceValid(catcher)) catcher.MaterialOverride = material; });
                catcher.MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = Colors.White, Roughness = 1, MetallicSpecular = 0,
                    DisableAmbientLight = true, DisableFog = true
                };
                continue;
            }
            var mode = geometry.CastShadow;
            var (proxy, visible) = OcclusionRole(geometry);
            if (proxy && !visible)
            {
                // Depth-only reconstructed surfaces represent the real scene.
                // Keep them in the receiver visibility test, but never add
                // their already-photographed shadows to the real plate.
                // An identical black, unlit surface in both captures yields
                // zero differential shadow coverage wherever it occludes.
                _occluderMaterial ??= new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = Colors.Black, DisableFog = true,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled
                };
                var previous = geometry.MaterialOverride;
                _restorePass.Add(() =>
                {
                    if (!IsInstanceValid(geometry)) return;
                    geometry.MaterialOverride = previous;
                    geometry.CastShadow = mode;
                });
                geometry.MaterialOverride = _occluderMaterial;
                geometry.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                continue;
            }
            _restorePass.Add(() =>
            {
                if (!IsInstanceValid(geometry)) return;
                geometry.Visible = true;
                geometry.CastShadow = mode;
            });
            if (mode == GeometryInstance3D.ShadowCastingSetting.Off) geometry.Visible = false;
            else geometry.CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
        }
        HideCanvasLayers(viewport);
        if (receivers == 0) return backFacing.Length > 0 ? $"Shadow Catcher “{backFacing}” faces away from the camera." :
            "No active Shadow Catcher in the scene.";
        var lights = viewport.FindChildren("*", "Light3D", true, false);
        return lights.Any(node => node is Light3D { ShadowEnabled: true } light && light.IsVisibleInTree())
            ? null : "No active light has shadows enabled.";
    }

    private void HideCompositingPlates(SubViewport viewport)
    {
        static bool IsPlate(Node node) =>
            CompositeObjectIds.ActorFor(node)?.actor is { } actor &&
            actor.type_id.ToString() is ("video" or "video_2d") &&
            actor.get_value("compositing_plate", false).AsBool();

        foreach (var child in viewport.FindChildren("*", "CanvasLayer", true, false))
        {
            if (child is not CanvasLayer { Visible: true } layer || !IsPlate(layer)) continue;
            _restorePass.Add(() => { if (IsInstanceValid(layer)) layer.Visible = true; });
            layer.Visible = false;
        }
        foreach (var child in viewport.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (child is not MeshInstance3D { Visible: true } mesh || !IsPlate(mesh)) continue;
            _restorePass.Add(() => { if (IsInstanceValid(mesh)) mesh.Visible = true; });
            mesh.Visible = false;
        }
    }

    private int PrepareOcclusionGeometry(SubViewport viewport, Pass pass, Camera3D? camera, bool reflectionDepth = false)
    {
        if (pass == Pass.Setup) return 0;
        bool depthOnly = pass == Pass.OccluderDepth;
        int activeProxies = 0;
        foreach (var child in viewport.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (child is not GeometryInstance3D { Visible: true } geometry) continue;
            var (proxy, visible) = OcclusionRole(geometry);
            bool reflectionProxy = reflectionDepth && proxy && !visible;
            bool shadowProxy = pass == Pass.Shadow && proxy && !visible;
            bool shown = depthOnly ? proxy : visible || reflectionProxy || shadowProxy;
            if (!shown)
            {
                _restorePass.Add(() => { if (IsInstanceValid(geometry)) geometry.Visible = true; });
                geometry.Visible = false;
            }
            else if ((depthOnly || reflectionProxy) && geometry.IsVisibleInTree() && camera != null &&
                     (geometry.Layers & camera.CullMask) != 0)
            {
                activeProxies++;
                if (reflectionProxy)
                {
                    _reflectionDepthOnly.Add(geometry);
                    _restorePass.Add(() => { if (IsInstanceValid(geometry)) geometry.Visible = true; });
                }
                _occluderMaterial ??= new StandardMaterial3D { CullMode = BaseMaterial3D.CullModeEnum.Disabled };
                var previous = geometry.MaterialOverride;
                _restorePass.Add(() => { if (IsInstanceValid(geometry)) geometry.MaterialOverride = previous; });
                geometry.MaterialOverride = _occluderMaterial;
            }
        }
        return activeProxies;
    }

    private static (bool Proxy, bool Visible) OcclusionRole(GeometryInstance3D geometry)
    {
        if (geometry is not MeshInstance3D { Mesh: { } mesh }) return (false, true);
        var actor = CompositeObjectIds.ActorFor(geometry)?.actor;
        int role = actor?.get_value("compositor_role").AsInt32() ?? 0;
        bool proxy = role is 2 or 3 || role == 0 && mesh.GetMeta("reconstruction_role", "").AsString() == "Occlusion Proxy";
        return (proxy, !proxy || role == 3);
    }

    private void HideCanvasLayers(SubViewport viewport)
    {
        foreach (var child in viewport.FindChildren("*", "CanvasLayer", true, false))
        {
            if (child is not CanvasLayer { Visible: true } overlay) continue;
            _restorePass.Add(() => { if (IsInstanceValid(overlay)) overlay.Visible = true; });
            overlay.Visible = false;
        }
    }

    private void RestorePass()
    {
        foreach (var restore in _restorePass) restore();
        _restorePass.Clear();
        _occluderMaterial?.Dispose();
        _occluderMaterial = null;
        _shadowed?.Dispose();
        _shadowed = null;
        _receiverDepth?.Dispose();
        _receiverDepth = null;
        _withVolumes = null;
        _reflection = null;
        _reflectionDepthOnly.Clear();
        _capturingMirror = false;
        _reflectionForeground?.Dispose();
        _reflectionForeground = null;
    }

    private static Image ShadowDifference(Image shadowed, Image unshadowed)
    {
        shadowed.Convert(Image.Format.Rgbaf);
        unshadowed.Convert(Image.Format.Rgbaf);
        int width = unshadowed.GetWidth(), height = unshadowed.GetHeight();
        var a = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(shadowed.GetData());
        var b = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(unshadowed.GetData());
        byte[] bytes = new byte[checked(width * height * 8)];
        var rgba = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(bytes);
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (b[i + 3] <= 0 || a[i + 3] <= 0) continue;
            float lit = new Color(b[i], b[i + 1], b[i + 2]).SrgbToLinear().Luminance;
            float dark = new Color(a[i], a[i + 1], a[i + 2]).SrgbToLinear().Luminance;
            if (float.IsFinite(lit) && float.IsFinite(dark) && lit > .00001f)
                rgba[i + 3] = (Half)Math.Clamp((1 - dark / lit) * b[i + 3], 0, 1);
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgbah, bytes);
    }

    private void ReleaseCapture()
    {
        if (_capture == null) return;
        if (GodotObject.IsInstanceValid(_depthCamera)) _depthCamera!.Compositor = _previousCompositor;
        _capture.Release();
        _capture = null;
        _depthCamera = null;
        _previousCompositor = null;
    }

    private void ReleaseScene(bool removeViewport = true)
    {
        ReleaseCapture();
        RestorePass();
        if (_editor != null)
        {
            (_editor.physics as KiwiTimelinePhysics)?.dispose();
            _editor.model.ReleaseHistory();
            _editor.canvas?.Free();
            _editor.audio_recorder?.Free();
            _editor.screen_recorder?.Free();
            _editor.Free();
            _editor = null;
        }
        if (_viewport != null)
        {
            if (IsInstanceValid(_viewport))
            {
                _viewport.RemoveMeta(ActorVideo.RenderFrames);
                _viewport.RemoveMeta(ActorVideo.RenderFootageEdits);
                if (removeViewport)
                {
                    if (_viewport.GetParent() == this) RemoveChild(_viewport);
                    _viewport.QueueFree();
                }
            }
            _viewport = null;
        }
        _fallback = null;
        _shotCamera = null;
        _loaded = null;
        _readyPose = null;
        _shotOverlay = null;
        _videoSample = null;
        _videoTextures.Clear();
        _editedVideoTextures.Clear();
        _objectPalette = null;
        _materialPalette = null;
    }

    public override void _ExitTree()
    {
        ReleaseScene(false);
        _registry?.Dispose();
        _registry = null;
        _captureResources.Close();
        ClearCaptures();
        _actorFootage?.Dispose();
        _actorFootage = null;
        Footage.Dispose();
        _render.Dispose();
    }

    internal void InvalidateSceneCaptures()
    {
        _sceneSources.Clear();
        ReleaseScene();
        ClearCaptures();
    }

    private void RemoveCapture(Request request)
    {
        if (!_frames.Remove(request, out var entry)) return;
        _captureRecency.Remove(entry.Recency);
        _frameBytes -= entry.Bytes;
        entry.Capture.Frame?.Dispose();
        entry.Capture.ReceiverDepth?.Dispose();
    }

    private void ClearCaptures()
    {
        foreach (var frame in _frames.Values)
        {
            frame.Capture.Frame?.Dispose();
            frame.Capture.ReceiverDepth?.Dispose();
        }
        _frames.Clear();
        _captureRecency.Clear();
        _frameBytes = 0;
        _passTimings.Clear();
        _queue.Clear();
        _active = null;
    }
}
