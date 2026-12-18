using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEditor.Content;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Content browser operations: list, search, move, copy, delete, create and import assets.</summary>
    public static class ContentTools
    {
        private static IEnumerable<AssetInfo> ProjectAssets()
        {
            var root = Path.GetFullPath(Util.ProjectRoot);
            foreach (var id in FlaxEngine.Content.GetAllAssets())
            {
                if (!FlaxEngine.Content.GetAssetInfo(id, out var info) || string.IsNullOrEmpty(info.Path))
                    continue;
                string full;
                try
                {
                    full = Path.GetFullPath(info.Path);
                }
                catch
                {
                    continue;
                }
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Util.IsProtectedPath(full))
                    continue;
                yield return info;
            }
        }

        private static bool TypeMatches(AssetInfo info, string type)
        {
            return string.IsNullOrEmpty(type) || info.TypeName.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        [McpTool("content_list", "List the files and sub-folders of a project folder (default 'Content'). Assets are shown with id and type.", ReadOnly = true)]
        public static object List(
            [McpParam("Project-relative folder, e.g. 'Content/Models'")] string folder = "Content",
            [McpParam("Recurse into sub-folders")] bool recursive = false,
            [McpParam("Only assets whose type name contains this (e.g. 'Model', 'Material', 'Texture', 'Scene', 'Prefab', 'JsonAsset')")] string type = null,
            int limit = 200)
        {
            var dir = Util.ProjectPath(folder);
            if (!Directory.Exists(dir))
                throw new McpException($"Folder '{folder}' does not exist.");
            if (Util.IsProtectedPath(dir))
                throw new McpException($"'{folder}' is a protected folder.");
            var folders = new JArray();
            var assets = new JArray();
            var files = new JArray();
            int total = 0;
            var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

            if (!recursive)
            {
                foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x))
                    folders.Add(Path.GetFileName(d));
            }
            foreach (var f in Directory.EnumerateFiles(dir, "*", opt).OrderBy(x => x))
            {
                if (Util.IsProtectedPath(f))
                    continue;
                if (Util.IsAssetFile(f) && FlaxEngine.Content.GetAssetInfo(Util.ToEnginePath(f), out var info))
                {
                    if (!TypeMatches(info, type))
                        continue;
                    total++;
                    if (assets.Count < limit)
                        assets.Add(new JObject { ["path"] = Conv.RelPath(info.Path), ["id"] = Conv.Id(info.ID), ["type"] = info.TypeName });
                }
                else if (type == null)
                {
                    total++;
                    if (files.Count < limit)
                        files.Add(Conv.RelPath(f));
                }
            }
            var res = new JObject { ["folder"] = Conv.RelPath(dir), ["total"] = total };
            if (folders.Count > 0)
                res["folders"] = folders;
            res["assets"] = assets;
            if (files.Count > 0)
                res["otherFiles"] = files;
            if (total > limit)
                res["truncated"] = true;
            return res;
        }

        [McpTool("content_search", "Search all project assets by name/path substring and/or type.", ReadOnly = true)]
        public static object Search(
            [McpParam("Substring of the asset path (case-insensitive)")] string query = null,
            [McpParam("Type name filter, e.g. 'Model', 'Material', 'Texture', 'SceneAsset', 'Prefab', 'AudioClip', 'JsonAsset'")] string type = null,
            int limit = 100)
        {
            var arr = new JArray();
            int total = 0;
            foreach (var info in ProjectAssets().OrderBy(i => i.Path))
            {
                if (!TypeMatches(info, type))
                    continue;
                if (!string.IsNullOrEmpty(query) && Conv.RelPath(info.Path).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                total++;
                if (arr.Count < limit)
                    arr.Add(new JObject { ["path"] = Conv.RelPath(info.Path), ["id"] = Conv.Id(info.ID), ["type"] = info.TypeName });
            }
            return new JObject { ["total"] = total, ["returned"] = arr.Count, ["assets"] = arr };
        }

        [McpTool("content_types", "Count of project assets per type (an overview of what the project contains).", ReadOnly = true)]
        public static object Types()
        {
            var counts = new SortedDictionary<string, int>();
            foreach (var info in ProjectAssets())
            {
                counts.TryGetValue(info.TypeName, out var c);
                counts[info.TypeName] = c + 1;
            }
            var o = new JObject();
            foreach (var kv in counts.OrderByDescending(k => k.Value))
                o[kv.Key] = kv.Value;
            return o;
        }

        [McpTool("content_info", "Basic info about an asset (id, path, type, loaded state, referenced assets).", ReadOnly = true)]
        public static object Info([McpParam("Asset path or id")] string asset)
        {
            var info = Assets.Info(asset);
            var o = Assets.InfoJson(info);
            var full = info.Path;
            if (File.Exists(full))
            {
                var fi = new FileInfo(full);
                o["sizeBytes"] = fi.Length;
                o["modified"] = fi.LastWriteTime.ToString("s");
            }
            var loaded = FlaxEngine.Content.GetAsset(info.ID);
            o["loaded"] = loaded != null && loaded.IsLoaded;
            if (loaded != null)
            {
                var refs = new JArray();
                foreach (var r in loaded.GetReferences())
                {
                    if (FlaxEngine.Content.GetAssetInfo(r, out var ri))
                        refs.Add(Conv.RelPath(ri.Path));
                }
                o["references"] = refs;
            }
            return o;
        }

        [McpTool("content_create_folder", "Create a folder inside the project (e.g. 'Content/Materials/Env').", Idempotent = true)]
        public static object CreateFolder(string path)
        {
            var full = Util.ProjectPath(path);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            Directory.CreateDirectory(full);
            RefreshParent(full);
            return $"Folder '{Conv.RelPath(full)}' ready.";
        }

        private static void RefreshParent(string full)
        {
            try
            {
                var parent = Path.GetDirectoryName(full);
                var item = Editor.Instance.ContentDatabase.Find(parent);
                if (item != null)
                    Editor.Instance.ContentDatabase.RefreshFolder(item, true);
            }
            catch
            {
                // the content database will pick it up eventually
            }
        }

        [McpTool("content_move", "Move or rename an asset or folder inside the project. References from other assets are preserved when the asset is registered in the content database.")]
        public static object Move(string from, string to)
        {
            var src = Util.ProjectPath(from, true);
            var dst = Util.ProjectPath(to);
            if (Util.IsProtectedPath(src) || Util.IsProtectedPath(dst))
                throw new McpException("Protected folder.");
            if (File.Exists(dst) || Directory.Exists(dst))
                throw new McpException($"'{to}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            var db = Editor.Instance.ContentDatabase;
            var item = db.Find(src);
            if (item != null)
                db.Move(item, dst);
            else if (Directory.Exists(src))
                Directory.Move(src, dst);
            else
                File.Move(src, dst);
            return new JObject { ["moved"] = Conv.RelPath(src), ["to"] = Conv.RelPath(dst), ["note"] = "If the editor shows stale content, call content_refresh." };
        }

        [McpTool("content_copy", "Copy an asset to a new path (a new asset id is generated).")]
        public static object Copy(string from, string to)
        {
            var src = Util.ProjectPath(from, true);
            var dst = Util.ProjectPath(to);
            if (File.Exists(dst))
                throw new McpException($"'{to}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            var db = Editor.Instance.ContentDatabase;
            var item = db.Find(src);
            if (item == null)
                throw new McpException($"'{from}' is not known to the content database.");
            db.Copy(item, dst);
            return new JObject { ["copied"] = Conv.RelPath(src), ["to"] = Conv.RelPath(dst) };
        }

        [McpTool("content_delete", "Delete an asset or an (empty or not) folder from the project. Cannot be undone.", Destructive = true)]
        public static object Delete(string path)
        {
            var full = Util.ProjectPath(path, true);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            var root = Path.GetFullPath(Util.ProjectRoot);
            var content = Path.Combine(root, "Content");
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.Equals(content, StringComparison.OrdinalIgnoreCase))
                throw new McpException("Refusing to delete the project or its Content root.");
            var db = Editor.Instance.ContentDatabase;
            var item = db.Find(full);
            if (item != null)
                db.Delete(item, false);
            else if (File.Exists(full) && FlaxEngine.Content.GetAssetInfo(full, out _))
                FlaxEngine.Content.DeleteAsset(full);
            else if (Directory.Exists(full))
                Directory.Delete(full, true);
            else
                File.Delete(full);
            // the content database can defer the actual removal; make sure the file is really gone
            try
            {
                if (File.Exists(full))
                    File.Delete(full);
                else if (Directory.Exists(full))
                    Directory.Delete(full, true);
            }
            catch (IOException ex)
            {
                throw new McpException($"Could not delete '{path}': {ex.Message}");
            }
            return $"Deleted '{Conv.RelPath(full)}'.";
        }

        [McpTool("content_refresh", "Refresh the editor's content database for a folder (after files were changed on disk).", Idempotent = true)]
        public static object Refresh(string folder = "Content")
        {
            var full = Util.ProjectPath(folder);
            var item = Editor.Instance.ContentDatabase.Find(full);
            if (item == null)
                throw new McpException($"'{folder}' is not part of the content database.");
            Editor.Instance.ContentDatabase.RefreshFolder(item, true);
            return "Refreshed.";
        }

        [McpTool("content_create", "Create a new asset of a basic type. Types: Material, MaterialInstance, CollisionData, AnimationGraph, SkeletonMask, ParticleEmitter, ParticleSystem, SceneAnimation, MaterialFunction, ParticleEmitterFunction, AnimationGraphFunction, Animation, BehaviorTree, VisualScript, Prefab (from an actor), JsonAsset. For scenes use scene_create.")]
        public static object Create(
            [McpParam("Asset type (see description)")] string type,
            [McpParam("Output path, e.g. 'Content/Materials/Red.flax'")] string path,
            [McpParam("VisualScript: base class name (default 'Script'); JsonAsset: data type name (e.g. PhysicalMaterial); Prefab: source actor id/name; MaterialInstance: base material path")] string arg = null,
            [McpParam("JsonAsset: initial data as a JSON object, e.g. {\"Friction\":0.5}")] JObject data = null)
        {
            var t = type.Trim();
            // JSON assets (physical materials, settings, game data...) are plain-text '.json' files in Flax, not '.flax'
            // binary packages: a JSON file named '.flax' is rejected by the engine ("Invalid asset magic code").
            if (t.Equals("JsonAsset", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                path = path.EndsWith(".flax", StringComparison.OrdinalIgnoreCase) ? path.Substring(0, path.Length - 5) + ".json" : path + ".json";
            var full = Util.ProjectPath(path);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            if (File.Exists(full))
                throw new McpException($"'{path}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            var ed = Editor.Instance;

            if (t.Equals("Prefab", StringComparison.OrdinalIgnoreCase))
            {
                if (arg == null)
                    throw new McpException("Prefab: pass the source actor in 'arg'.");
                if (!full.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    full += ".prefab";
                var actor = Util.ResolveActor(arg);
                if (PrefabManager.CreatePrefab(actor, full, true))
                    throw new McpException("Prefab creation failed (see log_read).");
            }
            else if (t.Equals("VisualScript", StringComparison.OrdinalIgnoreCase))
            {
                Editor.CreateVisualScript(full, arg ?? "Script");
            }
            else if (t.Equals("JsonAsset", StringComparison.OrdinalIgnoreCase))
            {
                if (arg == null)
                    throw new McpException("JsonAsset: pass the data type name in 'arg' (e.g. a class in the project).");
                var dataType = Reflect.FindType(arg);
                // Build a default instance and set the given members one by one: deserializing a whole native-backed
                // class (PhysicalMaterial...) from JSON throws ArgumentNullException.
                object instance = Activator.CreateInstance(dataType);
                if (data != null)
                {
                    foreach (var p in data.Properties())
                        Reflect.SetPath(instance, dataType, p.Name, p.Value);
                }
                if (Editor.SaveJsonAsset(full, instance))
                    throw new McpException("Failed to save the json asset.");
            }
            else
            {
                if (!Enum.TryParse<Editor.NewAssetType>(t, true, out var kind))
                    throw new McpException($"Unknown asset type '{type}'. Valid: {string.Join(", ", Enum.GetNames(typeof(Editor.NewAssetType)))}, VisualScript, Prefab, JsonAsset.");
                if (Editor.CreateAsset(kind.ToString(), full))
                    throw new McpException("Asset creation failed (see log_read).");
            }

            return new McpDeferred
            {
                TimeoutSeconds = 20,
                IsReady = () => FlaxEngine.Content.GetAssetInfo(full, out _),
                GetResult = () =>
                {
                    FlaxEngine.Content.GetAssetInfo(full, out var info);
                    var o = Assets.InfoJson(info);
                    if (t.Equals("MaterialInstance", StringComparison.OrdinalIgnoreCase) && arg != null)
                    {
                        var mi = FlaxEngine.Content.Load<MaterialInstance>(info.ID, 10000);
                        if (mi != null)
                        {
                            mi.BaseMaterial = Assets.Load(arg) as MaterialBase;
                            mi.Save(string.Empty);
                            o["baseMaterial"] = arg;
                        }
                    }
                    return o;
                },
                OnTimeout = () => $"Asset created at '{Conv.RelPath(full)}' but not yet registered; call content_refresh.",
            };
        }

        [McpTool("content_import_model", "Import a model file (fbx, glb, gltf, obj) with explicit type: Model, SkinnedModel (skeleton + skinning) or Animation (animation clips only). Overwrites an existing asset of the same name.", Unsafe = true)]
        public static object ImportModel(
            [McpParam("Absolute path of the source file")] string file,
            [McpParam("Target project folder, e.g. 'Content/Models'")] string folder = "Content",
            [McpParam("Model, SkinnedModel or Animation")] string type = "SkinnedModel",
            [McpParam("Import scale")] float scale = 1.0f,
            [McpParam("Import materials")] bool importMaterials = true,
            [McpParam("Import textures embedded/referenced by the file")] bool importTextures = true,
            [McpParam("Split every object/animation clip into its own asset (needed to import all animation clips)")] bool splitObjects = false,
            [McpParam("Import materials as instances of nothing / skip materials entirely (creates empty slots)")] bool emptySlotsOnly = false)
        {
            if (!File.Exists(file))
                throw new McpException($"File '{file}' does not exist.");
            if (!Enum.TryParse<FlaxEngine.Tools.ModelTool.ModelType>(type, true, out var modelType))
                throw new McpException("type must be Model, SkinnedModel or Animation.");
            var dir = Util.ProjectPath(folder);
            Directory.CreateDirectory(dir);
            var db = Editor.Instance.ContentDatabase;
            var target = db.Find(dir) as ContentFolder;
            if (target == null)
            {
                RefreshParent(dir);
                target = db.Find(dir) as ContentFolder;
            }
            if (target == null)
                throw new McpException($"'{folder}' is not a content folder known to the editor.");
            var options = FlaxEngine.Tools.ModelTool.Options.Default;
            options.Type = modelType;
            options.Scale = scale;
            options.ImportMaterials = importMaterials;
            options.ImportTextures = importTextures;
            options.SplitObjects = splitObjects;
            options.CreateEmptyMaterialSlots = emptySlotsOnly;
            var importing = Editor.Instance.ContentImporting;
            importing.Import(file, target, true, options);
            var expectedName = Path.GetFileNameWithoutExtension(file);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sawImporting = false;
            return new McpDeferred
            {
                TimeoutSeconds = 180,
                IsReady = () =>
                {
                    if (importing.IsImporting)
                    {
                        sawImporting = true;
                        return false;
                    }
                    return sawImporting || clock.Elapsed.TotalSeconds > 10;
                },
                GetResult = () =>
                {
                    var found = new JArray();
                    foreach (var f in Directory.EnumerateFiles(dir, expectedName + ".*"))
                    {
                        if (FlaxEngine.Content.GetAssetInfo(Util.ToEnginePath(f), out var info))
                            found.Add(Assets.InfoJson(info));
                    }
                    return new JObject { ["imported"] = found, ["note"] = found.Count == 0 ? "Nothing registered; check log_read for importer errors." : null };
                },
            };
        }

        [McpTool("content_import_texture", "Import a texture file with explicit settings. type: ColorRGB, ColorRGBA, NormalMap, GrayScale, HdrRGBA, HdrRGB. Overwrites an existing asset of the same name.", Unsafe = true)]
        public static object ImportTexture(
            [McpParam("Absolute path of the source image")] string file,
            [McpParam("Target project folder, e.g. 'Content/Textures'")] string folder = "Content",
            [McpParam("Texture format type: ColorRGB, ColorRGBA, NormalMap, GrayScale...")] string type = "ColorRGB",
            [McpParam("Treat the image as sRGB (color maps) - must be false for normal maps / data textures")] bool srgb = true,
            [McpParam("Generate mip maps")] bool mipMaps = true,
            [McpParam("Invert the green channel (OpenGL -> DirectX normal maps)")] bool invertGreen = false,
            [McpParam("Maximum size (0 = default 8192)")] int maxSize = 0)
        {
            if (!File.Exists(file))
                throw new McpException($"File '{file}' does not exist.");
            if (!Enum.TryParse<FlaxEngine.TextureFormatType>(type, true, out var texType))
                throw new McpException("Unknown texture type '" + type + "'.");
            var dir = Util.ProjectPath(folder);
            Directory.CreateDirectory(dir);
            var db = Editor.Instance.ContentDatabase;
            var target = db.Find(dir) as ContentFolder;
            if (target == null)
            {
                RefreshParent(dir);
                target = db.Find(dir) as ContentFolder;
            }
            if (target == null)
                throw new McpException($"'{folder}' is not a content folder known to the editor.");
            var options = FlaxEngine.Tools.TextureTool.Options.Default;
            options.Type = texType;
            options.sRGB = srgb;
            options.GenerateMipMaps = mipMaps;
            options.InvertGreenChannel = invertGreen;
            if (maxSize > 0)
                options.MaxSize = maxSize;
            var importing = Editor.Instance.ContentImporting;
            importing.Import(file, target, true, options);
            var expectedName = Path.GetFileNameWithoutExtension(file);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sawImporting = false;
            return new McpDeferred
            {
                TimeoutSeconds = 180,
                IsReady = () =>
                {
                    if (importing.IsImporting)
                    {
                        sawImporting = true;
                        return false;
                    }
                    return sawImporting || clock.Elapsed.TotalSeconds > 10;
                },
                GetResult = () =>
                {
                    var found = new JArray();
                    foreach (var f in Directory.EnumerateFiles(dir, expectedName + ".*"))
                    {
                        if (FlaxEngine.Content.GetAssetInfo(Util.ToEnginePath(f), out var info))
                            found.Add(Assets.InfoJson(info));
                    }
                    return new JObject { ["imported"] = found, ["note"] = found.Count == 0 ? "Nothing registered; check log_read for importer errors." : null };
                },
            };
        }

        [McpTool("content_import", "Import an external file (fbx, obj, png, wav, ...) into the project using the default import settings.", Unsafe = true)]
        public static object Import(
            [McpParam("Absolute path of the source file")] string file,
            [McpParam("Target project folder, e.g. 'Content/Models'")] string folder = "Content")
        {
            if (!File.Exists(file))
                throw new McpException($"File '{file}' does not exist.");
            var dir = Util.ProjectPath(folder);
            Directory.CreateDirectory(dir);
            var db = Editor.Instance.ContentDatabase;
            var target = db.Find(dir) as ContentFolder;
            if (target == null)
            {
                RefreshParent(dir);
                target = db.Find(dir) as ContentFolder;
            }
            if (target == null)
                throw new McpException($"'{folder}' is not a content folder known to the editor.");
            var importing = Editor.Instance.ContentImporting;
            importing.Import(file, target, true, null);
            var expectedName = Path.GetFileNameWithoutExtension(file);
            // the importer may not have started on the first frame: wait until it was seen busy, produced the file, or 10 s passed
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sawImporting = false;
            return new McpDeferred
            {
                TimeoutSeconds = 180,
                IsReady = () =>
                {
                    if (importing.IsImporting)
                    {
                        sawImporting = true;
                        return false;
                    }
                    return sawImporting || File.Exists(Path.Combine(dir, expectedName + ".flax")) || clock.Elapsed.TotalSeconds > 10;
                },
                GetResult = () =>
                {
                    var found = new JArray();
                    foreach (var f in Directory.EnumerateFiles(dir, expectedName + ".*"))
                    {
                        if (FlaxEngine.Content.GetAssetInfo(Util.ToEnginePath(f), out var info))
                            found.Add(Assets.InfoJson(info));
                    }
                    return new JObject { ["imported"] = found, ["note"] = found.Count == 0 ? "Nothing registered; check log_read for importer errors." : null };
                },
            };
        }
    }
}
