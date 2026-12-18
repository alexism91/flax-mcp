using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Asset inspection, materials, prefabs and project settings.</summary>
    public static class AssetTools
    {
        [McpTool("asset_inspect", "Load an asset and describe it: type specific details (texture size, model meshes/materials, material parameters, json data...) plus its public properties.", ReadOnly = true)]
        public static object Inspect([McpParam("Asset path or id")] string asset, [McpParam("Include the full JSON data of a JsonAsset")] bool include_data = true)
        {
            var a = Assets.Load(asset);
            var o = Assets.InfoJson(Assets.Info(asset));
            o["loaded"] = a.IsLoaded;
            o["memoryUsage"] = (long)a.MemoryUsage;

            if (a is JsonAssetBase ja)
            {
                o["dataType"] = ja.DataTypeName;
                if (include_data)
                {
                    var data = ja.Data;
                    if (data != null && data.Length > 20000)
                        o["data"] = data.Substring(0, 20000) + "…(truncated)";
                    else
                    {
                        try { o["data"] = JToken.Parse(data); } catch { o["data"] = data; }
                    }
                }
            }
            if (a is MaterialBase mat)
            {
                o["materialParameters"] = MaterialParams(mat);
                if (a is MaterialInstance mi && mi.BaseMaterial != null)
                    o["baseMaterial"] = Conv.RefOf(mi.BaseMaterial);
            }
            if (a is ModelBase model)
            {
                var slots = new JArray();
                foreach (var s in model.MaterialSlots)
                    slots.Add(new JObject { ["name"] = s.Name, ["material"] = Conv.RefOf(s.Material) });
                o["materialSlots"] = slots;
                o["lods"] = model.LODsCount;
            }
            if (a is TextureBase tex)
            {
                o["width"] = tex.Width;
                o["height"] = tex.Height;
                o["mipLevels"] = tex.MipLevels;
                o["format"] = tex.Format.ToString();
            }
            o["properties"] = Reflect.DumpProperties(a, typeof(Asset), true, 60);
            return o;
        }

        private static JArray MaterialParams(MaterialBase m)
        {
            var arr = new JArray();
            foreach (var p in m.Parameters)
            {
                var po = new JObject { ["name"] = p.Name, ["type"] = p.ParameterType.ToString(), ["public"] = p.IsPublic };
                try
                {
                    po["value"] = Conv.ToToken(p.Value);
                }
                catch
                {
                    // not all parameter types expose a value
                }
                arr.Add(po);
            }
            return arr;
        }

        // ------------------------------------------------------------ materials

        [McpTool("material_get_parameters", "List the parameters of a material or material instance with current values.", ReadOnly = true)]
        public static object MaterialGet([McpParam("Material asset path or id")] string material)
        {
            var m = Assets.Load(material) as MaterialBase;
            if (m == null)
                throw new McpException($"'{material}' is not a material.");
            return MaterialParams(m);
        }

        [McpTool("material_set_parameter", "Set a parameter of a material instance asset and save it. For plain materials (not instances) the value is only set at runtime in memory.", Idempotent = true)]
        public static object MaterialSet(
            [McpParam("Material (instance) asset path or id")] string material,
            [McpParam("Parameter name")] string name,
            [McpParam("Value: number, bool, [x,y,z], [r,g,b,a]/'#RRGGBB' for colors, or an asset path for textures")] JToken value,
            [McpParam("Save the asset to disk")] bool save = true)
        {
            var m = Assets.Load(material) as MaterialBase;
            if (m == null)
                throw new McpException($"'{material}' is not a material.");
            var p = m.GetParameter(name);
            if (p == null)
                throw new McpException($"No parameter '{name}'. Available: {string.Join(", ", m.Parameters.Select(x => x.Name))}");
            object v = Conv.FromToken(value, ClrTypeOf(p.ParameterType));
            m.SetParameterValue(name, v, true);
            if (save && m is MaterialInstance)
            {
                if (m.Save(string.Empty))
                    throw new McpException("Value set but saving the asset failed.");
            }
            return new JObject { ["name"] = name, ["value"] = Conv.ToToken(m.GetParameterValue(name)), ["saved"] = save && m is MaterialInstance };
        }

        private static Type ClrTypeOf(MaterialParameterType t)
        {
            switch (t.ToString())
            {
            case "Bool": return typeof(bool);
            case "Integer": return typeof(int);
            case "Float": return typeof(float);
            case "Vector2": return typeof(Float2);
            case "Vector3": return typeof(Float3);
            case "Vector4": return typeof(Float4);
            case "Color": return typeof(Color);
            case "Matrix": return typeof(Matrix);
            case "Texture":
            case "CubeTexture":
            case "NormalMap":
            case "SceneTexture":
                return typeof(TextureBase);
            case "GPUTexture": return typeof(GPUTexture);
            default: return typeof(object);
            }
        }

        [McpTool("material_set_actor_slot", "Assign a material to a material slot of a StaticModel / AnimatedModel actor.", Idempotent = true)]
        public static object MaterialSlot(string actor, [McpParam("Material asset path or id")] string material, int slot = 0)
        {
            var a = Util.ResolveActor(actor);
            var m = Assets.Load(material) as MaterialBase;
            if (m == null)
                throw new McpException($"'{material}' is not a material.");
            if (a is ModelInstanceActor mia)
            {
                if (slot < 0 || slot >= mia.Entries.Length)
                    throw new McpException($"Slot {slot} out of range (the actor has {mia.Entries.Length} slots; is the model loaded?).");
                var entries = mia.Entries;
                entries[slot].Material = m;
                mia.Entries = entries;
                Util.MarkEdited(a);
                return $"Slot {slot} of '{a.Name}' now uses '{Conv.RelPath(m.Path)}'.";
            }
            throw new McpException($"'{a.Name}' ({a.GetType().Name}) is not a model actor.");
        }

        // ------------------------------------------------------------ prefabs

        [McpTool("prefab_spawn", "Instantiate a prefab into the scene.")]
        public static object PrefabSpawn(
            [McpParam("Prefab asset path or id")] string prefab,
            string parent = null,
            JToken position = null,
            [McpParam("Euler degrees")] JToken rotation = null,
            JToken scale = null,
            string name = null)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode.");
            var p = Assets.Load(prefab) as Prefab;
            if (p == null)
                throw new McpException($"'{prefab}' is not a prefab.");
            var par = parent != null ? Util.ResolveActor(parent) : Util.DefaultParent();
            var pos = position != null && position.Type != JTokenType.Null ? Util.V3(position) : Vector3.Zero;
            var rot = Quaternion.Identity;
            if (rotation != null && rotation.Type != JTokenType.Null)
            {
                var e = Util.F3(rotation);
                rot = Quaternion.Euler(e.X, e.Y, e.Z);
            }
            Float3 sc = Float3.One;
            if (scale != null && scale.Type != JTokenType.Null)
                sc = scale.Type == JTokenType.Integer || scale.Type == JTokenType.Float ? new Float3((float)scale) : Util.F3(scale);
            var actor = PrefabManager.SpawnPrefab(p, par, new Transform(pos, rot, sc));
            if (actor == null)
                throw new McpException("Spawning the prefab failed.");
            if (name != null)
                actor.Name = name;
            Util.MarkEdited(actor);
            var o = Util.Brief(actor);
            o["path"] = ActorTools.PathOf(actor);
            return o;
        }

        [McpTool("prefab_apply", "Apply the changes of a prefab instance back to its prefab asset.")]
        public static object PrefabApply([McpParam("Prefab instance actor")] string actor)
        {
            var a = Util.ResolveActor(actor);
            if (PrefabManager.ApplyAll(a))
                throw new McpException("Applying failed (is the actor a prefab instance?).");
            return $"Applied '{a.Name}' to its prefab.";
        }

        // ------------------------------------------------------------ settings

        private static IEnumerable<string> SettingFiles()
        {
            var content = Path.Combine(Util.ProjectRoot, "Content");
            var gs = Path.Combine(content, "GameSettings.json");
            if (File.Exists(gs))
                yield return gs;
            var dir = Path.Combine(content, "Settings");
            if (Directory.Exists(dir))
            {
                foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x))
                    yield return f;
            }
        }

        [McpTool("settings_list", "List the project settings assets (GameSettings, Physics, Graphics, Layers, Time, Navigation, Input, Audio, ...).", ReadOnly = true)]
        public static object SettingsList()
        {
            var arr = new JArray();
            foreach (var f in SettingFiles())
                arr.Add(Conv.RelPath(f));
            return arr;
        }

        private static JsonAssetBase LoadSettings(string name)
        {
            // "Time", "TimeSettings", "Time Settings" and the project-relative path are all accepted
            Func<string, string> norm = s => s.Replace(" ", "").Replace("Settings", "", StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
            var wanted = norm(Path.GetFileNameWithoutExtension(name));
            var file = SettingFiles().FirstOrDefault(f =>
                Conv.RelPath(f).Equals(name.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) ||
                norm(Path.GetFileNameWithoutExtension(f)) == wanted);
            if (file == null && wanted == "")
                file = SettingFiles().FirstOrDefault();
            if (file == null)
                throw new McpException($"No settings asset '{name}'. Use settings_list.");
            var a = Assets.Load(file) as JsonAssetBase;
            if (a == null)
                throw new McpException($"'{name}' could not be loaded as a json asset.");
            return a;
        }

        [McpTool("settings_get", "Read a settings asset (e.g. 'GameSettings', 'Physics', 'Graphics', 'Time', 'Layers') as JSON.", ReadOnly = true)]
        public static object SettingsGet(string name)
        {
            var a = LoadSettings(name);
            var o = new JObject { ["path"] = Conv.RelPath(a.Path), ["dataType"] = a.DataTypeName };
            try { o["data"] = JToken.Parse(a.Data); } catch { o["data"] = a.Data; }
            return o;
        }

        [McpTool("settings_set", "Merge values into a settings asset and save it. 'values' is a (partial) JSON object that is deep-merged into the existing data, e.g. settings_set('Time', {\"TimeScale\":1.0}).", Idempotent = true)]
        public static object SettingsSet(string name, [McpParam("Partial JSON object to merge")] JObject values)
        {
            var a = LoadSettings(name);
            var path = a.Path;
            // Edit the file itself: JsonAsset.Save(string.Empty) serializes the asset's live Instance object, which
            // silently dropped array members (e.g. the Input mappings) and wrote an empty "Data". The file is the
            // source of truth, so merge into it and reload the asset from disk.
            var backup = File.ReadAllText(path);
            var root = JObject.Parse(backup);
            var cur = root["Data"] as JObject ?? new JObject();
            // Merge arrays by replacing them: a partial array would be ambiguous
            cur.Merge(values, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace, MergeNullValueHandling = MergeNullValueHandling.Merge });
            root["Data"] = cur;
            File.WriteAllText(path, root.ToString(Newtonsoft.Json.Formatting.Indented));
            a.Reload();
            a.WaitForLoaded(5000); // Reload is asynchronous
            // Make sure the reloaded asset really holds the merged values, otherwise restore the previous file
            JObject loaded = null;
            try { loaded = JToken.Parse(a.Data) as JObject; } catch { }
            if (loaded == null || loaded.Count < cur.Count)
            {
                File.WriteAllText(path, backup);
                a.Reload();
                throw new McpException("The settings did not reload correctly; the previous file was restored.");
            }
            if (a.DataTypeName != null && a.DataTypeName.EndsWith("InputSettings", StringComparison.Ordinal))
                Input.SetInputMappingToDefaultSettings();
            return new JObject { ["saved"] = Conv.RelPath(path), ["note"] = "Some settings (graphics, physics layers) need an editor restart or scripts recompile to take full effect." };
        }
    }
}
