using Godot;
using System;
using System.Linq;
using System.Threading;

internal static class FootageShotCuts
{
    internal static bool SameShot(double[] cuts, double first, double second)
    {
        if (!double.IsFinite(first) || !double.IsFinite(second)) return false;
        double start = Math.Min(first, second), end = Math.Max(first, second);
        foreach (double cut in cuts)
            if (double.IsFinite(cut) && cut > 0 && cut > start && cut <= end) return false;
        return true;
    }

    internal static (double Start, double End) Bounds(double[] cuts, double time)
    {
        double start = double.NegativeInfinity, end = double.PositiveInfinity;
        foreach (double cut in cuts)
        {
            if (!double.IsFinite(cut) || cut <= 0) continue;
            if (cut <= time) start = Math.Max(start, cut);
            else end = Math.Min(end, cut);
        }
        return (start, end);
    }

    internal static void Edit(Node parent, double time, double duration, double[] existing, Action<double[]> apply,
        string footage = "", double frameRate = 24)
    {
        var cuts = existing.Where(cut => double.IsFinite(cut) && cut > 0).Distinct().OrderBy(cut => cut).ToList();
        var dialog = new ConfirmationDialog { Title = "Shot cuts", OkButtonText = "Apply" };
        parent.AddChild(dialog);
        var controls = new VBoxContainer { CustomMinimumSize = new Vector2(375, 0) };
        dialog.AddChild(controls);
        var list = new ItemList { CustomMinimumSize = new Vector2(0, 150) };
        controls.AddChild(list);
        var row = new HBoxContainer();
        controls.AddChild(row);
        double limit = double.IsFinite(duration) && duration > 0 ? duration : 86400;
        var timestamp = new SpinBox { MinValue = 0, MaxValue = limit, Step = .000001, Suffix = " s",
            Value = Math.Clamp(double.IsFinite(time) ? time : 0, 0, limit), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddChild(timestamp);
        var add = new Button { Text = "Add cut" };
        row.AddChild(add);
        var remove = new Button { Text = "Remove", Disabled = true };
        row.AddChild(remove);
        var detector = ActorVideo.executable("ffmpeg");
        var scanRow = new HBoxContainer { Visible = footage.Length > 0 && detector.Length > 0 && duration > 0 };
        controls.AddChild(scanRow);
        var detect = new Button { Text = "Suggest cuts", TooltipText = "Scan the footage at reduced resolution. Review the suggested times before applying." };
        scanRow.AddChild(detect);
        var sensitivity = new SpinBox { MinValue = .2, MaxValue = .85, Step = .05, Value = .65,
            TooltipText = "Cut sensitivity. Higher values allow smaller differences." };
        scanRow.AddChild(sensitivity);
        var status = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scanRow.AddChild(status);
        CancellationTokenSource? scan = null;

        void Refresh(int select = -1)
        {
            list.Clear();
            foreach (double cut in cuts) list.AddItem(cut.ToString("0.000###") + " s");
            if (select >= 0 && select < cuts.Count) list.Select(select);
            remove.Disabled = list.GetSelectedItems().Length == 0;
        }
        add.Pressed += () =>
        {
            double value = timestamp.Value;
            if (value <= 0 || value >= limit || cuts.Any(cut => Math.Abs(cut - value) <= .000001)) return;
            int index = cuts.BinarySearch(value);
            cuts.Insert(~index, value);
            Refresh(~index);
        };
        list.ItemSelected += _ => remove.Disabled = false;
        remove.Pressed += () =>
        {
            var selected = list.GetSelectedItems();
            if (selected.Length == 0 || selected[0] >= cuts.Count) return;
            cuts.RemoveAt(selected[0]);
            Refresh(Math.Min(selected[0], cuts.Count - 1));
        };
        detect.Pressed += async () =>
        {
            if (scan != null)
            {
                scan.Cancel();
                return;
            }
            using var operation = new CancellationTokenSource();
            scan = operation;
            detect.Text = "Stop scan";
            status.Text = "Scanning…";
            dialog.GetOkButton().Disabled = true;
            try
            {
                var candidates = await FootageShotDetection.Scan(detector, ProjectSettings.GlobalizePath(footage),
                    duration, frameRate, (float)sensitivity.Value, operation.Token);
                if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion()) return;
                int added = 0;
                foreach (double candidate in candidates)
                {
                    if (candidate <= 0 || candidate >= limit || cuts.Any(cut => Math.Abs(cut - candidate) < .001)) continue;
                    cuts.Insert(~cuts.BinarySearch(candidate), candidate);
                    added++;
                }
                Refresh();
                status.Text = added == 1 ? "1 suggestion" : $"{added} suggestions";
            }
            catch (OperationCanceledException)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) status.Text = "Scan stopped";
            }
            catch (Exception error)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                {
                    status.Text = "Scan failed";
                    status.TooltipText = error.Message;
                }
            }
            finally
            {
                scan = null;
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                {
                    detect.Text = "Suggest cuts";
                    dialog.GetOkButton().Disabled = false;
                }
            }
        };
        dialog.TreeExiting += () => scan?.Cancel();
        dialog.Confirmed += () =>
        {
            if (!cuts.SequenceEqual(existing)) apply(cuts.ToArray());
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        Refresh();
        dialog.PopupCentered();
    }
}
