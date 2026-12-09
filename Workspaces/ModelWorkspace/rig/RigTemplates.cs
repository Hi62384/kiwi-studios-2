using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class RigTemplates : RefCounted
{
    public static readonly System.Collections.Generic.Dictionary<string,string[]> Categories=new()
    {
        ["Humanoid"]=new[]{"Humanoid","Simple humanoid","Humanoid with fingers and toes"},["Animals"]=new[]{"Quadruped","Bird","Fish","Snake","Insect","Spider"},
        ["Flexible"]=new[]{"Tail","Tentacle","Flexible chain","Branch","Long neck"},["Mechanical"]=new[]{"Hinged arm","Rotating shaft","Slider","Robot arm","Rigid assembly"}
    };
    private readonly RigMath _math = new();
    public Resource create(string kind, Aabb bounds, int count)
    {
        var rig = new KiwiModelComponent();
        rig.Set("id",Guid.NewGuid().ToString("N")); rig.Set("title",kind+" Rig"); rig.Set("is_skeleton",true);
        Vector3 dimensions=bounds.Size.Abs(), center=bounds.GetCenter();
        if(!dimensions.IsFinite()||!center.IsFinite()){dimensions=Vector3.One*.1f;center=Vector3.Zero;}
        float largest=Math.Max(dimensions.X,Math.Max(dimensions.Y,dimensions.Z));
        if(!float.IsFinite(largest)||largest<=0)largest=.1f;
        // Give flat meshes enough thickness for a usable template without
        // imposing a fixed world-unit minimum on a tiny model.
        dimensions=dimensions.Max(Vector3.One*Math.Max(float.Epsilon,largest*.02f));
        Vector3 P(float x,float y,float z)=>center+new Vector3(x,y,z)*dimensions;
        int Add(Vector3 head,Vector3 end,int parent,string title)
        {
            int index=_math.add_bone(rig,head,end,parent,title);
            // Template joints carry a stable semantic identity from creation.
            // This survives later renaming and lets automatic pose transfer
            // pair generated rigs even if their hierarchy differs (for
            // example, a longer spine or added fingers). Keep the role names
            // scoped so they cannot accidentally collide with authored roles.
            var bones=rig.Get("bones").AsGodotArray();
            if((uint)index<(uint)bones.Count)
            {
                var bone=bones[index].AsGodotDictionary();
                string role=title.Trim().ToLowerInvariant().Replace(' ','_');
                if(role.Length>0)bone["semantic_role"]="template:"+role;
                // A mechanical template expresses intent: separate components
                // should stay rigid, not bend between nearby links. Store the
                // hint on the bone so presets and duplicated links retain it.
                if(kind is "Hinged arm" or "Robot arm" or "Rotating shaft" or "Slider" or "Rigid assembly")
                    bone["metadata"].AsGodotDictionary()["automatic_rigid"]=true;
            }
            return index;
        }
        bool digits = kind == "Humanoid with fingers and toes";
        if(kind is "Humanoid" or "Simple humanoid" || digits)
        {
            int pelvis=Add(P(0,-.12f,0),P(0,.08f,0),-1,"pelvis");
            int spine=Add(P(0,.08f,0),P(0,.30f,0),pelvis,"spine");
            int neck=Add(P(0,.30f,0),P(0,.37f,0),spine,"neck");
            Add(P(0,.37f,0),P(0,.49f,0),neck,"head");
            foreach(float side in new[]{-1f,1f})
            {
                string suffix=side<0?"_L":"_R";
                int arm=Add(P(side*.10f,.29f,0),P(side*.30f,.23f,0),spine,"upper_arm"+suffix);
                int forearm=Add(P(side*.30f,.23f,0),P(side*.44f,.17f,0),arm,"forearm"+suffix);
                if (kind != "Simple humanoid")
                {
                    int hand = Add(P(side*.44f,.17f,0), P(side*(digits ? .455f : .49f),.15f,0), forearm, "hand"+suffix);
                    if (digits)
                    {
                        string[] fingers = ["thumb", "index", "middle", "ring", "little"];
                        for (int finger = 0; finger < fingers.Length; finger++)
                        {
                            int segments = finger == 0 ? 2 : 3;
                            float z = (finger - 2) * .018f;
                            float length = finger switch { 0 => .022f, 2 => .043f, 4 => .028f, _ => .036f };
                            var start = P(side * (finger == 0 ? .449f : .455f), .15f, z);
                            var end = P(side * (.455f + length), .145f, z * 1.2f);
                            int parent = hand;
                            for (int index = 0; index < segments; index++)
                                parent = Add(start.Lerp(end, (float)index / segments), start.Lerp(end, (float)(index + 1) / segments),
                                    parent, $"{fingers[finger]}_{index + 1}{suffix}");
                        }
                    }
                }
                int thigh=Add(P(side*.09f,-.10f,0),P(side*.11f,-.29f,.01f),pelvis,"thigh"+suffix);
                int shin=Add(P(side*.11f,-.29f,.01f),P(side*.12f,-.46f,0),thigh,"shin"+suffix);
                if (kind != "Simple humanoid")
                {
                    int foot = Add(P(side*.12f,-.46f,0),P(side*.12f,-.48f,-.13f),shin,"foot"+suffix);
                    if (digits)
                        for (int toe = 0; toe < 5; toe++)
                        {
                            float x = side * (.10f + toe * .01f);
                            Add(P(x,-.48f,-.13f), P(x,-.48f,-.20f + toe * .008f), foot, $"toe_{toe + 1}{suffix}");
                        }
                }
            }
        }
        else if(kind is "Quadruped" or "Bird" or "Insect" or "Spider")
        {
            int torso=Add(P(0,0,.3f),P(0,0,-.25f),-1,"body"), head=Add(P(0,0,-.25f),P(0,.12f,-.45f),torso,"head");
            if(kind=="Quadruped") Add(P(0,0,.3f),P(0,.1f,.49f),torso,"tail");
            int pairs=kind=="Spider"?4:kind=="Insect"?3:kind=="Bird"?1:2;
            bool spread=kind is "Spider" or "Insect";
            for(int i=0;i<pairs;i++) foreach(float side in new[]{-1f,1f})
            {
                float z=kind=="Bird"?.05f:Mathf.Lerp(-.25f,.25f,(float)i/Math.Max(1,pairs-1)); string suffix="_"+i+(side<0?"_L":"_R");
                if(kind=="Bird")
                {
                    int thigh=Add(P(side*.055f,0,z),P(side*.065f,-.25f,z),torso,"leg_upper"+suffix);
                    int shin=Add(P(side*.065f,-.25f,z),P(side*.075f,-.40f,z-.025f),thigh,"leg_lower"+suffix);
                    Add(P(side*.075f,-.40f,z-.025f),P(side*.075f,-.40f,z-.12f),shin,"foot"+suffix);
                    continue;
                }
                int upper=Add(P(side*.08f,0,z),P(side*.28f,spread?.05f:-.22f,z),torso,"limb"+suffix);
                if (kind is "Spider" or "Insect")
                {
                    int segments = Math.Clamp(count, 1, 12);
                    float reach = Math.Clamp(.46f + (segments - 4) * .045f, .32f, .82f);
                    Vector3 knee = P(side*.28f,.05f,z);
                    Vector3 tip = P(side*reach,-.47f,z-.04f);
                    int parent = upper;
                    for (int segment = 0; segment < segments; segment++)
                        parent = Add(knee.Lerp(tip,(float)segment/segments),
                            knee.Lerp(tip,(float)(segment+1)/segments),parent,
                            $"limb_segment_{segment+1}{suffix}");
                }
                else
                {
                    var bones=rig.Get("bones").AsGodotArray();
                    Add(_math.tail(bones[upper].AsGodotDictionary(),_math.globals(bones,false)[upper]),P(side*.46f,-.47f,z-.04f),upper,"tip"+suffix);
                }
            }
            if(kind=="Bird") foreach(float side in new[]{-1f,1f})
            {
                string suffix=side<0?"_L":"_R";
                int upper=Add(P(side*.1f,0,-.1f),P(side*.30f,.10f,-.04f),torso,"upper_wing"+suffix);
                int lower=Add(P(side*.30f,.10f,-.04f),P(side*.49f,.15f,.02f),upper,"lower_wing"+suffix);
                Add(P(side*.49f,.15f,.02f),P(side*.61f,.05f,.13f),lower,"wing_tip"+suffix);
            }
            if(kind=="Bird")
            {
                int tail=Add(P(0,0,.18f),P(0,.02f,.36f),torso,"tail");
                for(int feather=-2;feather<=2;feather++)
                    Add(P(0,.02f,.36f),P(feather*.035f,.035f,.50f),tail,$"tail_feather_{feather+3}");
            }
        }
        else if(kind=="Snake")
        {
            // Keep the spine as a connected, editable chain while giving the
            // template a slight S-shaped rest pose. This makes the template
            // useful immediately and leaves animation free to straighten it.
            int segments=Math.Clamp(count,4,64);
            Vector3 Point(float t)=>P(.075f*Mathf.Sin(t*Mathf.Tau),.035f*Mathf.Sin(t*Mathf.Tau*2),-.36f+.82f*t);
            int parent=Add(P(0,0,-.49f),Point(0),-1,"head");
            for(int index=0;index<segments;index++)
            {
                float from=(float)index/segments,to=(float)(index+1)/segments;
                string name=index==segments-1?"tail":$"spine_{index+1:00}";
                parent=Add(Point(from),Point(to),parent,name);
            }
        }
        else if(kind is "Tail" or "Tentacle")
        {
            int segments=Math.Clamp(count,2,32);
            bool tentacle=kind=="Tentacle";
            Vector3 baseStart=tentacle?P(0,-.49f,0):P(0,0,-.46f);
            Vector3 baseEnd=tentacle?P(0,-.30f,0):P(0,0,-.24f);
            int parent=Add(baseStart,baseEnd,-1,tentacle?"base":"root");
            Vector3 Curve(float t)
            {
                if(tentacle)
                    return P(.065f*Mathf.Sin(t*Mathf.Tau),-.30f+.78f*t,.04f*Mathf.Sin(t*Mathf.Tau*1.5f));
                return P(.06f*Mathf.Sin(t*Mathf.Tau),.035f*Mathf.Sin(t*Mathf.Pi),-.24f+.72f*t);
            }
            for(int index=0;index<segments;index++)
            {
                float from=(float)index/segments,to=(float)(index+1)/segments;
                parent=Add(Curve(from),Curve(to),parent,$"{(tentacle?"tentacle":"tail")}_{index+1:00}");
            }
        }
        else if (kind == "Fish")
        {
            // A fish needs an articulated swimming spine as well as independently
            // editable fins. The head faces -Z, consistent with the animal rigs.
            int segments = Math.Clamp(count, 2, 64);
            Vector3 nose = P(0, 0, -.45f), tail = P(0, 0, .42f);
            var spine = new int[segments];
            int parent = -1;
            for (int i = 0; i < segments; i++)
            {
                spine[i] = Add(nose.Lerp(tail, (float)i / segments), nose.Lerp(tail, (float)(i + 1) / segments),
                    parent, i == 0 ? "body" : $"spine_{i:00}");
                parent = spine[i];
            }
            int middle = spine[Math.Min(segments - 1, segments / 3)];
            foreach (float side in new[] { -1f, 1f })
            {
                string suffix = side < 0 ? "_L" : "_R";
                Add(P(side * .08f, -.05f, -.12f), P(side * .43f, -.17f, .05f), middle, "pectoral_fin" + suffix);
                Add(tail, P(side * .28f, 0, .49f), spine[^1], "tail_fin" + suffix);
            }
            Add(P(0, .08f, 0), P(0, .46f, .1f), middle, "dorsal_fin");
            Add(P(0, -.08f, .15f), P(0, -.35f, .27f), spine[^1], "anal_fin");
        }
        else if(kind=="Long neck")
        {
            Vector3 neckBase=P(0,.05f,.04f),neckTip=P(0,.43f,-.16f);
            int body=Add(P(0,-.24f,.08f),neckBase,-1,"body");
            int segments=Math.Clamp(count,2,24),parent=body;
            Vector3 Neck(float t)=>neckBase.Lerp(neckTip,t)+new Vector3(.025f*Mathf.Sin(t*Mathf.Pi),.015f*Mathf.Sin(t*Mathf.Pi),0)*dimensions;
            for(int index=0;index<segments;index++)
            {
                float from=(float)index/segments,to=(float)(index+1)/segments;
                parent=Add(Neck(from),Neck(to),parent,$"neck_{index+1:00}");
            }
            Add(neckTip,P(0,.50f,-.23f),parent,"head");
        }
        else if(kind=="Branch")
        {
            int axis=(int)dimensions.MaxAxisIndex();Vector3 along=Vector3.Zero;along[axis]=1;
            // Side-labelled bones must reflect across the editor's default X
            // symmetry plane, regardless of the trunk's dominant axis.
            // For an X-aligned trunk, paired branches sit at reflected trunk
            // stations and bend in the same transverse direction.
            Vector3 lateral=axis==0?Vector3.Forward:Vector3.Right;
            Vector3 depth=along.Cross(lateral).Normalized();
            Vector3 start=center-along*dimensions[axis]*.48f,end=center+along*dimensions[axis]*.48f;
            int segments=Math.Clamp(count,3,32),parent=-1;var trunk=new int[segments];
            for(int index=0;index<segments;index++)
                trunk[index]=parent=Add(start.Lerp(end,(float)index/segments),start.Lerp(end,(float)(index+1)/segments),parent,$"trunk_{index+1:00}");
            float branchLength=Math.Max(largest*.025f,Math.Min(dimensions[axis]*.16f,
                Math.Max(dimensions[(axis+1)%3],dimensions[(axis+2)%3])*.30f));
            int branch=0;
            for(int index=1;index<segments-1;index+=2)
            {
                int reflectedStation=segments-index-2;
                // Skip only if the reflected station was itself visited by
                // this odd-index sequence. For short or odd-length trunks it
                // may be an unvisited even station (including station zero).
                if(axis==0&&index>reflectedStation&&reflectedStation>=1&&(reflectedStation&1)==1)continue;
                // An X-aligned trunk has mirrored stations on opposite
                // halves. Give each station both transverse directions so
                // pairing the stations does not leave one side bare.
                foreach(float transverse in axis==0?new[]{-1f,1f}:new[]{1f})
                {
                    branch++;
                    foreach(float side in new[]{-1f,1f})
                    {
                        int station=axis==0&&side>0?segments-index-2:index;
                        float t=(float)(station+1)/segments;Vector3 anchor=start.Lerp(end,t);
                        Vector3 direction=lateral*(axis==0?transverse:side);
                        Vector3 axial=along*(axis==0?side:1);
                        Vector3 elbow=anchor+direction*branchLength*.62f+axial*branchLength*.20f;
                        int first=Add(anchor,elbow,trunk[station],$"branch_{branch:00}_root_{(side<0?"L":"R")}");
                        Vector3 tip=elbow+direction*branchLength*.38f+axial*branchLength*.16f+depth*branchLength*.10f;
                        int child=Add(elbow,tip,first,$"branch_{branch:00}_tip_{(side<0?"L":"R")}");
                        if(index+2<segments-1)
                        {
                            Vector3 fork=tip+depth*branchLength*.30f+axial*branchLength*.12f;
                            Add(tip,fork,child,$"branch_{branch:00}_fork_{(side<0?"L":"R")}");
                        }
                    }
                }
            }
        }
        else if(kind is "Hinged arm" or "Robot arm")
        {
            Vector3 shoulder=P(-.42f,0,0),elbow=P(-.06f,0,0),wrist=P(.25f,.20f,0);
            int upper=Add(shoulder,elbow,-1,kind=="Robot arm"?"shoulder_link":"upper_link");
            int lower=Add(elbow,wrist,upper,kind=="Robot arm"?"elbow_link":"lower_link");
            if(kind=="Robot arm")Add(wrist,P(.43f,.12f,.06f),lower,"tool_link");
        }
        else
        {
            int axis=(int)dimensions.MaxAxisIndex(); Vector3 start=center,end=center;
            start[axis]-=dimensions[axis]*.48f; end[axis]+=dimensions[axis]*.48f;
            count=kind is "Rotating shaft" or "Slider"?1:kind=="Hinged arm"?2:kind=="Robot arm"?3:Math.Clamp(count,1,64);
            int parent=-1;
            for(int i=0;i<count;i++) parent=Add(start.Lerp(end,(float)i/count),start.Lerp(end,(float)(i+1)/count),parent,$"joint_{i:00}");
        }
        _math.ensure(rig);
        var result=rig.Get("bones").AsGodotArray();
        foreach(Variant value in result)
        {
            Settings bone=value.AsGodotDictionary(); string name=bone["name"].AsString(); if(!name.EndsWith("_L",StringComparison.Ordinal)) continue;
            foreach(Variant otherValue in result)
            {
                Settings other=otherValue.AsGodotDictionary(); if(other["name"].AsString()!=name[..^2]+"_R") continue;
                bone["mirror_id"]=other["id"]; other["mirror_id"]=bone["id"];
            }
        }
        return rig;
    }
}
