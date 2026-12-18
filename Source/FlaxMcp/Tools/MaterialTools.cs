using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using FlaxEditor;
using FlaxEditor.Surface;
using FlaxEditor.Surface.Elements;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp.Tools
{
    /// <summary>Material creation (domain, blend mode...), material info and generated shader source.</summary>
    public static class MaterialTools
    {
        private const string InfoDoc =
            "Settings keys (case/underscore insensitive): Domain (Surface, PostProcess, Decal, GUI, Terrain, Particle, Deformable, VolumeParticle), " +
            "BlendMode (Opaque, Transparent, Additive, Multiply), ShadingModel (Unlit, Lit, Subsurface, Foliage, CustomLit), CullMode, " +
            "UsageFlags (UseMask|UseEmissive|UsePositionOffset|UseVertexColor|UseNormal|UseDisplacement|UseRefraction), FeaturesFlags (Wireframe, DisableDepthTest, DisableDepthWrite, DisableFog, DisableReflections, DisableDistortion, ScreenSpaceReflections, GlobalIllumination, DisableShadows...), " +
            "DecalBlendingMode, TransparentLightingMode, PostFxLocation, MaskThreshold, OpacityThreshold, TessellationMode (None, Flat, PointNormal, Phong), MaxTessellationFactor.";

        [McpTool("material_get_info", "Get the surface-material settings (domain, blend mode, shading model, flags...) of a Material asset, plus its parameters.", ReadOnly = true)]
        public static object GetInfo([McpParam("Material asset path or id")] string material)
        {
            var g = GraphSession.Open(material);
            try
            {
                if (g.Kind != "Material")
                    throw new McpException("Only Material assets (not instances/functions) have material info.");
                var o = new JObject { ["asset"] = Conv.RefOf(g.Asset), ["info"] = GraphSession.MaterialInfoJson(g.MaterialInfo) };
                var pars = new JArray();
                foreach (var p in g.Surface.Parameters)
                {
                    var po = new JObject { ["name"] = p.Name, ["type"] = GraphSession.TypeStr(p.Type), ["public"] = p.IsPublic };
                    try { po["value"] = Conv.ToToken(p.Value); } catch { }
                    pars.Add(po);
                }
                o["parameters"] = pars;
                o["nodeCount"] = g.Surface.Nodes.Count;
                return o;
            }
            finally { g.Dispose(); }
        }

        [McpTool("material_set_info", "Change the settings of a Material asset (domain, blend mode, shading model, flags, thresholds...) and save it. " + InfoDoc)]
        public static object SetInfo(
            [McpParam("Material asset path or id")] string material,
            [McpParam("Object of setting -> value")] JObject settings)
        {
            var g = GraphSession.Open(material);
            try
            {
                if (g.Kind != "Material")
                    throw new McpException("Only Material assets have material info.");
                g.MaterialInfo = ApplyInfo(g.MaterialInfo, settings);
                g.Save();
                return GraphSession.MaterialInfoJson(g.MaterialInfo);
            }
            finally { g.Dispose(); }
        }

        [McpTool("material_create", "Create a Material asset with the chosen domain / blend mode / shading model and optionally wire simple constant inputs (base color, emissive, roughness, metalness, opacity). For anything more complex follow up with graph_edit. " + InfoDoc)]
        public static object Create(
            [McpParam("Output path, e.g. 'Content/Materials/Red.flax'")] string path,
            [McpParam("Material settings, e.g. {\"Domain\":\"Surface\",\"BlendMode\":\"Transparent\"}")] JObject settings = null,
            [McpParam("Base color: [r,g,b,a] or '#RRGGBB'")] JToken color = null,
            [McpParam("Emissive color")] JToken emissive = null,
            [McpParam("Roughness 0..1")] JToken roughness = null,
            [McpParam("Metalness 0..1")] JToken metalness = null,
            [McpParam("Opacity 0..1 (needs BlendMode Transparent/Additive)")] JToken opacity = null)
        {
            var full = Util.ProjectPath(path);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            if (File.Exists(full))
                throw new McpException($"'{path}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            if (Editor.CreateAsset("Material", full))
                throw new McpException("Material creation failed (see log_read).");

            return new McpDeferred
            {
                TimeoutSeconds = 20,
                IsReady = () => FlaxEngine.Content.GetAssetInfo(full, out _),
                GetResult = () =>
                {
                    var g = GraphSession.Open(Conv.RelPath(full));
                    try
                    {
                        if (settings != null)
                            g.MaterialInfo = ApplyInfo(g.MaterialInfo, settings);
                        var root = g.Surface.FindNode((ushort)1, (ushort)1);
                        int y = 0;
                        if (root != null)
                        {
                            if (color != null) WireConst(g, root, "Color", "Color", color, ref y);
                            if (emissive != null) WireConst(g, root, "Emissive", "Color", emissive, ref y);
                            if (roughness != null) WireConst(g, root, "Roughness", "Float", roughness, ref y);
                            if (metalness != null) WireConst(g, root, "Metalness", "Float", metalness, ref y);
                            if (opacity != null) WireConst(g, root, "Opacity", "Float", opacity, ref y);
                        }
                        g.Surface.MarkAsEdited(true);
                        g.Save();
                        var info = Assets.InfoJson(Assets.Info(Conv.RelPath(full)));
                        info["info"] = GraphSession.MaterialInfoJson(g.MaterialInfo);
                        info["nodeCount"] = g.Surface.Nodes.Count;
                        return info;
                    }
                    finally { g.Dispose(); }
                },
                OnTimeout = () => $"Material created at '{Conv.RelPath(full)}' but not yet registered; call content_refresh and material_set_info.",
            };
        }

        private static void WireConst(GraphSession g, SurfaceNode root, string rootInput, string constTitle, JToken value, ref int y)
        {
            if (!g.FindArchetype("Constants", constTitle, out var grp, out var arch))
                throw new McpException($"Constant node '{constTitle}' not found.");
            object[] vals = null;
            if (arch.DefaultValues != null && arch.DefaultValues.Length > 0)
            {
                vals = (object[])arch.DefaultValues.Clone();
                vals[0] = Conv.FromToken(value, vals[0].GetType());
            }
            var node = g.Surface.Context.SpawnNode(grp, arch, new Float2(-350, y), vals);
            y += 150;
            var from = GraphSession.BoxesOf(node).First(b => b.IsOutput);
            var to = GraphSession.BoxesOf(root).FirstOrDefault(b => !b.IsOutput && string.Equals(b.Text, rootInput, StringComparison.OrdinalIgnoreCase));
            if (to == null)
                throw new McpException($"Material has no input '{rootInput}'.");
            to.CreateConnection(from);
        }

        internal static MaterialInfo ApplyInfo(MaterialInfo info, JObject settings)
        {
            object boxed = info;
            foreach (var p in settings.Properties())
            {
                var key = p.Name.Replace("_", "").Replace(" ", "");
                var f = typeof(MaterialInfo).GetFields(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase));
                if (f == null)
                {
                    var names = string.Join(", ", typeof(MaterialInfo).GetFields(BindingFlags.Public | BindingFlags.Instance).Select(x => x.Name));
                    throw new McpException($"Unknown material setting '{p.Name}'. Valid: {names}");
                }
                f.SetValue(boxed, Conv.FromToken(p.Value, f.FieldType));
            }
            return (MaterialInfo)boxed;
        }

        [McpTool("shader_source", "Get the generated shader source code of a Material, ParticleEmitter or Shader asset (useful to debug material graphs).", ReadOnly = true)]
        public static object ShaderSource(
            [McpParam("Asset path or id")] string asset,
            [McpParam("Maximum characters to return")] int max_chars = 40000,
            [McpParam("Start offset (characters), to page through long sources")] int offset = 0)
        {
            var a = Assets.Load(asset, 30000);
            string src;
            if (a is FlaxEngine.Material m) src = Editor.GetShaderSourceCode(m);
            else if (a is ParticleEmitter pe) src = Editor.GetShaderSourceCode(pe);
            else if (a is Shader sh) src = Editor.GetShaderSourceCode(sh);
            else if (a is MaterialInstance mi && mi.BaseMaterial is FlaxEngine.Material bm) src = Editor.GetShaderSourceCode(bm);
            else throw new McpException($"'{asset}' ({a.GetType().Name}) has no generated shader source.");
            src = src ?? "";
            offset = Math.Max(0, Math.Min(offset, src.Length));
            var part = src.Substring(offset, Math.Min(max_chars, src.Length - offset));
            return new JObject { ["totalChars"] = src.Length, ["offset"] = offset, ["source"] = part, ["truncated"] = offset + part.Length < src.Length };
        }
    }
}
