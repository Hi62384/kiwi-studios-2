using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    private static string Warnings(KiwiTimelinePhysics owner)=>string.Join(" · ",owner._warnings);
    private static void Status(KiwiTimelinePhysics owner,string text){owner.status=text;owner.EmitSignal("status_changed",text);}
    public void evaluate(KiwiTimelinePhysics owner,RefCounted model,Settings runtimes,double time,int budget)
    {
        owner._model=model;owner._runtimes=runtimes;bool geometry=false;foreach(var value in model.Get("actors").AsGodotArray())if(_settings.configured(value.As<Resource>())){geometry=true;break;}foreach(var value in runtimes.Values){var node=value.AsGodotObject();if(!GodotObject.IsInstanceValid(node))continue;if(node.HasMethod("physics_geometry_error")){string error=node.Call("physics_geometry_error").AsString();if(error.Length>0){owner.pending=false;Status(owner,"Environment geometry failed: "+error);return;}}if(node.HasMethod("physics_geometry_ready")&&!node.Call("physics_geometry_ready",geometry).AsBool()){owner.pending=true;Status(owner,"Preparing environment geometry");return;}}
        if(owner.dirty){string signature=_settings.fingerprint(model);if(signature!=owner.signature)setup(owner,model,runtimes,signature);owner.dirty=false;}if(owner.prototypes.Count==0){owner.pending=false;Status(owner,Warnings(owner));return;}double origin = owner.origin, rate = owner.rate, exact = Math.Max(0, (time - origin) * rate);
        if (!double.IsFinite(time) || !double.IsFinite(exact) || !double.IsFinite(rate) || rate <= 0 || exact > int.MaxValue - 1)
        {
            owner.pending = false;
            Status(owner, "Physics seek is outside the supported timeline range.");
            return;
        }
        double nearest = Math.Round(exact);
        if (Math.Abs(exact - nearest) < 1e-7) exact = nearest;
        long target = (long)Math.Floor(exact);
        double fraction = exact - target;
        bool fractional = fraction > 1e-7;
        long goal = target + (fractional ? 1 : 0);
        long step = owner.step;
        owner.requested_time = time;
        // A fractional sample keeps both enclosing fixed steps. Scrubbing
        // within that same interval must not replay the whole checkpoint.
        bool bracket = fractional && step == goal && owner._floor_step == target;
        if (step > target && !bracket)
        {
            if (owner._floor_step == target && step == target + 1)
            {
                owner.states = snapshot(owner._floor_states);
                step = target;
            }
            else
            {
                long checkpoint = 0;
                var checkpoints = owner.checkpoints;
                foreach (var key in checkpoints.Keys)
                {
                    long index = key.AsInt64();
                    if (index <= target) checkpoint = Math.Max(checkpoint, index);
                }
                owner.states = snapshot(checkpoints[checkpoint].AsGodotDictionary());
                step = checkpoint;
            }
            owner.step = (int)step;
            owner._floor_step = -1;
            owner._floor_states.Clear();
        }
        if (fractional && step == target && owner._floor_step != target)
        {
            owner._floor_states = snapshot(owner.states);
            owner._floor_step = (int)target;
        }
        int count = 0;
        ulong deadline = Godot.Time.GetTicksUsec() + 12000;
        while (step < goal && count < budget && (count == 0 || Godot.Time.GetTicksUsec() < deadline))
        {
            this.step(owner, origin + (step + 1) / rate, 1 / rate);
            step++; owner.step = (int)step; count++; owner.steps_taken++;
            cache(owner);
            if (fractional && step == target)
            {
                owner._floor_states = snapshot(owner.states);
                owner._floor_step = (int)target;
            }
        }
        bool pending = step < goal;
        owner.pending = pending;
        if (!pending)
        {
            var display = snapshot(owner.states);
            owner.display_states = display;
            if (fractional && owner._floor_step == target)
            {
                var floor = owner._floor_states;
                foreach (var id in display.Keys)
                {
                    using var value = display[id].AsGodotDictionary();
                    using var left = floor[id].AsGodotDictionary();
                    using var right = owner.states[id].AsGodotDictionary();
                    value["pose"] = left["pose"].AsTransform3D().InterpolateWith(right["pose"].AsTransform3D(), (float)fraction);
                    interpolate_points(value, left, right, fraction);
                    using var bones = value["bones"].AsGodotDictionary();
                    using var previous = left["bones"].AsGodotDictionary();
                    foreach (var bone in bones.Keys)
                        if (previous.TryGetValue(bone, out var initial))
                        {
                            using var current = bones[bone].AsGodotDictionary();
                            using var initialState = initial.AsGodotDictionary();
                            current["pose"] = initialState["pose"].AsTransform3D().InterpolateWith(current["pose"].AsTransform3D(), (float)fraction);
                        }
                }
            }
            else
            {
                owner._floor_states.Clear();
                owner._floor_step = -1;
            }
            owner._applied_time = time;
            owner.base_display_states = snapshot(display);
        }
        Status(owner,pending?"Preparing physics "+(origin+step/rate).ToString("F2",System.Globalization.CultureInfo.InvariantCulture)+" / "+time.ToString("F2",System.Globalization.CultureInfo.InvariantCulture)+" s":Warnings(owner));apply(owner,time);
    }
}
