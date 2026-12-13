using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class EnvironmentClimateDiagnostics
{
    internal static readonly string[] Layers =
    {
        "Rain", "Snowfall", "Hail", "Fog", "Temperature (°C)", "Humidity",
        "Wind speed (m/s)", "Cloud coverage", "Authored exposure",
        "Wetness history", "Snow coverage history", "Puddle fill history",
        "Dust", "Wind direction (degrees from +Z toward +X)", "Season phase", "Region coverage"
    };
    internal const int Side = 17;

    // Read-only, fixed-size slice. Never attach a mesh, modify the runtime's
    // accumulation history or sample the field every frame.
    internal static float[] Slice(EnvironmentClimate climate, Vector3 center, double time, float span, int layer)
    {
        layer = Math.Clamp(layer, 0, Layers.Length - 1);
        span = Math.Clamp(float.IsFinite(span) ? span : 100, 1, 100000);
        if (!center.IsFinite()) center = Vector3.Zero;
        var result = new float[Side * Side];
        var history = new EnvironmentAccumulationHistory();
        var shelters = new List<EnvironmentPrecipitationShelters.Shelter>();
        using var overrides = new Settings();
        bool accumulationLayer=layer is >=9 and <=11;
        if (accumulationLayer) history.Prepare(climate, time, overrides);
        var regions=new List<EnvironmentClimateRegion>();
        if(layer==15)foreach(var region in climate.regions)
            if(region.GetValueOrDefault("enabled",true).AsBool())regions.Add(EnvironmentClimateRegion.Read(region));
        if (layer == 8)
            foreach (var region in climate.regions)
                if (EnvironmentPrecipitationShelters.TryRead(region, out var track))
                    shelters.Add(track.At(time));
        try
        {
            for (int z = 0; z < Side; z++)
                for (int x = 0; x < Side; x++)
                {
                    var position = center + new Vector3((x / (float)(Side - 1) - .5f) * span, 0,
                        (z / (float)(Side - 1) - .5f) * span);
                    float value;
                    if (accumulationLayer)
                    {
                        var accumulation = history.Sample(climate, position, 1);
                        value = layer == 9 ? accumulation.X : layer == 10 ? accumulation.Y : accumulation.Z;
                    }
                    else if (layer == 8)
                    {
                        value = 1;
                        foreach (var shelter in shelters) value = Math.Min(value, 1 - shelter.Weight(position));
                    }
                    else if(layer==15)
                    {
                        value=0;
                        foreach(var region in regions)value=Math.Max(value,region.Weight(position,time));
                    }
                    else
                    {
                        using var state = climate.evaluate(position, time, position.Y, overrides);
                        var wind=state.GetValueOrDefault("wind_velocity",Vector3.Zero).AsVector3();
                        value=layer==13?(float)((Math.Atan2(wind.X,wind.Z)*180/Math.PI+360)%360):layer==6?wind.Length()
                            : state.GetValueOrDefault(layer switch
                            {
                                0 => "rain", 1 => "snow", 2 => "hail", 3 => "fog",
                                4 => "temperature", 5 => "humidity",12=>"dust",14=>"season_phase", _ => "cloud_coverage"
                            }, 0.0).AsSingle();
                    }
                    result[z * Side + x] = float.IsFinite(value) ? value : 0;
                }
        }
        finally { history.Reset(); }
        return result;
    }

    internal static void Open(Control owner, Resource document)
    {
        if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
            owner.Get("canvas").As<Control>() is not KiwiEnvironmentViewport canvas ||
            canvas.renderer is not KiwiEnvironmentRuntime runtime) return;
        var dialog = new AcceptDialog { Title = "Weather field diagnostics", OkButtonText = "Close" };
        owner.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0) };
        dialog.AddChild(panel);
        var label = new Label
        {
            Text = "Environment-local horizontal slice around the preview camera. Refresh on demand; no continuously running debug simulation.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        panel.AddChild(label);
        var choice = new OptionButton();
        foreach (string layer in Layers) choice.AddItem(layer);
        choice.Select(0); panel.AddChild(choice);
        SpinBox Number(string name, double value, double min, double max, double step)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = name, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var box = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = value, CustomMinimumSize = new Vector2(120, 0) };
            row.AddChild(box); panel.AddChild(row); return box;
        }
        Vector3 Center() => GodotObject.IsInstanceValid(canvas.camera) && canvas.camera.IsInsideTree() && runtime.IsInsideTree()
            ? runtime.ToLocal(canvas.camera.GlobalPosition) : Vector3.Zero;
        var span = Number("Width and depth (m)", 100, 1, 100000, 1);
        var altitude = Number("Local altitude (m)", Center().Y, -100000, 100000, .25);
        var refresh = new Button { Text = "Sample current preview time" }; panel.AddChild(refresh);
        var map = new TextureRect { CustomMinimumSize = new Vector2(340, 340), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, TextureFilter = CanvasItem.TextureFilterEnum.Nearest };
        panel.AddChild(map);
        var report = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        panel.AddChild(report);
        void Sample()
        {
            if (!GodotObject.IsInstanceValid(runtime) || !GodotObject.IsInstanceValid(document) ||
                document.Get("climate").As<EnvironmentClimate>() is not { } climate) return;
            var center = Center(); center.Y = (float)altitude.Value;
            double time = runtime.preview_time;
            int layer = choice.Selected;
            ulong started = Time.GetTicksUsec();
            float[] values = Slice(climate, center, time, (float)span.Value, layer);
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            var rgba = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
            {
                float value = values[i]; lo = Math.Min(lo, value); hi = Math.Max(hi, value);
                float normalized = layer == 4 ? (value + 30) / 80 : layer == 6 ? value / 50 : layer==13?value/360:layer==14?value/4:value;
                var color = layer==13?Color.FromHsv(normalized,.8f,.9f):new Color(.05f, .11f, .25f).Lerp(new Color(.25f, .85f, .95f), Math.Clamp(normalized * 2, 0, 1))
                    .Lerp(new Color(1, .58f, .16f), Math.Clamp(normalized * 2 - 1, 0, 1));
                rgba[i * 4] = (byte)(color.R * 255); rgba[i * 4 + 1] = (byte)(color.G * 255);
                rgba[i * 4 + 2] = (byte)(color.B * 255); rgba[i * 4 + 3] = 255;
            }
            using var image = Image.CreateFromData(Side, Side, false, Image.Format.Rgba8, rgba);
            map.Texture = ImageTexture.CreateFromImage(image);
            double ms = (Time.GetTicksUsec() - started) / 1000.0;
            string scale = layer == 4 ? "-30…50 °C" : layer == 6 ? "0…50 m/s" : layer==13?"0…360° (cyclic hue)":layer==14?"0…4 (spring to winter)":"0…1";
            string caveat = layer is >=8 and <=11 ? "\nAnalytic slice: authored shelters are included; mesh/physics occlusion is not sampled." : "";
            var history = runtime.AccumulationHistory;
            string baked = climate.surface_bake == null ? "none" : climate.surface_bake.Valid(climate.surface_signature()) ? "valid" : "stale (live fallback)";
            var metrics=runtime.WeatherMetrics;
            report.Text = $"{Layers[layer]} • t={time:F2} s • scale {scale} (dark → warm)\nMin {lo:F3} | center {values[values.Length / 2]:F3} | max {hi:F3}\n" +
                $"{Side * Side} samples, {ms:F1} ms. Runtime history: {history.IntervalCount} intervals, {history.CachedPositionCount} cached locations, {history.BakedHits} bake hits. Resource bake: {baked}." + caveat +
                $"\nLast runtime CPU update: {metrics.TotalMs:F2} ms (fields/wind {metrics.FieldMs:F2}, surfaces {metrics.SurfaceMs:F2}, particles {metrics.ParticleMs:F2}). "+
                $"{metrics.Visible}/{metrics.Capacity} active particle slots; {metrics.Regions} regions; viewport engine FPS {Engine.GetFramesPerSecond():F1}. "+
                $"Saved bake {climate.surface_bake?.EstimatedBytes??0:N0} bytes. CPU timings exclude GPU rendering and frame presentation.";
        }
        refresh.Pressed += Sample;
        choice.ItemSelected += _ => Sample();
        dialog.Confirmed += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
        Sample();
    }
}
