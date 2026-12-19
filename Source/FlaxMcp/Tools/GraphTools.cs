using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEditor.Scripting;
using FlaxEditor.Surface;
using FlaxEditor.Surface.Elements;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp.Tools
{
    /// <summary>
    /// Read and build Visject node graphs (materials, material functions, particle emitters,
    /// particle emitter functions, animation graphs) using the editor's own surface serializer.
    /// </summary>
    public static class GraphTools
    {
        private const string GraphDoc =
            "Works on assets of type Material, MaterialFunction, ParticleEmitter, ParticleEmitterFunction, AnimationGraph, AnimationGraphFunction. " +
            "Nodes are identified by numeric id; boxes by 'nodeId:boxId'.";

        [McpTool("graph_get", "Read the Visject graph of an asset: every node (id, group, title, position, values), the box connections, the graph parameters and (materials) the material info. " + GraphDoc, ReadOnly = true)]
        public static object GraphGet(
            [McpParam("Asset path or id")] string asset,
            [McpParam("Include node values")] bool values = true,
            [McpParam("Optional path of sub-graph contexts to open first, e.g. [12] (state machine node id), [12, 3] (a state inside it) or [12, \"t:3:0\"] (transition 0 leaving state 3): see graph_edit open_context")] JArray context = null)
        {
            var g = GraphSession.Open(asset);
            try
            {
                if (context != null)
                    OpenPath(g.Surface, context);
                return g.Describe(values);
            }
            finally { g.Dispose(); }
        }

        [McpTool("graph_node_types", "List the node types that can be added to the graph of an asset (group, type id, title, description, boxes). Use 'search' to filter by title/description/group. " + GraphDoc, ReadOnly = true)]
        public static object GraphNodeTypes(
            [McpParam("Asset path or id (selects which graph kind's palette to list)")] string asset,
            [McpParam("Case-insensitive text to search in title, group or description")] string search = null,
            [McpParam("Only this group name (e.g. 'Math', 'Textures', 'Particle Modules')")] string group = null,
            [McpParam("Maximum results")] int limit = 80)
        {
            var g = GraphSession.Open(asset);
            try
            {
                var res = new JArray();
                var groups = new SortedSet<string>();
                int total = 0;
                foreach (var (grp, a) in g.Archetypes())
                {
                    groups.Add(grp.Name);
                    if (group != null && !string.Equals(grp.Name, group, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrEmpty(search))
                    {
                        bool hit = Has(a.Title, search) || Has(grp.Name, search) || Has(a.Description, search) || Has(a.SubTitle, search)
                                   || (a.AlternativeTitles != null && a.AlternativeTitles.Any(t => Has(t, search)));
                        if (!hit)
                            continue;
                    }
                    total++;
                    if (res.Count >= limit)
                        continue;
                    var o = new JObject
                    {
                        ["group"] = grp.Name,
                        ["groupId"] = grp.GroupID,
                        ["typeId"] = a.TypeID,
                        ["title"] = a.Title,
                    };
                    if (!string.IsNullOrEmpty(a.Description)) o["description"] = a.Description.Length > 200 ? a.Description.Substring(0, 200) + "…" : a.Description;
                    if (a.DefaultValues != null && a.DefaultValues.Length > 0)
                    {
                        var dv = new JArray();
                        foreach (var v in a.DefaultValues)
                        {
                            try { dv.Add(Conv.ToToken(v)); } catch { dv.Add(v?.ToString()); }
                        }
                        o["defaultValues"] = dv;
                    }
                    var ins = new JArray();
                    var outs = new JArray();
                    if (a.Elements != null)
                    {
                        foreach (var e in a.Elements)
                        {
                            if (e.Type == NodeElementType.Input)
                                ins.Add(new JObject { ["box"] = e.BoxID, ["name"] = e.Text, ["type"] = GraphSession.TypeStr(e.ConnectionsType) });
                            else if (e.Type == NodeElementType.Output)
                                outs.Add(new JObject { ["box"] = e.BoxID, ["name"] = e.Text, ["type"] = GraphSession.TypeStr(e.ConnectionsType) });
                        }
                    }
                    if (ins.Count > 0) o["inputs"] = ins;
                    if (outs.Count > 0) o["outputs"] = outs;
                    res.Add(o);
                }
                return new JObject { ["total"] = total, ["returned"] = res.Count, ["groups"] = new JArray(groups), ["nodeTypes"] = res };
            }
            finally { g.Dispose(); }
        }

        private static bool Has(string s, string q) => s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

        [McpTool("graph_edit", "Edit the Visject graph of an asset with a list of operations, then save it. All ops run in order; if one fails nothing is saved. " + GraphDoc + "\n" +
            "Ops (JSON objects with an 'op' field):\n" +
            " add_node {ref?, group, type, x?, y?, values?[], param?}  - group/type are names (see graph_node_types) or numeric ids; 'ref' names the node for later ops; 'param' (name of a graph parameter) turns a Get Parameter node onto it.\n" +
            " connect {from, to}  - from is an output box ('ref:box' or 'ref' = first output), to is an input box ('ref:box', 'ref:Name' or 'ref' = first free input).\n" +
            " disconnect {from, to}\n" +
            " set_values {node, values[]}  - null entries keep the current value; or {node, index, value}.\n" +
            " set_input {node, box, value}  - default value of an unconnected input box.\n" +
            " move {node, x, y}\n" +
            " delete {node}\n" +
            " add_param {name, type, value?, public?}  - type: float,int,bool,Float2,Float3,Float4,Color,Texture,CubeTexture,Matrix...\n" +
            " set_param {name, value?, public?}\n" +
            " remove_param {name}\n" +
            " comment {title, x, y, w?, h?}\n" +
            " clear  - delete every node except the output/root node.\n" +
            " open_context {path[]}  - make a sub-graph the target of the following ops. Path items: a node id (State Machine node -> its states graph; State node -> its animation graph) or \"t:<stateId>:<index>\" (rule graph of that state's transition). Contexts nest: open_context [smId] then open_context [stateId] opens that state. Ids are relative to the context that is open. Use refs/ids returned by add_node.\n" +
            " close_context {}  - go back to the parent graph.\n" +
            " add_transition {from, to, blend?, default_rule?, interruption?[], solo?, enabled?, order?}  - (inside a state machine context) connect two State / Any State nodes; the new transition is state.Transitions[last]; edit its rule graph with open_context [\"t:<from>:<index>\"] then add nodes and connect them to the 'Transition rule output' node.\n" +
            " Typical state machine: add_node group Animations type 'State Machine' (root graph), open_context [id], add_node 'State' (and Entry/Any State exist already), open_context [stateId] to fill its pose graph, close_context, add_transition.\n" +
            "'node' is a ref or a numeric id.")]
        public static object GraphEdit(
            [McpParam("Asset path or id")] string asset,
            [McpParam("Array of operations (see tool description)")] JArray ops,
            [McpParam("Validate and report without saving")] bool dry_run = false)
        {
            if (ops == null || ops.Count == 0)
                throw new McpException("'ops' is empty.");
            var g = GraphSession.Open(asset);
            try
            {
                var refs = new Dictionary<string, SurfaceNode>(StringComparer.OrdinalIgnoreCase);
                var results = new JArray();
                int idx = 0;
                foreach (var t in ops)
                {
                    var op = t as JObject;
                    if (op == null)
                        throw new McpException($"ops[{idx}] is not an object.");
                    string name = (string)op["op"] ?? "";
                    try
                    {
                        results.Add(RunOp(g, refs, name.ToLowerInvariant(), op));
                    }
                    catch (McpException ex)
                    {
                        throw new McpException($"ops[{idx}] ({name}) failed: {ex.Message}");
                    }
                    catch (Exception ex)
                    {
                        var inner = ex is System.Reflection.TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                        var where = (inner.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim();
                        throw new McpException($"ops[{idx}] ({name}) failed: {inner.GetType().Name}: {inner.Message} @ {where}");
                    }
                    idx++;
                }

                if (!dry_run)
                {
                    g.Surface.MarkAsEdited(true);
                    g.Save();
                }

                var created = new JObject();
                foreach (var kv in refs)
                    created[kv.Key] = kv.Value.ID;
                return new JObject { ["saved"] = !dry_run, ["results"] = results, ["refs"] = created, ["nodeCount"] = g.Surface.Nodes.Count };
            }
            finally { g.Dispose(); }
        }

        // ------------------------------------------------------------------ ops

        private static JToken RunOp(GraphSession g, Dictionary<string, SurfaceNode> refs, string op, JObject o)
        {
            var surface = g.Surface;
            switch (op)
            {
            case "add_node":
            {
                if (!g.FindArchetype(o["group"], o["type"], out var grp, out var arch))
                    throw new McpException($"Unknown node type group={o["group"]} type={o["type"]}. Use graph_node_types to search.");
                object[] values = null;
                var param = (string)o["param"];
                if (param != null)
                {
                    var p = surface.GetParameter(param) ?? throw new McpException($"No graph parameter named '{param}'. Add it with add_param first.");
                    if (arch.DefaultValues != null && arch.DefaultValues.Length > 0)
                    {
                        values = (object[])arch.DefaultValues.Clone();
                        values[0] = p.ID;
                    }
                    else
                        values = new object[] { p.ID };
                }
                else if (o["values"] is JArray va)
                    values = CoerceValues(arch.DefaultValues, va, null);

                var loc = new Float2((float)(o["x"] ?? 0), (float)(o["y"] ?? 0));
                var node = surface.Context.SpawnNode(grp, arch, loc, values);
                if (node == null)
                    throw new McpException("The editor refused to spawn the node.");
                var key = (string)o["ref"];
                if (!string.IsNullOrEmpty(key))
                    refs[key] = node;
                return GraphSession.NodeJson(node);
            }
            case "connect":
            case "disconnect":
            {
                var from = ResolveBox(surface, refs, o["from"], true);
                var to = ResolveBox(surface, refs, o["to"], false);
                if (op == "connect")
                {
                    if (!to.CanConnectWith(from) || !from.CanConnectWith(to))
                        throw new McpException($"Cannot connect {Describe(from)} ({GraphSession.TypeStr(from.CurrentType)}) to {Describe(to)} ({GraphSession.TypeStr(to.CurrentType)}): incompatible types.");
                    to.CreateConnection(from);
                    return $"{Describe(from)} -> {Describe(to)}";
                }
                if (!from.AreConnected(to))
                    throw new McpException($"{Describe(from)} and {Describe(to)} are not connected.");
                from.BreakConnection(to);
                return $"disconnected {Describe(from)} -> {Describe(to)}";
            }
            case "set_values":
            {
                var node = ResolveNode(surface, refs, o["node"]);
                if (o["values"] is JArray va)
                {
                    var cur = node.Values != null ? (object[])node.Values.Clone() : new object[va.Count];
                    var nv = CoerceValues(cur, va, cur);
                    SetNodeValues(node, nv);
                }
                else if (o["index"] != null)
                {
                    int i = (int)o["index"];
                    if (node.Values == null || i < 0 || i >= node.Values.Length)
                        throw new McpException($"Node {node.ID} has {node.Values?.Length ?? 0} values; index {i} is out of range.");
                    SetNodeValue(node, i, CoerceOne(node.Values[i], o["value"]));
                }
                else
                    throw new McpException("Provide 'values' or 'index'+'value'.");
                return GraphSession.NodeJson(node);
            }
            case "set_input":
            {
                var node = ResolveNode(surface, refs, o["node"]);
                var box = FindBox(node, o["box"], false);
                if (!(box is InputBox ib))
                    throw new McpException("Not an input box.");
                if (!ib.HasValue)
                    throw new McpException($"Input '{box.Text}' has no editable default value.");
                int vi = ib.Archetype != null ? ib.Archetype.ValueIndex : -1;
                if (vi >= 0 && node.Values != null && vi < node.Values.Length)
                {
                    var cur = node.Values[vi];
                    // vector defaults are stored as a single value; keep the template type
                    SetNodeValue(node, vi, CoerceOne(cur, o["value"]));
                }
                else
                    ib.Value = CoerceOne(ib.Value, o["value"]);
                return GraphSession.NodeJson(node);
            }
            case "move":
            {
                var node = ResolveNode(surface, refs, o["node"]);
                node.Location = new Float2((float)(o["x"] ?? node.Location.X), (float)(o["y"] ?? node.Location.Y));
                return $"moved {node.ID}";
            }
            case "delete":
            {
                var node = ResolveNode(surface, refs, o["node"]);
                var key = refs.FirstOrDefault(kv => kv.Value == node).Key;
                if (key != null) refs.Remove(key);
                surface.Delete(node, false);
                return $"deleted {node.ID}";
            }
            case "clear":
            {
                int n = 0;
                foreach (var node in surface.Nodes.ToArray())
                {
                    if (IsRoot(g, node))
                        continue;
                    surface.Delete(node, false);
                    n++;
                }
                refs.Clear();
                return $"deleted {n} nodes";
            }
            case "add_param":
            {
                string pname = (string)o["name"] ?? throw new McpException("'name' required.");
                if (surface.GetParameter(pname) != null)
                    throw new McpException($"Parameter '{pname}' already exists.");
                var ptype = ParamType((string)o["type"] ?? "float");
                var p = new SurfaceParameter
                {
                    Type = ptype,
                    ID = Guid.NewGuid(),
                    Name = pname,
                    IsPublic = o["public"] == null || (bool)o["public"],
                    Value = DefaultParamValue(ptype),
                };
                if (o["value"] != null)
                    p.Value = CoerceOne(p.Value, o["value"], ptype);
                surface.Parameters.Add(p);
                return new JObject { ["id"] = Conv.Id(p.ID), ["name"] = p.Name, ["type"] = GraphSession.TypeStr(p.Type) };
            }
            case "set_param":
            {
                string pname = (string)o["name"] ?? throw new McpException("'name' required.");
                var p = surface.GetParameter(pname) ?? throw new McpException($"No parameter '{pname}'.");
                if (o["value"] != null)
                    p.Value = CoerceOne(p.Value, o["value"], p.Type);
                if (o["public"] != null)
                    p.IsPublic = (bool)o["public"];
                return $"updated {pname}";
            }
            case "remove_param":
            {
                string pname = (string)o["name"] ?? throw new McpException("'name' required.");
                var p = surface.GetParameter(pname) ?? throw new McpException($"No parameter '{pname}'.");
                surface.Parameters.Remove(p);
                return $"removed {pname}";
            }
            case "open_context":
            {
                var path = o["path"] as JArray ?? throw new McpException("'path' (array) required.");
                OpenPath(surface, path, refs);
                return new JObject { ["depth"] = surface.ContextStack.Count, ["nodeCount"] = surface.Nodes.Count, ["nodes"] = new JArray(surface.Nodes.Select(n => (JToken)$"{n.ID}:{n.Title}")) };
            }
            case "list_archetypes":
            {
                // every node archetype of the open graph's surface, including the palette-hidden internal ones (ids usable in add_node)
                var arr = new JArray();
                foreach (var grp in surface.NodeArchetypes)
                {
                    if (grp.Archetypes == null) continue;
                    foreach (var a in grp.Archetypes)
                        arr.Add($"{grp.GroupID}/{a.TypeID} {a.Title} [{a.Flags}]");
                }
                return arr;
            }
            case "close_context":
            {
                if (surface.ContextStack.Count <= 1)
                    throw new McpException("Already at the root graph.");
                surface.CloseContext();
                return new JObject { ["depth"] = surface.ContextStack.Count };
            }
            case "add_transition":
            {
                var src = ResolveNode(surface, refs, o["from"]);
                var dst = ResolveNode(surface, refs, o["to"]);
                if (src.Archetype.TypeID == 19 && AnimStateReflect.IsState(dst))
                {
                    // the Entry node stores the first state id in its value
                    src.Values[0] = dst.ID;
                    return new JObject { ["entry"] = src.ID, ["to"] = dst.ID };
                }
                if (!AnimStateReflect.IsState(src)) throw new McpException("'from' is not a state node.");
                if (!AnimStateReflect.IsState(dst)) throw new McpException("'to' is not a state node.");
                var flags = new List<string>();
                if (o["enabled"] == null || (bool)o["enabled"]) flags.Add("Enabled");
                if (o["default_rule"] != null && (bool)o["default_rule"]) flags.Add("UseDefaultRule");
                if (o["solo"] != null && (bool)o["solo"]) flags.Add("Solo");
                if (o["interruption"] is JArray ia) foreach (var f in ia) flags.Add(f.ToString());
                int index = AnimStateReflect.AddTransition(src, dst, dst.ID, (float)(o["blend"] ?? 0.1f), (int)(o["order"] ?? AnimStateReflect.Transitions(src).Count), flags.ToArray());
                AnimStateReflect.Refresh(src);
                return new JObject { ["from"] = src.ID, ["to"] = dst.ID, ["index"] = index };
            }
            case "set_transition":
            {
                var st = ResolveNode(surface, refs, o["state"]);
                if (!AnimStateReflect.IsState(st)) throw new McpException("'state' is not a state node.");
                int ti = (int)o["index"];
                if (o["blend"] != null) AnimStateReflect.SetTransitionBlend(st, ti, (float)o["blend"]);
                AnimStateReflect.Refresh(st);
                return new JObject { ["state"] = st.ID, ["index"] = ti };
            }
            case "comment":
            {
                var area = new Rectangle((float)(o["x"] ?? 0), (float)(o["y"] ?? 0), (float)(o["w"] ?? 300), (float)(o["h"] ?? 200));
                var c = surface.Context.SpawnComment(ref area, (string)o["title"] ?? "Comment", new Color(1f, 1f, 1f, 0.2f), -1);
                return c != null ? "comment added" : "comment failed";
            }
            default:
                throw new McpException($"Unknown op '{op}'.");
            }
        }

        // SurfaceNode.SetValue(s)/OnValuesChanged go through the editor undo stack and default-value editors; the serializer only needs Values.
        private static void SetNodeValue(SurfaceNode node, int index, object value)
        {
            node.Values[index] = value;
            // nested contexts (state / transition graphs) are only written back to their parent when flagged as modified
            node.Context?.MarkAsModified();
        }

        private static void SetNodeValues(SurfaceNode node, object[] values)
        {
            if (node.Values == null || node.Values.Length != values.Length)
                throw new McpException($"Node {node.ID} expects {node.Values?.Length ?? 0} values, got {values.Length}.");
            for (int i = 0; i < values.Length; i++)
                node.Values[i] = values[i];
            node.Context?.MarkAsModified();
        }

        /// <summary>Opens nested sub-graph contexts (state machine -> state / transition rule) so following ops edit them.</summary>
        private static void OpenPath(VisjectSurface surface, JArray path, Dictionary<string, SurfaceNode> refs = null)
        {
            foreach (var item in path)
            {
                var str = item.ToString();
                ISurfaceContext target;
                if (str.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = str.Split(':');
                    if (parts.Length != 3 || !int.TryParse(parts[2], out var ti))
                        throw new McpException($"Bad transition path '{str}', expected \"t:<stateId or ref>:<index>\".");
                    var st = ResolveNode(surface, refs ?? new Dictionary<string, SurfaceNode>(), parts[1]);
                    var sid = st.ID;
                    if (!AnimStateReflect.IsState(st)) throw new McpException($"Node {sid} is not a state.");
                    var count = AnimStateReflect.Transitions(st).Count;
                    if (ti < 0 || ti >= count)
                        throw new McpException($"State {sid} has {count} transitions.");
                    target = AnimStateReflect.TransitionContext(st, ti);
                }
                else
                {
                    var node = ResolveNode(surface, refs ?? new Dictionary<string, SurfaceNode>(), str);
                    var id = node.ID;
                    target = node as ISurfaceContext ?? throw new McpException($"Node {id} ('{node.Title}') has no sub-graph.");
                }
                surface.OpenContext(target);
            }
        }

        private static bool IsRoot(GraphSession g, SurfaceNode node)
        {
            // output nodes (material output, particle emitter root, anim output) can't be removed by the user
            return (node.Archetype.Flags & NodeFlags.NoSpawnViaGUI) != 0 || (node.Archetype.Flags & NodeFlags.NoCloseButton) != 0;
        }

        private static string Describe(Box b) => $"{b.ParentNode.ID}:{b.ID}";

        private static SurfaceNode ResolveNode(VisjectSurface surface, Dictionary<string, SurfaceNode> refs, JToken tok)
        {
            if (tok == null)
                throw new McpException("Missing node reference.");
            var s = tok.ToString();
            if (refs.TryGetValue(s, out var n))
                return n;
            if (uint.TryParse(s, out var id))
            {
                var node = surface.FindNode(id);
                if (node != null)
                    return node;
            }
            throw new McpException($"Unknown node '{s}'.");
        }

        private static Box ResolveBox(VisjectSurface surface, Dictionary<string, SurfaceNode> refs, JToken tok, bool output)
        {
            if (tok == null)
                throw new McpException($"Missing {(output ? "from" : "to")} box.");
            var s = tok.ToString();
            string nodePart = s, boxPart = null;
            int c = s.LastIndexOf(':');
            if (c > 0)
            {
                nodePart = s.Substring(0, c);
                boxPart = s.Substring(c + 1);
            }
            var node = ResolveNode(surface, refs, nodePart);
            return FindBox(node, boxPart, output);
        }

        private static Box FindBox(SurfaceNode node, JToken boxTok, bool output) => FindBox(node, boxTok?.ToString(), output);

        private static Box FindBox(SurfaceNode node, string boxPart, bool output)
        {
            var all = GraphSession.BoxesOf(node).Where(b => b.IsOutput == output).ToList();
            if (boxPart == null)
            {
                if (all.Count == 0)
                    throw new McpException($"Node {node.ID} '{node.Title}' has no {(output ? "output" : "input")} boxes.");
                if (!output)
                    return all.FirstOrDefault(b => b.Connections.Count == 0) ?? all[0];
                return all[0];
            }
            if (int.TryParse(boxPart, out var id))
            {
                var b = all.FirstOrDefault(x => x.ID == id);
                if (b != null)
                    return b;
            }
            var named = all.FirstOrDefault(x => string.Equals(x.Text, boxPart, StringComparison.OrdinalIgnoreCase));
            if (named != null)
                return named;
            var names = string.Join(", ", all.Select(b => $"{b.ID}:{b.Text}"));
            throw new McpException($"Node {node.ID} '{node.Title}' has no {(output ? "output" : "input")} box '{boxPart}'. Available: {names}");
        }

        // ------------------------------------------------------------------ values

        private static object[] CoerceValues(object[] template, JArray arr, object[] current)
        {
            int n = Math.Max(arr.Count, template?.Length ?? 0);
            var res = new object[n];
            for (int i = 0; i < n; i++)
            {
                object tmpl = template != null && i < template.Length ? template[i] : null;
                if (i < arr.Count && arr[i].Type != JTokenType.Null)
                    res[i] = CoerceOne(tmpl, arr[i]);
                else
                    res[i] = current != null && i < current.Length ? current[i] : tmpl;
            }
            return res;
        }

        private static object CoerceOne(object template, JToken tok, ScriptType? hint = null)
        {
            Type t = template?.GetType();
            if (t == null && hint.HasValue && hint.Value != ScriptType.Null)
                t = hint.Value.Type;
            if (t == null)
                return Conv.ToPlain(tok);
            if (t == typeof(byte[]))
                return Convert.FromBase64String(tok.ToString());
            return Conv.FromToken(tok, t);
        }

        private static readonly Dictionary<string, Type> ParamTypes = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
        {
            ["float"] = typeof(float), ["int"] = typeof(int), ["bool"] = typeof(bool), ["uint"] = typeof(uint),
            ["float2"] = typeof(Float2), ["vector2"] = typeof(Vector2), ["float3"] = typeof(Float3), ["vector3"] = typeof(Vector3),
            ["float4"] = typeof(Float4), ["vector4"] = typeof(Vector4), ["color"] = typeof(Color), ["matrix"] = typeof(Matrix),
            ["quaternion"] = typeof(Quaternion), ["transform"] = typeof(Transform), ["string"] = typeof(string),
            ["texture"] = typeof(Texture), ["cubetexture"] = typeof(CubeTexture), ["gputexture"] = typeof(GPUTexture),
            ["gameplayglobals"] = typeof(GameplayGlobals), ["sceneTexture"] = typeof(GPUTexture),
        };

        private static ScriptType ParamType(string name)
        {
            if (ParamTypes.TryGetValue(name, out var t))
                return new ScriptType(t);
            var f = Reflect.FindTypeOrNull(name, out _);
            if (f != null)
                return new ScriptType(f);
            throw new McpException($"Unknown parameter type '{name}'. Use one of: {string.Join(", ", ParamTypes.Keys)} or a full type name.");
        }

        private static object DefaultParamValue(ScriptType t)
        {
            var ty = t.Type;
            if (ty == null) return null;
            if (ty == typeof(string)) return "";
            if (ty == typeof(Color)) return Color.White;
            if (ty == typeof(Matrix)) return Matrix.Identity;
            if (ty == typeof(Quaternion)) return Quaternion.Identity;
            if (ty.IsValueType) return Activator.CreateInstance(ty);
            return null;
        }
    }
}
