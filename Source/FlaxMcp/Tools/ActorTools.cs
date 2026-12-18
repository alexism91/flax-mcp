using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Actors, scripts and editor selection.</summary>
    public static class ActorTools
    {
        // ------------------------------------------------------------ find / get

        [McpTool("actor_find", "Search actors in the loaded scenes by name (substring, case-insensitive), type, tag or layer.", ReadOnly = true)]
        public static object Find(
            [McpParam("Name substring")] string name = null,
            [McpParam("Actor type name, e.g. 'StaticModel', 'PointLight', 'Camera' (includes derived types)")] string type = null,
            [McpParam("Tag")] string tag = null,
            [McpParam("Layer name")] string layer = null,
            [McpParam("Only actors that have a script of this type (e.g. 'FreeCamera')")] string script = null,
            [McpParam("Search below this actor only")] string root = null,
            int limit = 50)
        {
            Type actorType = type != null ? Reflect.FindType(type) : null;
            Type scriptType = script != null ? Reflect.FindType(script) : null;
            var results = new JArray();
            int total = 0;
            var rootActor = root != null ? Util.ResolveActor(root) : null;

            IEnumerable<Actor> all = rootActor != null ? Walk(rootActor) : Level.Scenes.SelectMany(s => Walk(s));
            foreach (var a in all)
            {
                if (name != null && a.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (actorType != null && !actorType.IsInstanceOfType(a))
                    continue;
                if (tag != null && !a.HasTag(tag))
                    continue;
                if (layer != null && !string.Equals(a.LayerName, layer, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (scriptType != null && a.GetScript(scriptType) == null)
                    continue;
                total++;
                if (results.Count < limit)
                {
                    var o = Util.Brief(a);
                    o["path"] = PathOf(a);
                    results.Add(o);
                }
            }
            return new JObject { ["total"] = total, ["returned"] = results.Count, ["actors"] = results };
        }

        internal static IEnumerable<Actor> Walk(Actor root)
        {
            yield return root;
            foreach (var c in root.Children)
            {
                foreach (var d in Walk(c))
                    yield return d;
            }
        }

        internal static string PathOf(Actor a)
        {
            var parts = new List<string>();
            for (var c = a; c != null; c = c.Parent)
                parts.Add(c.Name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        [McpTool("actor_get", "Full description of an actor: transform, type properties, scripts (with their properties), children, tags.", ReadOnly = true)]
        public static object Get(
            [McpParam("Actor id, name or hierarchy path")] string actor,
            [McpParam("Include script property values")] bool include_scripts = true,
            [McpParam("Include read-only properties")] bool include_readonly = false)
        {
            var a = Util.ResolveActor(actor);
            var o = Util.Brief(a);
            o["path"] = PathOf(a);
            o["parent"] = a.Parent != null ? Conv.Id(a.Parent.ID) : null;
            o["scene"] = a.Scene != null ? a.Scene.Name : null;
            o["position"] = Util.ToArr(a.Position);
            o["rotationEuler"] = Util.ToArr(a.EulerAngles);
            o["scale"] = Util.ToArr(a.Scale);
            o["localPosition"] = Util.ToArr(a.LocalPosition);
            o["localRotationEuler"] = Util.ToArr(a.LocalEulerAngles);
            o["localScale"] = Util.ToArr(a.LocalScale);
            o["layer"] = a.LayerName;
            o["staticFlags"] = a.StaticFlags.ToString();
            o["tags"] = new JArray(Util.TagNames(a));
            try
            {
                var box = a.Box;
                o["boundsMin"] = Util.ToArr(box.Minimum);
                o["boundsMax"] = Util.ToArr(box.Maximum);
            }
            catch
            {
                // not all actors have bounds
            }
            o["properties"] = Reflect.DumpProperties(a, typeof(Actor), include_readonly);

            var scripts = new JArray();
            foreach (var s in a.Scripts)
            {
                var so = Util.BriefScript(s);
                if (include_scripts)
                    so["properties"] = Reflect.DumpProperties(s, typeof(Script), include_readonly);
                scripts.Add(so);
            }
            o["scripts"] = scripts;

            var kids = new JArray();
            foreach (var c in a.Children)
                kids.Add(Util.Brief(c));
            o["children"] = kids;
            return o;
        }

        // ------------------------------------------------------------ create / delete

        [McpTool("actor_create", "Spawn a new actor of a given type (e.g. 'EmptyActor', 'StaticModel', 'PointLight', 'DirectionalLight', 'Camera', 'BoxCollider', 'RigidBody', 'Spline', 'TextRender'). Optionally set properties in the same call.")]
        public static object Create(
            [McpParam("Actor type name (see type_search with base_type='Actor')")] string type,
            [McpParam("Name for the new actor")] string name = null,
            [McpParam("Parent actor id/name/path; default is the first scene")] string parent = null,
            [McpParam("World position [x,y,z]")] JToken position = null,
            [McpParam("World rotation in degrees [pitch,yaw,roll]")] JToken rotation = null,
            [McpParam("Scale [x,y,z]")] JToken scale = null,
            [McpParam("Object of property name -> value to set after creation, e.g. {\"Model\":\"Content/Models/Box.flax\"}")] JObject properties = null)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode. Call editor_stop first.");
            var t = Reflect.FindDerived(type, typeof(Actor));
            var parentActor = parent != null ? Util.ResolveActor(parent) : Util.DefaultParent();
            var actor = (Actor)FlaxObject.New(t);
            if (actor == null)
                throw new McpException($"Failed to create an actor of type {t.FullName}.");
            actor.Name = name ?? t.Name;
            try
            {
                ApplyTransform(actor, position, rotation, scale);
                if (properties != null)
                {
                    foreach (var p in properties.Properties())
                        Reflect.SetPath(actor, t, p.Name, p.Value);
                }
                Level.SpawnActor(actor, parentActor);
            }
            catch
            {
                FlaxObject.Destroy(actor);
                throw;
            }
            Util.MarkEdited(actor);
            var o = Util.Brief(actor);
            o["path"] = PathOf(actor);
            return o;
        }

        private static void ApplyTransform(Actor a, JToken position, JToken rotation, JToken scale)
        {
            if (position != null && position.Type != JTokenType.Null)
                a.Position = Util.V3(position);
            if (rotation != null && rotation.Type != JTokenType.Null)
            {
                var e = Util.F3(rotation);
                a.Orientation = Quaternion.Euler(e.X, e.Y, e.Z);
            }
            if (scale != null && scale.Type != JTokenType.Null)
            {
                if (scale.Type == JTokenType.Integer || scale.Type == JTokenType.Float)
                    a.Scale = new Float3((float)scale);
                else
                    a.Scale = Util.F3(scale);
            }
        }

        [McpTool("actor_delete", "Delete an actor (and its children) from the scene.", Destructive = true)]
        public static object Delete([McpParam("Actor id, name or path")] string actor)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode. Call editor_stop first.");
            var a = Util.ResolveActor(actor);
            if (a is Scene)
                throw new McpException("Use scene_close to unload a scene.");
            var brief = Util.Brief(a);
            var scene = a.Scene;
            Editor.Instance.SceneEditing.Deselect();
            FlaxObject.Destroy(a);
            if (scene != null)
                Editor.Instance.Scene.MarkSceneEdited(scene);
            return new JObject { ["deleted"] = brief };
        }

        [McpTool("actor_duplicate", "Duplicate an actor with its children and scripts.")]
        public static object Duplicate(
            string actor,
            [McpParam("Name of the copy")] string name = null,
            [McpParam("Offset applied to the world position [x,y,z]")] JToken offset = null)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode. Call editor_stop first.");
            var a = Util.ResolveActor(actor);
            if (a is Scene)
                throw new McpException("Scenes cannot be duplicated.");
            var copy = a.Clone();
            if (copy == null)
                throw new McpException("Clone failed.");
            if (name != null)
                copy.Name = name;
            if (offset != null && offset.Type != JTokenType.Null)
                copy.Position = copy.Position + Util.V3(offset);
            Util.MarkEdited(copy);
            var o = Util.Brief(copy);
            o["path"] = PathOf(copy);
            return o;
        }

        // ------------------------------------------------------------ transform & hierarchy

        [McpTool("actor_set_transform", "Set the transform of an actor. Only the given components change. World space by default, local=true for local space. Rotation is euler degrees [pitch(x), yaw(y), roll(z)].", Idempotent = true)]
        public static object SetTransform(
            string actor,
            JToken position = null,
            [McpParam("Euler degrees [x,y,z]")] JToken rotation = null,
            [McpParam("[x,y,z] or a single number for uniform scale")] JToken scale = null,
            bool local = false)
        {
            var a = Util.ResolveActor(actor);
            if (local)
            {
                if (position != null && position.Type != JTokenType.Null)
                    a.LocalPosition = Util.V3(position);
                if (rotation != null && rotation.Type != JTokenType.Null)
                {
                    var e = Util.F3(rotation);
                    a.LocalOrientation = Quaternion.Euler(e.X, e.Y, e.Z);
                }
                if (scale != null && scale.Type != JTokenType.Null)
                    a.LocalScale = scale.Type == JTokenType.Integer || scale.Type == JTokenType.Float ? new Float3((float)scale) : Util.F3(scale);
            }
            else
            {
                ApplyTransform(a, position, rotation, scale);
            }
            Util.MarkEdited(a);
            return new JObject
            {
                ["position"] = Util.ToArr(a.Position),
                ["rotationEuler"] = Util.ToArr(a.EulerAngles),
                ["scale"] = Util.ToArr(a.Scale),
            };
        }

        [McpTool("actor_set_parent", "Re-parent an actor. Pass an empty parent to move it directly under the first scene.", Idempotent = true)]
        public static object SetParent(
            string actor,
            [McpParam("New parent id/name/path")] string parent = null,
            [McpParam("Keep the world transform")] bool keep_world = true,
            [McpParam("Position among the siblings (0 = first)")] int index = -1)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode. Call editor_stop first.");
            var a = Util.ResolveActor(actor);
            var p = string.IsNullOrWhiteSpace(parent) ? Util.DefaultParent() : Util.ResolveActor(parent);
            if (p == a || p.HasActorInHierarchy(a))
                throw new McpException("Cannot parent an actor to itself or to one of its children.");
            a.SetParent(p, keep_world, true);
            if (index >= 0)
                a.OrderInParent = index;
            Util.MarkEdited(a);
            return new JObject { ["actor"] = Util.Brief(a), ["path"] = PathOf(a) };
        }

        [McpTool("actor_rename", "Rename an actor.", Idempotent = true)]
        public static object Rename(string actor, string name)
        {
            var a = Util.ResolveActor(actor);
            a.Name = name;
            Util.MarkEdited(a);
            return Util.Brief(a);
        }

        [McpTool("actor_set_active", "Enable or disable an actor.", Idempotent = true)]
        public static object SetActive(string actor, bool active)
        {
            var a = Util.ResolveActor(actor);
            a.IsActive = active;
            Util.MarkEdited(a);
            return Util.Brief(a);
        }

        [McpTool("actor_set_tags_layer", "Set layer and/or tags of an actor.", Idempotent = true)]
        public static object SetTagsLayer(
            string actor,
            [McpParam("Layer name (see layers_list)")] string layer = null,
            [McpParam("Replace the tags with these (see tags_list)")] string[] tags = null,
            [McpParam("Apply the layer to all children too")] bool recursive = false)
        {
            var a = Util.ResolveActor(actor);
            if (layer != null)
            {
                if (recursive)
                    a.SetLayerNameRecursive(layer);
                else
                    a.LayerName = layer;
            }
            if (tags != null)
            {
                var list = new List<Tag>();
                foreach (var t in tags)
                {
                    var tag = Tags.Get(t);
                    list.Add(tag);
                }
                a.Tags = list.ToArray();
            }
            Util.MarkEdited(a);
            return new JObject { ["layer"] = a.LayerName, ["tags"] = new JArray(Util.TagNames(a)) };
        }

        // ------------------------------------------------------------ scripts

        [McpTool("script_add", "Attach a script (C# class derived from Script) to an actor. Optionally set its properties.")]
        public static object ScriptAdd(
            string actor,
            [McpParam("Script type name, e.g. 'FreeCamera' or 'Game.ExitOnEsc'")] string type,
            [McpParam("Object of property name -> value")] JObject properties = null)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode. Call editor_stop first.");
            var a = Util.ResolveActor(actor);
            var t = Reflect.FindDerived(type, typeof(Script));
            var s = a.AddScript(t);
            if (s == null)
                throw new McpException($"Failed to add script {t.FullName}.");
            try
            {
                if (properties != null)
                {
                    foreach (var p in properties.Properties())
                        Reflect.SetPath(s, t, p.Name, p.Value);
                }
            }
            catch
            {
                FlaxObject.Destroy(s);
                throw;
            }
            Util.MarkEdited(a);
            return Util.BriefScript(s);
        }

        [McpTool("script_remove", "Remove a script from its actor (by script id).", Destructive = true)]
        public static object ScriptRemove([McpParam("Script id (see actor_get)")] string script)
        {
            var s = Util.ResolveScript(script);
            var a = s.Actor;
            FlaxObject.Destroy(s);
            Util.MarkEdited(a);
            return "Script removed.";
        }

        [McpTool("script_list_types", "List the script types (classes derived from Script) available in the project and engine.", ReadOnly = true)]
        public static object ScriptListTypes([McpParam("Filter by name substring")] string filter = null, bool project_only = false)
        {
            var list = new JArray();
            foreach (var t in Reflect.Derived(typeof(Script)))
            {
                var isEngine = t.Namespace != null && (t.Namespace.StartsWith("FlaxEngine") || t.Namespace.StartsWith("FlaxEditor"));
                if (project_only && isEngine)
                    continue;
                if (filter != null && t.FullName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                list.Add(t.FullName);
            }
            return new JObject { ["count"] = list.Count, ["types"] = list };
        }

        // ------------------------------------------------------------ selection

        [McpTool("selection_get", "Actors currently selected in the editor.", ReadOnly = true)]
        public static object SelectionGet()
        {
            var arr = new JArray();
            foreach (var n in Editor.Instance.SceneEditing.Selection)
            {
                if (n.EditableObject is Actor a)
                    arr.Add(Util.Brief(a));
                else if (n.EditableObject is FlaxObject o)
                    arr.Add(Conv.RefOf(o));
            }
            return new JObject { ["count"] = arr.Count, ["selection"] = arr };
        }

        [McpTool("selection_set", "Select actors in the editor (replaces the selection). Pass an empty list to clear.", Idempotent = true)]
        public static object SelectionSet([McpParam("Actor ids/names/paths")] string[] actors)
        {
            var ed = Editor.Instance;
            if (actors == null || actors.Length == 0)
            {
                ed.SceneEditing.Deselect();
                return "Selection cleared.";
            }
            var nodes = new List<FlaxEditor.SceneGraph.SceneGraphNode>();
            foreach (var s in actors)
            {
                var a = Util.ResolveActor(s);
                var node = ed.Scene.GetActorNode(a);
                if (node == null)
                    throw new McpException($"Actor '{s}' is not part of the editable scene graph.");
                nodes.Add(node);
            }
            ed.SceneEditing.Select(nodes, false);
            return new JObject { ["selected"] = nodes.Count };
        }
    }
}
