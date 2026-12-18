using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEditor.Scripting;
using FlaxEditor.Surface;
using FlaxEditor.Surface.Elements;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp
{
    /// <summary>
    /// Headless host for the editor's own Visject surface (materials, particle emitters, animation graphs...).
    /// Loads the asset surface with the real editor serializer, lets tools edit it and writes it back.
    /// </summary>
    internal sealed class GraphSession : IVisjectSurfaceOwner, ISurfaceContext
    {
        public readonly Asset Asset;
        public readonly string Kind;
        public VisjectSurface Surface;
        public MaterialInfo MaterialInfo;
        private byte[] _data;
        private bool _failed;

        public static readonly string[] Kinds =
        {
            "Material", "MaterialFunction", "ParticleEmitter", "ParticleEmitterFunction", "AnimationGraph", "AnimationGraphFunction",
        };

        private GraphSession(Asset asset, string kind)
        {
            Asset = asset;
            Kind = kind;
        }

        public static GraphSession Open(string assetPathOrId)
        {
            var a = Assets.Load(assetPathOrId, 30000);
            string kind;
            if (a is FlaxEngine.Material) kind = "Material";
            else if (a is MaterialFunction) kind = "MaterialFunction";
            else if (a is ParticleEmitter) kind = "ParticleEmitter";
            else if (a is ParticleEmitterFunction) kind = "ParticleEmitterFunction";
            else if (a is AnimationGraph) kind = "AnimationGraph";
            else if (a is AnimationGraphFunction) kind = "AnimationGraphFunction";
            else throw new McpException($"'{assetPathOrId}' ({a.GetType().Name}) has no Visject graph. Supported: {string.Join(", ", Kinds)}.");

            var s = new GraphSession(a, kind);
            s.Load();
            return s;
        }

        private void Load()
        {
            switch (Kind)
            {
            case "Material":
                var m = (FlaxEngine.Material)Asset;
                MaterialInfo = m.Info;
                _data = m.LoadSurface(true);
                Surface = new MaterialSurface(this, null, null);
                break;
            case "MaterialFunction":
                _data = ((MaterialFunction)Asset).LoadSurface();
                Surface = new MaterialFunctionSurface(this, null, null);
                break;
            case "ParticleEmitter":
                _data = ((ParticleEmitter)Asset).LoadSurface(true);
                Surface = new ParticleEmitterSurface(this, null, null);
                break;
            case "ParticleEmitterFunction":
                _data = ((ParticleEmitterFunction)Asset).LoadSurface();
                Surface = new ParticleEmitterFunctionSurface(this, null, null);
                break;
            case "AnimationGraph":
                _data = ((AnimationGraph)Asset).LoadSurface();
                Surface = new AnimGraphSurface(this, null, null);
                break;
            default:
                _data = ((AnimationGraphFunction)Asset).LoadSurface();
                Surface = new AnimationGraphFunctionSurface(this, null, null);
                break;
            }

            if (_data == null || _data.Length == 0)
                throw new McpException("The asset has no graph data (it may be empty or still loading).");
            if (Surface.Load())
                throw new McpException("The editor failed to load the graph surface (see log_read).");
        }

        /// <summary>Serializes the surface and writes it back to the asset.</summary>
        public void Save()
        {
            _failed = false;
            _data = null;
            if (Surface.Save())
                throw new McpException("The editor failed to serialize the graph (see log_read).");
            if (_failed)
                throw new McpException("Writing the graph back to the asset failed (see log_read).");
            if (_data == null)
                throw new McpException("Surface did not produce any data.");
            // make the in-memory asset (parameters, material info, shaders) match the file that was just written
            try
            {
                Asset.Reload();
                Asset.WaitForLoaded(15000);
            }
            catch (Exception ex)
            {
                FlaxEditor.Editor.LogWarning(ex);
            }
        }

        public void Dispose()
        {
            try { Surface?.Dispose(); } catch { }
            Surface = null;
        }

        // -- ISurfaceContext
        public Asset SurfaceAsset => Asset;
        public string SurfaceName => Asset?.Path ?? "graph";
        public VisjectSurfaceContext ParentContext => null;
        public void OnContextCreated(VisjectSurfaceContext context) { }

        public byte[] SurfaceData
        {
            get => _data;
            set
            {
                _data = value;
                try
                {
                    bool err;
                    switch (Kind)
                    {
                    case "Material":
                        err = ((FlaxEngine.Material)Asset).SaveSurface(value, MaterialInfo);
                        break;
                    case "MaterialFunction": err = ((MaterialFunction)Asset).SaveSurface(value); break;
                    case "ParticleEmitter": err = ((ParticleEmitter)Asset).SaveSurface(value); break;
                    case "ParticleEmitterFunction": err = ((ParticleEmitterFunction)Asset).SaveSurface(value); break;
                    case "AnimationGraph": err = ((AnimationGraph)Asset).SaveSurface(value); break;
                    default: err = ((AnimationGraphFunction)Asset).SaveSurface(value); break;
                    }
                    if (err)
                        _failed = true;
                }
                catch (Exception ex)
                {
                    FlaxEditor.Editor.LogWarning(ex);
                    _failed = true;
                }
            }
        }

        // -- IVisjectSurfaceOwner
        public FlaxEditor.Undo Undo => null;
        public void OnSurfaceEditedChanged() { }
        public void OnSurfaceGraphEdited() { }
        public void OnSurfaceClose() { }

        // ---------------------------------------------------------------- helpers

        public IEnumerable<(GroupArchetype group, NodeArchetype arch)> Archetypes()
        {
            foreach (var g in Surface.NodeArchetypes)
            {
                if (g.Archetypes == null)
                    continue;
                foreach (var a in g.Archetypes)
                {
                    bool ok;
                    try { ok = Surface.CanUseNodeType(g, a); }
                    catch { ok = true; }
                    if (ok)
                        yield return (g, a);
                }
            }
        }

        public bool FindArchetype(JToken groupTok, JToken typeTok, out GroupArchetype group, out NodeArchetype arch)
        {
            group = null;
            arch = null;
            if (typeTok == null)
                return false;
            // numeric ids
            if (typeTok.Type == JTokenType.Integer && groupTok != null && groupTok.Type == JTokenType.Integer)
            {
                ushort gid = (ushort)(int)groupTok, tid = (ushort)(int)typeTok;
                foreach (var (g, a) in Archetypes())
                    if (g.GroupID == gid && a.TypeID == tid) { group = g; arch = a; return true; }
                // internal nodes (state machine entry / any state / outputs) are hidden from the palette: allow them by id
                foreach (var g in Surface.NodeArchetypes)
                {
                    if (g.Archetypes == null || g.GroupID != gid)
                        continue;
                    foreach (var a in g.Archetypes)
                        if (a.TypeID == tid) { group = g; arch = a; return true; }
                }
                return false;
            }

            string title = (string)typeTok;
            string gname = groupTok?.Type == JTokenType.String ? (string)groupTok : null;
            NodeArchetype best = null;
            GroupArchetype bestG = null;
            foreach (var (g, a) in Archetypes())
            {
                if (gname != null && !string.Equals(g.Name, gname, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase))
                {
                    if (best == null) { best = a; bestG = g; }
                }
            }
            if (best == null && gname == null)
            {
                foreach (var (g, a) in Archetypes())
                    if (a.AlternativeTitles != null && a.AlternativeTitles.Any(t => string.Equals(t, title, StringComparison.OrdinalIgnoreCase)))
                    { best = a; bestG = g; break; }
            }
            if (best == null)
            {
                foreach (var g in Surface.NodeArchetypes)
                {
                    if (g.Archetypes == null || (gname != null && !string.Equals(g.Name, gname, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    foreach (var a in g.Archetypes)
                        if (string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase)) { best = a; bestG = g; break; }
                    if (best != null) break;
                }
            }
            group = bestG;
            arch = best;
            return best != null;
        }

        public static string TypeStr(ScriptType t)
        {
            if (t == ScriptType.Null)
                return null;
            try { return t.ToString(); } catch { return "?"; }
        }

        public static IEnumerable<Box> BoxesOf(SurfaceNode n)
        {
            foreach (var e in n.Elements)
                if (e is Box b)
                    yield return b;
        }

        public static JObject NodeJson(SurfaceNode n, bool withValues = true)
        {
            var o = new JObject
            {
                ["id"] = n.ID,
                ["group"] = n.GroupArchetype?.Name,
                ["groupId"] = n.GroupArchetype?.GroupID,
                ["typeId"] = n.Archetype?.TypeID,
                ["title"] = n.Title,
                ["x"] = Conv.R(n.Location.X),
                ["y"] = Conv.R(n.Location.Y),
            };
            if (withValues && n.Values != null && n.Values.Length > 0)
            {
                var vals = new JArray();
                foreach (var v in n.Values)
                {
                    try { vals.Add(Conv.ToToken(v)); } catch { vals.Add(v?.ToString()); }
                }
                o["values"] = vals;
            }
            var ins = new JArray();
            var outs = new JArray();
            foreach (var b in BoxesOf(n))
            {
                var bo = new JObject { ["box"] = b.ID, ["name"] = b.Text, ["type"] = TypeStr(b.CurrentType) };
                if (b is InputBox ib)
                {
                    if (ib.Connections.Count > 0)
                        bo["from"] = new JArray(ib.Connections.Select(c => $"{c.ParentNode.ID}:{c.ID}"));
                    else if (ib.HasValue)
                    {
                        try { bo["default"] = Conv.ToToken(ib.Value); } catch { }
                    }
                    ins.Add(bo);
                }
                else
                {
                    if (b.Connections.Count > 0)
                        bo["to"] = new JArray(b.Connections.Select(c => $"{c.ParentNode.ID}:{c.ID}"));
                    outs.Add(bo);
                }
            }
            if (AnimStateReflect.IsState(n))
            {
                var tl = AnimStateReflect.Transitions(n);
                if (tl.Count > 0)
                {
                    var ts = new JArray();
                    for (int i = 0; i < tl.Count; i++)
                    {
                        var t = tl[i];
                        ts.Add(new JObject
                        {
                            ["index"] = i,
                            ["to"] = Conv.ToToken(AnimStateReflect.Get(AnimStateReflect.Get(t, "DestinationState") ?? new object(), "ID")),
                            ["blend"] = Conv.ToToken(AnimStateReflect.Get(t, "BlendDuration")),
                            ["defaultRule"] = Conv.ToToken(AnimStateReflect.Get(t, "UseDefaultRule")),
                            ["enabled"] = Conv.ToToken(AnimStateReflect.Get(t, "Enabled")),
                            ["order"] = Conv.ToToken(AnimStateReflect.Get(t, "Order")),
                        });
                    }
                    o["transitions"] = ts;
                }
            }
            if (ins.Count > 0) o["inputs"] = ins;
            if (outs.Count > 0) o["outputs"] = outs;
            return o;
        }

        public JObject Describe(bool withValues = true)
        {
            var nodes = new JArray();
            foreach (var n in Surface.Nodes)
                nodes.Add(NodeJson(n, withValues));
            var pars = new JArray();
            foreach (var p in Surface.Parameters)
            {
                var po = new JObject { ["id"] = Conv.Id(p.ID), ["name"] = p.Name, ["type"] = TypeStr(p.Type), ["public"] = p.IsPublic };
                try { po["value"] = Conv.ToToken(p.Value); } catch { }
                pars.Add(po);
            }
            var comments = new JArray();
            foreach (var c in Surface.Comments)
                comments.Add(new JObject { ["title"] = c.Title, ["x"] = Conv.R(c.Location.X), ["y"] = Conv.R(c.Location.Y), ["w"] = Conv.R(c.Width), ["h"] = Conv.R(c.Height) });
            var res = new JObject
            {
                ["asset"] = Conv.RefOf(Asset),
                ["kind"] = Kind,
                ["nodeCount"] = Surface.Nodes.Count,
                ["nodes"] = nodes,
                ["parameters"] = pars,
            };
            if (comments.Count > 0) res["comments"] = comments;
            if (Kind == "Material")
                res["materialInfo"] = MaterialInfoJson(MaterialInfo);
            return res;
        }

        public static JObject MaterialInfoJson(MaterialInfo i)
        {
            return new JObject
            {
                ["domain"] = i.Domain.ToString(),
                ["blendMode"] = i.BlendMode.ToString(),
                ["shadingModel"] = i.ShadingModel.ToString(),
                ["usageFlags"] = i.UsageFlags.ToString(),
                ["featuresFlags"] = i.FeaturesFlags.ToString(),
                ["decalBlendingMode"] = i.DecalBlendingMode.ToString(),
                ["postFxLocation"] = i.PostFxLocation.ToString(),
                ["cullMode"] = i.CullMode.ToString(),
                ["transparentLightingMode"] = i.TransparentLightingMode.ToString(),
                ["maskThreshold"] = Conv.R(i.MaskThreshold),
                ["opacityThreshold"] = Conv.R(i.OpacityThreshold),
                ["tessellationMode"] = i.TessellationMode.ToString(),
                ["maxTessellationFactor"] = i.MaxTessellationFactor,
            };
        }
    }
}
