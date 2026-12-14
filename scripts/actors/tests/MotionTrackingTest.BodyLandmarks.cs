using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private async Task VerifyBodyLandmarks(MotionTrackingWorkspace workspace, string model)
    {
        var buttons = workspace.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
        void Press(string title) => buttons.Single(button => button.Text == title).EmitSignal(Button.SignalName.Pressed);
        var stop = buttons.Single(button => button.Text == "Stop");
        int previous = workspace.document.tracks.Count;
        async Task Track(bool pickModel,bool backwards=false)
        {
            Press("Body landmarks…");
            var dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(item => item.Title == "Body landmarks" && !item.IsQueuedForDeletion());
            if (pickModel)
            {
                dialog.FindChildren("*", "Button", true, false).OfType<Button>().Single(item => item.Text.StartsWith("Choose MoveNet"))
                    .EmitSignal(Button.SignalName.Pressed);
                var picker = dialog.GetChildren().OfType<FileDialog>().Single();
                picker.Hide();
                picker.EmitSignal(FileDialog.SignalName.FileSelected, model);
            }
            if(backwards)dialog.FindChildren("*","OptionButton",true,false).OfType<OptionButton>()
                .Single(item=>item.ItemCount==2&&item.GetItemText(1)=="Backward from playhead").Select(1);
            dialog.Hide();
            dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
            ulong deadline = Time.GetTicksMsec() + 15000;
            while (!stop.Disabled && Time.GetTicksMsec() < deadline) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await Track(true);
        var joints = workspace.document.tracks.Where(track => track.ContainsKey("body_group")).ToArray();
        Check(joints.Length == 17 && joints.All(track => track["exclude_camera"].AsBool()) &&
            joints.Select(track => track["body_group"].AsString()).Distinct().Count() == 1,
            "Local MoveNet-style inference creates one editable 17-point subject excluded from the camera solve");
        if (joints.Length != 17) return;
        var nose = MotionTrackingWorkspace.ReadSamples(joints[0]);
        var rightWrist = MotionTrackingWorkspace.ReadSamples(joints[10]);
        Check(nose.Count > 1 && Math.Abs(nose[1].Time - 1.0 / 12) < .001 &&
            nose[0].Point.DistanceTo(new Vector2(.2f, 1f / 6)) < .005f && rightWrist.All(sample => sample.Lost),
            "Body landmarks retain source presentation times, correct letterboxing and mark low-confidence joints lost");
        var canvas = workspace.FindChildren("*", "Control", true, false).OfType<MotionTrackCanvas>().Single();
        Check(canvas.Skeleton.Length > 10 && canvas.Skeleton.Length < FootageBodyLandmarks.Bones.Length,
            "The editor draws bone connections where both landmarks are reliable");
        var correction = new Vector2(.3f, .31f);
        Press("Correct point");
        workspace.ClickPoint(correction);
        workspace.document.cursor=nose[^1].Time;
        await Track(false,true);
        var corrected = MotionTrackingWorkspace.ReadSamples(workspace.document.tracks.First(track => track["id"].AsString() == workspace.document.selected_track));
        Check(workspace.document.tracks.Count == previous + 17 &&
            corrected.Any(sample => sample.Manual && sample.Point.IsEqualApprox(correction)),
            "Backward updating preserves hand-corrected frames and point IDs");
        Press("Undo");
        Press("Undo");
        Press("Undo");
        Check(workspace.document.tracks.Count == previous, "One undo removes the original generated set of point tracks");

        const int width = 80, height = 60;
        byte[] rgb = new byte[width * height * 3];
        var boxes = new Rect2?[] { new Rect2(.1f, .1f, .5f, .5f), null, new Rect2(.25f, .1f, .5f, .5f) };
        var frames = new[] { new FootageTrackingDecode.TimedPixels(0, rgb),
            new FootageTrackingDecode.TimedPixels(.1, rgb), new FootageTrackingDecode.TimedPixels(.2, rgb) };
        var tracked = FootageBodyLandmarks.Analyze(model, frames, width, height, boxes[0]!.Value, .35f, default, boxes)[0];
        Check(!tracked[0].Lost && tracked[1].Lost && !tracked[2].Lost &&
            Math.Abs(tracked[2].Point.X - tracked[0].Point.X - .15f) < .001f,
            "Body landmarks follow a moving crop, retain missing frames, and reacquire the subject");
    }

    private async Task VerifyFaceLandmarks(string footage, string folder, string model)
    {
        var workspace = new MotionTrackingWorkspace();
        AddChild(workspace);
        string saved = folder.PathJoin("Face-tracking-fixture.tres");
        try
        {
            if (!workspace.SetFootage(footage)) throw new InvalidOperationException("Face fixture could not open its footage.");
            workspace.SetObjectRegion(new Rect2(.2f, .25f, .3f, .5f));
            var face = workspace.document.ObjectTrack()!;
            void Projection(double time, bool valid, double x) => face.samples.Add(new Godot.Collections.Dictionary
            {
                ["time"] = time, ["valid"] = valid, ["matrix"] = new[] { 1d, 0, x, 0, 1, 0, 0, 0, 1 }
            });
            Projection(0, true, 0);
            Projection(.083, false, 0);
            Projection(.167, true, .1);
            var buttons = workspace.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
            void Press(string title) => buttons.Single(button => button.Text == title).EmitSignal(Button.SignalName.Pressed);
            Press("Face landmarks…");
            var dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(item => item.Title == "Face landmarks");
            dialog.FindChildren("*", "Button", true, false).OfType<Button>().Single(item => item.Text.StartsWith("Choose OpenVINO"))
                .EmitSignal(Button.SignalName.Pressed);
            var picker = dialog.GetChildren().OfType<FileDialog>().Single();
            picker.Hide();
            picker.EmitSignal(FileDialog.SignalName.FileSelected, model);
            string headModel = System.Environment.GetEnvironmentVariable("KIWI_TEST_HEAD_MODEL") ?? "";
            if (headModel.Length > 0)
            {
                dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                    .Single(item => item.Text.StartsWith("Choose head-pose model")).EmitSignal(Button.SignalName.Pressed);
                var headPicker = dialog.GetChildren().OfType<FileDialog>().Single(window => !window.IsQueuedForDeletion());
                headPicker.Hide();
                headPicker.EmitSignal(FileDialog.SignalName.FileSelected, headModel);
            }
            dialog.Hide();
            dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
            var stop = buttons.Single(button => button.Text == "Stop");
            ulong deadline = Time.GetTicksMsec() + 15000;
            while (!stop.Disabled && Time.GetTicksMsec() < deadline) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var landmarks = workspace.document.tracks.Where(track => track.ContainsKey("face_group")).ToArray();
            Check(landmarks.Length == 35 && landmarks.All(track => track["exclude_camera"].AsBool()),
                "Local face inference creates 35 independently editable tracks for a selected subject");
            if (landmarks.Length != 35) return;
            var nose = MotionTrackingWorkspace.ReadSamples(landmarks[4]);
            Check(nose.Count >= 3 && nose[1].Lost && !nose[2].Lost &&
                Math.Abs(nose[0].Point.X - .35f) < .005f && Math.Abs(nose[2].Point.X - .45f) < .005f,
                "Facial landmarks follow and reacquire the animated face region while preserving lost frames");
            var canvas = workspace.FindChildren("*", "Control", true, false).OfType<MotionTrackCanvas>().Single();
            Check(canvas.Skeleton.Length == FootageFaceLandmarks.Connections.Length &&
                workspace.FindChildren("*", "Label", true, false).OfType<Label>()
                    .Any(label => label.Text.Contains(headModel.Length > 0 ? "Yaw 22.0°" : "Head roll") && label.Text.Contains("Lip opening")),
                "The canvas draws facial features and reports the available head orientation and lip opening");
            Check(workspace.save_to(saved) == (int)Error.Ok, "The facial tracker saves the editable document");
            using var reopened = ResourceLoader.Load<MotionTrackingDocument>(saved, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened.tracks.Count == 35 && MotionTrackingWorkspace.ReadSamples(reopened.tracks[4]).SequenceEqual(nose),
                "Facial positions and lost states round-trip without loading the model again");
            if (headModel.Length > 0)
            {
                var poses = reopened.tracks[4]["head_pose"].AsGodotArray<Godot.Collections.Dictionary>();
                Check(poses.Count >= 3 && poses[0]["angles"].AsVector3() == new Vector3(22, -11, 7) &&
                    poses[1]["angles"].VariantType == Variant.Type.Nil &&
                    poses[2]["angles"].AsVector3() == new Vector3(22, -11, 7),
                    "Named head-pose outputs persist in yaw, pitch, roll order and leave gaps on lost frames");
                using var json = System.Text.Json.JsonDocument.Parse(MotionTrackingWorkspace.ExportTrackingJson(reopened));
                var group = json.RootElement.GetProperty("face_head_orientation")[0];
                Check(group.GetProperty("space").GetString() == "camera_relative" &&
                    group.GetProperty("samples")[0].GetProperty("yaw_pitch_roll_degrees")[1].GetSingle() == -11,
                    "Tracking JSON exports the measured angles with their camera-relative coordinate space");
                Press("Undo");
                Check(workspace.document.tracks.Count == 0, "Undo removes landmarks and head orientation together");
                Press("Redo");
                Check(workspace.document.tracks.Any(track => track.ContainsKey("head_pose")), "Redo restores the saved relative head orientation");
            }
        }
        finally
        {
            workspace.QueueFree();
            if (Godot.FileAccess.FileExists(saved)) DirAccess.RemoveAbsolute(saved);
        }
    }
}
