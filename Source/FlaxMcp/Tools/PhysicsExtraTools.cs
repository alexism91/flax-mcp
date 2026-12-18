using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Rigid body / collider helpers, physics inspection, navmesh info and animation graph summary.</summary>
    public static class PhysicsExtraTools
    {
        [McpTool("physics_material_create", "Create a PhysicalMaterial asset (a '.json' JsonAsset) that can be assigned to a collider's Material. Tags are used by gameplay code to identify the surface.")]
        public static object PhysicalMaterialCreate(
            [McpParam("Output path, e.g. 'Content/Physics/PM_Wood.json' (a '.flax' extension is replaced by '.json')")] string path,
            [McpParam("Friction coefficient (default 0.7)")] double friction = 0.7,
            [McpParam("Restitution / bounciness 0..1 (default 0.3)")] double restitution = 0.3,
            [McpParam("Density in kg/m3 (default 1000)")] double density = 1000,
            [McpParam("Tag name (from tags_list) stored in the material, e.g. 'Wood'")] string tag = null)
        {
            var data = new JObject { ["Friction"] = friction, ["Restitution"] = restitution, ["Density"] = density };
            if (!string.IsNullOrEmpty(tag))
                data["Tag"] = tag;
            return ContentTools.Create("JsonAsset", path, "PhysicalMaterial", data);
        }

        [McpTool("rigidbody_create", "Create a RigidBody actor and optionally make existing actors its children (so their colliders belong to the body).")]
        public static object RigidBodyCreate(
            [McpParam("Actor name")] string name = "RigidBody",
            [McpParam("Parent actor")] string parent = null,
            [McpParam("World position [x,y,z]; defaults to the position of the first adopted actor")] JToken position = null,
            [McpParam("Existing actors (ids/names) to reparent under the new body")] string[] adopt = null,
            [McpParam("Mass (enables OverrideMass)")] JToken mass = null,
            [McpParam("Kinematic (moved by script, not by forces)")] bool kinematic = false,
            [McpParam("Gravity enabled")] bool gravity = true,
            [McpParam("Extra RigidBody properties (LinearDamping, AngularDamping, Constraints, UseCCD...)")] JObject properties = null)
        {
            var props = properties != null ? (JObject)properties.DeepClone() : new JObject();
            if (mass != null) { props["OverrideMass"] = true; props["Mass"] = mass; }
            props["IsKinematic"] = kinematic;
            props["EnableGravity"] = gravity;
            Actor first = adopt != null && adopt.Length > 0 ? Util.ResolveActor(adopt[0]) : null;
            string par = parent;
            if (par == null && first?.Parent != null && !(first.Parent is Scene))
                par = Conv.Id(first.Parent.ID);
            var o = (JObject)ActorTools.Create("RigidBody", name, par, position ?? (first != null ? Util.ToArr(first.Position) : null), null, null, props);
            if (adopt != null)
            {
                var body = Util.ResolveActor((string)o["id"]);
                foreach (var s in adopt)
                {
                    var a = Util.ResolveActor(s);
                    a.SetParent(body, true);
                }
                o["adopted"] = new JArray(adopt);
            }
            return o;
        }

        [McpTool("collider_create", "Create a collider actor (Box, Sphere, Capsule, Mesh, CharacterController) as a child of an actor. Sizes are in local units.")]
        public static object ColliderCreate(
            [McpParam("Box | Sphere | Capsule | Mesh | CharacterController")] string shape,
            [McpParam("Parent actor (a RigidBody, a StaticModel or any actor)")] string parent,
            [McpParam("Actor name")] string name = null,
            [McpParam("Is trigger (overlap events, no collision)")] bool trigger = false,
            [McpParam("Local center offset [x,y,z]")] JToken center = null,
            [McpParam("Box: size [x,y,z]")] JToken size = null,
            [McpParam("Sphere/Capsule/CharacterController: radius")] JToken radius = null,
            [McpParam("Capsule/CharacterController: height")] JToken height = null,
            [McpParam("Mesh: CollisionData asset path/id")] string collision_data = null,
            [McpParam("Extra properties (Material, ContactOffset...)")] JObject properties = null)
        {
            string type;
            switch (shape?.ToLowerInvariant())
            {
            case "box": type = "BoxCollider"; break;
            case "sphere": type = "SphereCollider"; break;
            case "capsule": type = "CapsuleCollider"; break;
            case "mesh": type = "MeshCollider"; break;
            case "charactercontroller": case "character": type = "CharacterController"; break;
            default: throw new McpException("shape must be Box, Sphere, Capsule, Mesh or CharacterController.");
            }
            var props = properties != null ? (JObject)properties.DeepClone() : new JObject();
            if (type != "CharacterController") props["IsTrigger"] = trigger;
            if (center != null) props["Center"] = center;
            if (size != null && type == "BoxCollider") props["Size"] = size;
            if (radius != null && type != "BoxCollider" && type != "MeshCollider") props["Radius"] = radius;
            if (height != null && (type == "CapsuleCollider" || type == "CharacterController")) props["Height"] = height;
            if (collision_data != null && type == "MeshCollider") props["CollisionData"] = collision_data;
            return ActorTools.Create(type, name ?? type, parent, null, null, null, props);
        }

        [McpTool("physics_actor_info", "Describe the physics setup of an actor: its RigidBody/Collider/CharacterController/Joint properties, collider children, and the Rigid body it belongs to.", ReadOnly = true)]
        public static object PhysicsActorInfo([McpParam("Actor id/name/path")] string actor)
        {
            var a = Util.ResolveActor(actor);
            var o = Util.Brief(a);
            void Describe(Actor x, JObject target)
            {
                if (x is RigidBody) target["rigidBody"] = Reflect.DumpProperties(x, typeof(Actor), false, 40);
                if (x is Collider) target["collider"] = Reflect.DumpProperties(x, typeof(Actor), false, 40);
                if (x is Joint) target["joint"] = Reflect.DumpProperties(x, typeof(Actor), false, 40);
            }
            Describe(a, o);
            var kids = new JArray();
            foreach (var c in a.Children)
            {
                if (c is Collider || c is RigidBody || c is Joint)
                {
                    var co = Util.Brief(c);
                    Describe(c, co);
                    kids.Add(co);
                }
            }
            if (kids.Count > 0) o["physicsChildren"] = kids;
            var p = a.Parent;
            while (p != null && !(p is RigidBody))
                p = p.Parent;
            if (p != null && p != a)
                o["attachedToRigidBody"] = Util.Brief(p);
            return o;
        }

        [McpTool("nav_info", "NavMesh status: whether it is building (progress), the NavMeshBoundsVolumes / NavModifierVolumes / NavLinks in the scenes and whether the navmesh exists inside each volume.", ReadOnly = true)]
        public static object NavInfo()
        {
            var volumes = new JArray();
            var modifiers = new JArray();
            var links = new JArray();
            var meshes = new JArray();
            foreach (var s in Level.Scenes)
            {
                foreach (var a in ActorTools.Walk(s))
                {
                    if (a is NavMeshBoundsVolume v)
                    {
                        var o = Util.Brief(a);
                        o["position"] = Util.ToArr(a.Position);
                        o["size"] = Conv.ToToken(v.Size);
                        o["agentsMask"] = v.AgentsMask.ToString();
                        bool built = false;
                        try { built = Navigation.FindClosestPoint(a.Position, out _); } catch { }
                        o["navMeshAtCenter"] = built;
                        volumes.Add(o);
                    }
                    else if (a is NavModifierVolume m)
                    {
                        var o = Util.Brief(a);
                        o["position"] = Util.ToArr(a.Position);
                        o["size"] = Conv.ToToken(m.Size);
                        o["areaName"] = m.AreaName;
                        modifiers.Add(o);
                    }
                    else if (a is NavLink l)
                    {
                        var o = Util.Brief(a);
                        o["start"] = Conv.ToToken(l.Start);
                        o["end"] = Conv.ToToken(l.End);
                        o["radius"] = Conv.R(l.Radius);
                        o["biDirectional"] = l.BiDirectional;
                        links.Add(o);
                    }
                    else if (a is NavMesh nm)
                    {
                        var o = Util.Brief(a);
                        o["properties"] = Conv.ToToken(nm.Properties);
                        meshes.Add(o);
                    }
                }
            }
            return new JObject
            {
                ["building"] = Navigation.IsBuildingNavMesh,
                ["progress"] = Conv.R(Navigation.NavMeshBuildingProgress),
                ["boundsVolumes"] = volumes,
                ["modifierVolumes"] = modifiers,
                ["links"] = links,
                ["navMeshActors"] = meshes,
                ["hint"] = volumes.Count == 0 ? "No NavMeshBoundsVolume: create one with actor_create (type NavMeshBoundsVolume) then editor_build_navmesh." : null,
            };
        }

        [McpTool("anim_set_parameter", "Set an animation graph parameter on an AnimatedModel actor. The value is converted to the parameter's real type (Float3 from [x,y,z], bool, float, Quaternion...), which AnimatedModel.SetParameterValue through object_invoke cannot do (it logs a 'is type Float3 and not type Array' warning).")]
        public static object AnimSetParameter(
            [McpParam("AnimatedModel actor id/name/path")] string actor,
            [McpParam("Parameter name")] string name,
            [McpParam("New value")] JToken value)
        {
            var a = Util.ResolveActor(actor) as AnimatedModel;
            if (a == null)
                throw new McpException("Not an AnimatedModel.");
            var p = a.GetParameter(name);
            if (p == null)
                throw new McpException($"No parameter '{name}'. Available: {string.Join(", ", (a.Parameters ?? new AnimGraphParameter[0]).Select(x => x.Name))}");
            var cur = a.GetParameterValue(name);
            if (cur == null)
                throw new McpException($"Parameter '{name}' has no current value to infer its type from; its type could not be determined.");
            a.SetParameterValue(name, Conv.FromToken(value, cur.GetType()));
            return new JObject { ["name"] = name, ["value"] = Conv.ToToken(a.GetParameterValue(name)) };
        }

        [McpTool("anim_graph_info", "Summarize an AnimationGraph: base skinned model, parameters, node counts per group and the output node connections. Use graph_get / graph_edit to inspect or change the full graph.", ReadOnly = true)]
        public static object AnimGraphInfo([McpParam("AnimationGraph (or AnimationGraphFunction) path/id")] string graph)
        {
            var g = GraphSession.Open(graph);
            try
            {
                if (g.Kind != "AnimationGraph" && g.Kind != "AnimationGraphFunction")
                    throw new McpException("Not an animation graph.");
                var counts = new JObject();
                foreach (var grp in g.Surface.Nodes.GroupBy(n => n.GroupArchetype?.Name ?? "?"))
                    counts[grp.Key] = grp.Count();
                var d = g.Describe(true);
                var res = new JObject
                {
                    ["asset"] = d["asset"],
                    ["kind"] = g.Kind,
                    ["nodeCount"] = g.Surface.Nodes.Count,
                    ["nodesByGroup"] = counts,
                    ["parameters"] = d["parameters"],
                };
                if (g.Asset is AnimationGraph ag && ag.BaseModel != null)
                    res["baseModel"] = Conv.RefOf(ag.BaseModel);
                var output = g.Surface.Nodes.FirstOrDefault(n => n.Archetype.Title == "Animation Output");
                if (output != null)
                    res["outputNode"] = GraphSession.NodeJson(output);
                return res;
            }
            finally { g.Dispose(); }
        }
    }
}
