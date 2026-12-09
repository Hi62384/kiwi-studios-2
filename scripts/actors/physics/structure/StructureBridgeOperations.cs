using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class StructureBridgeOperations:RefCounted
{
    private readonly PhysicsSettingsOperations _settings=new();private readonly ModelMeshOperations _meshes=new();private readonly DestructionMaterialOperations _materials=new();private readonly ActorDataOperations _data=new();private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;private static ActorData Actor(KiwiTimelinePhysics controller,string id)=>controller.prototypes[id].AsGodotDictionary()["actor"].As<ActorData>();private Settings Values(KiwiTimelinePhysics controller,string id,double time){var actor=Actor(controller,id);return ActorAnimation.sampled_values(actor,controller._local(actor,time));}
    private static readonly string[] EnabledPath = { "structure_enabled" };
    private static bool IsStructureCandidate(ActorData actor) =>
        Get(actor.values, "structure_enabled", false).AsBool() || actor.animation_track(EnabledPath) != null;

    public void reset(KiwiStructureBridge owner){owner.nodes.Clear();owner.islands.Clear();owner.excluded.Clear();owner.edges.Clear();owner.graph_key=0;owner.enabled=false;owner.excluded_time=double.NaN;}
    public GArray exclusions(KiwiStructureBridge owner, KiwiTimelinePhysics controller, string id, double time)
    {
        var excluded = owner.excluded;
        if (owner.excluded_time == time) return Get(excluded, id, new GArray()).AsGodotArray().Duplicate();
        owner.excluded_time = time;
        excluded.Clear();
        foreach (var source in controller.prototypes.Keys)
        {
            var actor = Actor(controller, source.AsString());
            if (!IsStructureCandidate(actor) || !controller.states.ContainsKey(source)) continue;
            double local = controller._local(actor, time);
            using var values = ActorAnimation.sampled_values(actor, local);
            if (!Get(values, "structure_enabled", false).AsBool()) continue;
            var saved = Get(Get(controller.states[source].AsGodotDictionary(), "structural", new Settings()).AsGodotDictionary(), "links", new Settings()).AsGodotDictionary();
            foreach (var entry in Get(values, "structure_connections", new Settings()).AsGodotDictionary())
            {
                var link = entry.Value.AsGodotDictionary();
                string target = Get(link, "target", "").AsString();
                var history = Get(saved, entry.Key.AsString(), new Settings()).AsGodotDictionary();
                double breakAt = Get(link, "break_at", -1).AsDouble();
                if (string.IsNullOrEmpty(target) || !controller.prototypes.ContainsKey(target) ||
                    !Get(link, "exclude_collision", true).AsBool() || !Get(link, "enabled", true).AsBool() ||
                    Get(history, "broken", false).AsBool() || (breakAt >= 0 && local >= breakAt)) continue;
                if (!excluded.ContainsKey(source)) excluded[source] = new GArray();
                if (!excluded.ContainsKey(target)) excluded[target] = new GArray();
                excluded[source].AsGodotArray().Add(target);
                excluded[target].AsGodotArray().Add(source);
            }
        }
        return Get(excluded, id, new GArray()).AsGodotArray().Duplicate();
    }
    public void add_node(KiwiStructureBridge owner,KiwiTimelinePhysics controller,string id,string actorId,Settings state,Settings config,int role,Aabb bounds,double mass,bool locked){var nodes=owner.nodes;if(nodes.Count>=512){controller._warn("Structure: 512-element limit reached; split or simplify the assembly.");return;}var size=bounds.Size*state["pose"].AsTransform3D().Basis.Scale.Abs();double inverse=role!=0||locked?0:1/Math.Max(.001,mass);nodes[id]=new Settings{["id"]=id,["owner"]=actorId,["state"]=state,["mass"]=mass,["inv"]=inverse,["inertia"]=inverse*12/Math.Max(.001,size.LengthSquared()),["config"]=config,["bounds"]=bounds,["fixed"]=role!=0||locked,["before"]=state["pose"],["contact"]=false};}
    public Settings endpoint(KiwiStructureBridge owner,string actorId,Vector3 local){var nodes=owner.nodes;if(nodes.ContainsKey(actorId))return new Settings{["id"]=actorId,["local"]=local};var best=new Settings();double score=double.PositiveInfinity;foreach(var entry in nodes){var node=entry.Value.AsGodotDictionary();if(node["owner"].AsString()!=actorId)continue;var state=node["state"].AsGodotDictionary();var point=local-Get(state,"structure_origin",Vector3.Zero).AsVector3();var bounds=node["bounds"].AsAabb();double distance=point.DistanceSquaredTo(point.Clamp(bounds.Position,bounds.End));if(distance<.0001){var mesh=new ModelMeshOperations.Snapshot(state["mesh"].As<Resource>());for(int face=0;face<mesh.Faces.Length;face++)if(mesh.Normal(face).Dot(point-mesh.Center(face))>.01){distance=double.PositiveInfinity;break;}}if(distance<score&&distance<.0001){score=distance;best=new Settings{["id"]=entry.Key,["local"]=point};}}return best;}
    public void rotate(Settings node, Vector3 delta)
    {
        if (delta.LengthSquared() < 1e-16) return;
        var state = node["state"].AsGodotDictionary();
        var pose = state["pose"].AsTransform3D();
        RotatePose(ref pose, delta);
        state["pose"] = pose;
    }

    private static void RotatePose(ref Transform3D pose, Vector3 delta)
    {
        if (!delta.IsFinite() || !float.IsFinite(delta.LengthSquared()) || delta.LengthSquared() < 1e-16) return;
        pose.Basis = new Basis(new Quaternion(delta.Normalized(), Math.Min(.25f, delta.Length()))) * pose.Basis;
    }

    private sealed class SolverBody
    {
        private readonly Settings _state;
        public Transform3D Pose;
        public readonly double InverseMass;
        public readonly double InverseInertia;

        public SolverBody(Settings node)
        {
            _state = node["state"].AsGodotDictionary();
            Pose = _state["pose"].AsTransform3D();
            InverseMass = node["inv"].AsDouble();
            InverseInertia = node["inertia"].AsDouble();
        }

        public void Publish() => _state["pose"] = Pose;
    }

    private sealed class SolverJoint
    {
        private readonly Settings _edge;
        private readonly SolverBody _a;
        private readonly SolverBody _b;
        private readonly Vector3 _localA;
        private readonly Vector3 _localB;
        private readonly Basis _orientation;
        private readonly Quaternion _rest;
        private readonly int _kind;
        private readonly float _limit;
        private readonly double _length;
        private readonly bool _tensionOnly;
        private readonly double _compliance;
        private readonly double _angularCompliance;
        private readonly bool _valid;
        private readonly Vector2? _hingeTwist;
        private readonly float? _driveAngle;
        private readonly float _driveBudget;
        private Vector3 _linear;
        private Vector3 _angular;
        private float _driveLambda;
        private double _cableLambda;

        public SolverJoint(Settings edge, Settings nodes, Dictionary<string, SolverBody> bodies, double dt)
        {
            _edge = edge;
            SolverBody Resolve(Settings endpoint)
            {
                string id = endpoint["id"].AsString();
                if (!bodies.TryGetValue(id, out var body))
                {
                    body = new SolverBody(nodes[id].AsGodotDictionary());
                    bodies.Add(id, body);
                }
                return body;
            }

            var endpointA = edge["a"].AsGodotDictionary();
            var endpointB = edge["b"].AsGodotDictionary();
            _a = Resolve(endpointA);
            _b = Resolve(endpointB);
            _localA = endpointA["local"].AsVector3();
            _localB = endpointB["local"].AsVector3();
            var link = edge["link"].AsGodotDictionary();
            _kind = Get(link, "type", 0).AsInt32();
            _orientation = Basis.FromEuler(Get(link, "orientation", Vector3.Zero).AsVector3() * (Mathf.Pi / 180));
            if (_kind is 0 or 1 or 2)
                _rest = edge["saved"].AsGodotDictionary()["rest"].AsBasis().GetRotationQuaternion();
            _limit = Get(link, "limit", 1).AsSingle();
            _length = Get(link, "length", 0).AsDouble();
            _tensionOnly = Get(link, "tension_only", true).AsBool();
            _compliance = 1 / Math.Max(.01, Get(link, "stiffness", 100000).AsDouble()) / dt / dt;
            _angularCompliance = 1 / Math.Max(.01, Get(link, "angular_stiffness", 100000).AsDouble()) / dt / dt;
            if (_kind == 1 && Get(link, "angular_limits", false).AsBool())
            {
                float minimum = Get(link, "angular_min", -180).AsSingle();
                float maximum = Get(link, "angular_max", 180).AsSingle();
                if (float.IsFinite(minimum) && float.IsFinite(maximum))
                    _hingeTwist = new Vector2(
                        Mathf.DegToRad(Math.Clamp(Math.Min(minimum, maximum), -180, 180)),
                        Mathf.DegToRad(Math.Clamp(Math.Max(minimum, maximum), -180, 180)));
            }
            if (_kind == 1 && Get(link, "angle_drive", false).AsBool())
            {
                float degrees = Get(link, "drive_angle", 0).AsSingle();
                double torque = Get(link, "drive_torque", 100.0).AsDouble();
                if (float.IsFinite(degrees) && double.IsFinite(torque) && torque > 0)
                {
                    float target = Mathf.DegToRad(Math.Clamp(degrees, -180, 180));
                    _driveAngle = _hingeTwist is { } range ? Math.Clamp(target, range.X, range.Y) : target;
                    _driveBudget = (float)(Math.Min(torque, 1e8) * dt * dt);
                }
            }
            _linear = edge["linear"].AsVector3();
            _angular = edge["angular"].AsVector3();
            _valid = double.IsFinite(dt) && dt > 0 && _a.Pose.IsFinite() && _b.Pose.IsFinite() &&
                double.IsFinite(_a.InverseMass) && _a.InverseMass >= 0 && double.IsFinite(_b.InverseMass) && _b.InverseMass >= 0 &&
                double.IsFinite(_a.InverseInertia) && _a.InverseInertia >= 0 && double.IsFinite(_b.InverseInertia) && _b.InverseInertia >= 0 &&
                _localA.IsFinite() && _localB.IsFinite() && _orientation.IsFinite() &&
                float.IsFinite(_limit) && (_kind != 2 || _limit >= 0) && double.IsFinite(_length) &&
                double.IsFinite(_compliance) && double.IsFinite(_angularCompliance) && float.IsFinite(_driveBudget) &&
                _linear.IsFinite() && _angular.IsFinite() && (_kind is not (0 or 1 or 2) ||
                float.IsFinite(_rest.X) && float.IsFinite(_rest.Y) && float.IsFinite(_rest.Z) && float.IsFinite(_rest.W));
        }

        public void Iterate()
        {
            if (!_valid || !_a.Pose.IsFinite() || !_b.Pose.IsFinite()) return;
            var leverA = _a.Pose.Basis * _localA;
            var leverB = _b.Pose.Basis * _localB;
            var difference = _a.Pose.Origin + leverA - _b.Pose.Origin - leverB;
            if (_kind == 3 && _tensionOnly)
            {
                SolveCable(difference, leverA, leverB);
                return;
            }
            var axis = (_b.Pose.Basis.Orthonormalized() * _orientation).Y.Normalized();
            var constrained = difference;
            if (_kind == 2)
                constrained -= axis * Math.Clamp(difference.Dot(axis), -_limit, _limit);
            if (_kind is 3 or 4)
            {
                double distance = difference.Length();
                constrained = difference.Normalized() * (float)(distance - _length);
            }

            for (int i = 0; i < 3; i++)
            {
                var direction = Vector3.Zero;
                direction[i] = 1;
                var gradientA = leverA.Cross(direction);
                var gradientB = leverB.Cross(direction);
                double denominator = _a.InverseMass + _b.InverseMass
                    + _a.InverseInertia * gradientA.LengthSquared() + _b.InverseInertia * gradientB.LengthSquared() + _compliance;
                if (!double.IsFinite(denominator) || denominator <= 0) continue;
                double correction = (-constrained[i] - _compliance * _linear[i]) / denominator;
                if (!double.IsFinite(correction) || Math.Abs(correction) > float.MaxValue) continue;
                double accumulated = _linear[i] + correction;
                var nextA = _a.Pose.Origin + direction * (float)(correction * _a.InverseMass);
                var nextB = _b.Pose.Origin - direction * (float)(correction * _b.InverseMass);
                if (!double.IsFinite(accumulated) || Math.Abs(accumulated) > float.MaxValue || !nextA.IsFinite() || !nextB.IsFinite()) continue;
                _linear[i] = (float)accumulated;
                _a.Pose.Origin = nextA;
                _b.Pose.Origin = nextB;
                RotatePose(ref _a.Pose, gradientA * (float)(correction * _a.InverseInertia));
                RotatePose(ref _b.Pose, -gradientB * (float)(correction * _b.InverseInertia));
            }

            if (_kind is 0 or 1 or 2)
            {
                var rotationA = _a.Pose.Basis.Orthonormalized().GetRotationQuaternion();
                var rotationB = _b.Pose.Basis.Orthonormalized().GetRotationQuaternion();
                var error = rotationA * (rotationB * _rest).Inverse();
                double angle = Mathf.Wrap(error.GetAngle(), -Mathf.Pi, Mathf.Pi);
                var vector = Math.Abs(angle) > 1e-8 ? error.GetAxis() * (float)angle : Vector3.Zero;
                if (_kind == 1)
                {
                    vector -= axis * vector.Dot(axis);
                    if (_hingeTwist is { } range)
                    {
                        float twist = Twist(error, axis);
                        vector += axis * (twist - Math.Clamp(twist, range.X, range.Y));
                    }
                }
                double denominator = _a.InverseInertia + _b.InverseInertia + _angularCompliance;
                if (!double.IsFinite(denominator) || denominator <= 0) return;
                var correction = (-vector - _angular * (float)_angularCompliance) / (float)denominator;
                if (!correction.IsFinite()) return;
                var accumulated = _angular + correction;
                if (!accumulated.IsFinite()) return;
                _angular = accumulated;
                RotatePose(ref _a.Pose, correction * (float)_a.InverseInertia);
                RotatePose(ref _b.Pose, -correction * (float)_b.InverseInertia);
                if (_driveAngle is { } target)
                {
                    rotationA = _a.Pose.Basis.Orthonormalized().GetRotationQuaternion();
                    rotationB = _b.Pose.Basis.Orthonormalized().GetRotationQuaternion();
                    error = rotationA * (rotationB * _rest).Inverse();
                    float remaining = Mathf.Wrap(Twist(error, axis) - target, -Mathf.Pi, Mathf.Pi);
                    float lambda = Math.Clamp(_driveLambda - (float)((remaining + _driveLambda * _angularCompliance) / denominator),
                        -_driveBudget, _driveBudget);
                    var motor = axis * (lambda - _driveLambda);
                    _driveLambda = lambda;
                    RotatePose(ref _a.Pose, motor * (float)_a.InverseInertia);
                    RotatePose(ref _b.Pose, -motor * (float)_b.InverseInertia);
                }
            }
        }

        private void SolveCable(Vector3 difference, Vector3 leverA, Vector3 leverB)
        {
            float distance = difference.Length();
            if (!float.IsFinite(distance) || !double.IsFinite(_length) || distance < 1e-6f)
            {
                _cableLambda = 0;
                _linear = Vector3.Zero;
                return;
            }
            double extension = distance - Math.Max(0, _length);
            if (extension <= 0 && _cableLambda == 0)
            {
                _linear = Vector3.Zero;
                return;
            }
            var axis = difference / distance;
            var gradientA = leverA.Cross(axis);
            var gradientB = leverB.Cross(axis);
            double denominator = _a.InverseMass + _b.InverseMass + _compliance
                + _a.InverseInertia * gradientA.LengthSquared() + _b.InverseInertia * gradientB.LengthSquared();
            if (!double.IsFinite(denominator) || denominator <= 0) return;

            // A cable can pull its attachments together. Clamp the accumulated
            // constraint multiplier so an inactive cable cannot push them apart.
            double lambda = Math.Min(0, _cableLambda - (extension + _compliance * _cableLambda) / denominator);
            if (!double.IsFinite(lambda) || Math.Abs(lambda) > float.MaxValue) return;
            float correction = (float)(lambda - _cableLambda);
            var nextA = _a.Pose.Origin + axis * (correction * (float)_a.InverseMass);
            var nextB = _b.Pose.Origin - axis * (correction * (float)_b.InverseMass);
            if (!float.IsFinite(correction) || !nextA.IsFinite() || !nextB.IsFinite()) return;
            _cableLambda = lambda;
            _linear = axis * (float)lambda;
            _a.Pose.Origin = nextA;
            _b.Pose.Origin = nextB;
            RotatePose(ref _a.Pose, gradientA * (correction * (float)_a.InverseInertia));
            RotatePose(ref _b.Pose, -gradientB * (correction * (float)_b.InverseInertia));
        }

        private static float Twist(Quaternion rotation, Vector3 axis)
        {
            float projected = new Vector3(rotation.X, rotation.Y, rotation.Z).Dot(axis);
            return Mathf.Wrap(2 * Mathf.Atan2(projected, rotation.W), -Mathf.Pi, Mathf.Pi);
        }

        public void Publish()
        {
            if (!_valid) return;
            _edge["linear"] = _linear;
            var angular = _driveLambda == 0 ? _angular :
                _angular + (_b.Pose.Basis.Orthonormalized() * _orientation).Y.Normalized() * _driveLambda;
            if (angular.IsFinite()) _edge["angular"] = angular;
        }
    }

    public void solve(KiwiStructureBridge owner, Settings edge, double dt)
    {
        if (dt <= 0 || edge["saved"].AsGodotDictionary()["broken"].AsBool()) return;
        var bodies = new Dictionary<string, SolverBody>(StringComparer.Ordinal);
        var joint = new SolverJoint(edge, owner.nodes, bodies, dt);
        joint.Iterate();
        joint.Publish();
        foreach (var body in bodies.Values) body.Publish();
    }

    private static void SolveConstraints(Settings nodes, GArray edges, double dt, int iterations)
    {
        if (edges.Count == 0) return;
        var bodies = new Dictionary<string, SolverBody>(StringComparer.Ordinal);
        var joints = new SolverJoint[edges.Count];
        for (int i = 0; i < joints.Length; i++)
            joints[i] = new SolverJoint(edges[i].AsGodotDictionary(), nodes, bodies, dt);

        for (int pass = 0; pass < iterations; pass++)
            foreach (var joint in joints)
                joint.Iterate();

        foreach (var joint in joints) joint.Publish();
        foreach (var body in bodies.Values) body.Publish();
    }
}
