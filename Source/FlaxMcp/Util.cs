using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp
{
    /// <summary>Shared helpers for the tools: actor lookup, project paths, edit tracking.</summary>
    internal static class Util
    {
        // ------------------------------------------------------------ actors & objects

        public static Actor ResolveActor(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                throw new McpException("An actor id, name or path is required.");
            s = s.Trim();

            if (Conv.TryParseId(s, out var id))
            {
                var o = FlaxObject.TryFind(ref id, typeof(Actor)) as Actor;
                if (o == null)
                    throw new McpException($"No actor with id {s}.");
                return o;
            }

            // Hierarchy path "Scene/Parent/Child" or "Parent/Child"
            if (s.Contains("/"))
            {
                var parts = s.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                IEnumerable<Actor> roots = Level.Scenes.Cast<Actor>();
                Actor cur = null;
                for (int i = 0; i < parts.Length; i++)
                {
                    Actor next = null;
                    if (cur == null)
                    {
                        next = roots.FirstOrDefault(r => r.Name == parts[i]);
                        if (next == null)
                            next = roots.SelectMany(r => r.Children).FirstOrDefault(c => c.Name == parts[i]);
                    }
                    else
                    {
                        next = cur.GetChild(parts[i]);
                    }
                    if (next == null)
                        throw new McpException($"Actor path '{s}' not found (failed at '{parts[i]}').");
                    cur = next;
                }
                return cur;
            }

            var found = Level.FindActor(s);
            if (found == null)
                throw new McpException($"No actor named '{s}'. Use actor_find or scene_hierarchy to list actors.");
            return found;
        }

        public static FlaxObject ResolveObject(string s)
        {
            if (Conv.TryParseId(s, out var id))
            {
                var o = FlaxObject.TryFind(ref id, typeof(FlaxObject));
                if (o == null)
                    throw new McpException($"No object with id {s}.");
                return o;
            }
            return ResolveActor(s);
        }

        public static Script ResolveScript(string s)
        {
            if (!Conv.TryParseId(s, out var id))
                throw new McpException("A script id is required (see actor_get → scripts).");
            var sc = FlaxObject.TryFind(ref id, typeof(Script)) as Script;
            if (sc == null)
                throw new McpException($"No script with id {s}.");
            return sc;
        }

        public static JObject Brief(Actor a)
        {
            var o = new JObject
            {
                ["id"] = Conv.Id(a.ID),
                ["name"] = a.Name,
                ["type"] = a.GetType().Name,
            };
            if (!a.IsActive)
                o["inactive"] = true;
            return o;
        }

        public static JObject BriefScript(Script s)
        {
            var o = new JObject
            {
                ["id"] = Conv.Id(s.ID),
                ["type"] = s.GetType().FullName,
                ["enabled"] = s.Enabled,
            };
            return o;
        }

        public static string[] TagNames(Actor a)
        {
            try
            {
                var tags = a.Tags;
                if (tags == null)
                    return new string[0];
                return tags.Select(t => t.ToString()).ToArray();
            }
            catch
            {
                return new string[0];
            }
        }

        /// <summary>Marks the scene of the actor as modified so the editor asks to save it.</summary>
        public static void MarkEdited(FlaxObject o)
        {
            try
            {
                if (Editor.IsPlayMode || Editor.Instance == null)
                    return;
                Scene scene = null;
                if (o is Actor a)
                    scene = a.Scene;
                else if (o is Script s)
                    scene = s.Scene;
                if (scene != null)
                    Editor.Instance.Scene.MarkSceneEdited(scene);
            }
            catch
            {
                // best effort
            }
        }

        public static Actor DefaultParent()
        {
            if (Level.ScenesCount == 0)
                throw new McpException("No scene is loaded. Open or create a scene first (scene_open / scene_create).");
            return Level.GetScene(0);
        }

        // ------------------------------------------------------------ paths

        public static string ProjectRoot => Globals.ProjectFolder.TrimEnd('\\', '/');

        /// <summary>Resolves a project-relative or absolute path and makes sure it stays inside the project folder.</summary>
        public static string ProjectPath(string path, bool mustExist = false)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new McpException("A path is required.");
            var full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(ProjectRoot, path));
            var root = Path.GetFullPath(ProjectRoot);
            if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) &&
                !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new McpException($"Path '{path}' is outside the project folder.");
            if (mustExist && !File.Exists(full) && !Directory.Exists(full))
                throw new McpException($"Path '{path}' does not exist.");
            return ToEnginePath(full);
        }

        /// <summary>
        /// Rewrites a path into the exact textual form the engine uses for its asset registry
        /// (Globals.ProjectFolder + '/' + relative path). Passing a differently spelled path (e.g. all backslashes)
        /// makes the engine register the same file twice and rewrite the asset id, so every path given to the
        /// engine must go through this.
        /// </summary>
        public static string ToEnginePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            var f = path.Replace('\\', '/');
            var r = ProjectRoot.Replace('\\', '/');
            if (f.Equals(r, StringComparison.OrdinalIgnoreCase))
                return ProjectRoot;
            if (f.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))
                return ProjectRoot + f.Substring(r.Length);
            var e = Globals.EngineContentFolder.TrimEnd('\\', '/');
            var ef = e.Replace('\\', '/');
            if (f.StartsWith(ef + "/", StringComparison.OrdinalIgnoreCase))
                return e + f.Substring(ef.Length);
            return path;
        }

        /// <summary>Like <see cref="ProjectPath"/> but also allows the engine content folder (read-only usage).</summary>
        public static string AnyPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new McpException("A path is required.");
            if (Path.IsPathRooted(path))
            {
                var full = Path.GetFullPath(path);
                var engine = Path.GetFullPath(Globals.EngineContentFolder);
                if (full.StartsWith(engine, StringComparison.OrdinalIgnoreCase))
                    return ToEnginePath(full);
            }
            return ProjectPath(path);
        }

        public static bool IsProtectedPath(string full)
        {
            var rel = Conv.RelPath(full).Replace('\\', '/');
            foreach (var p in new[] { "Cache", "Binaries", "Logs", ".git", ".vs" })
            {
                if (rel.Equals(p, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool IsAssetFile(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".flax" || ext == ".json" || ext == ".scene" || ext == ".prefab";
        }

        public static string[] ToStringArray(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null)
                return new string[0];
            if (t is JArray a)
                return a.Select(x => x.ToString()).ToArray();
            return new[] { t.ToString() };
        }

        public static Vector3 V3(JToken t)
        {
            return (Vector3)Conv.FromToken(t, typeof(Vector3));
        }

        public static Float3 F3(JToken t)
        {
            return (Float3)Conv.FromToken(t, typeof(Float3));
        }

        public static JArray ToArr(Vector3 v) => Conv.A3(v.X, v.Y, v.Z);

        public static JArray ToArr(Float3 v) => Conv.A3(v.X, v.Y, v.Z);

        public static JArray ToArr(Quaternion q) => Conv.A4(q.X, q.Y, q.Z, q.W);
    }

    /// <summary>Asset lookup by id or by project path.</summary>
    internal static class Assets
    {
        public static AssetInfo Info(string pathOrId)
        {
            if (string.IsNullOrWhiteSpace(pathOrId))
                throw new McpException("An asset path or id is required.");
            pathOrId = pathOrId.Trim();
            AssetInfo info;
            if (Conv.TryParseId(pathOrId, out var id))
            {
                if (!FlaxEngine.Content.GetAssetInfo(id, out info))
                    throw new McpException($"No asset with id {pathOrId}.");
                return info;
            }

            var full = Util.AnyPath(pathOrId);
            if (!FlaxEngine.Content.GetAssetInfo(full, out info))
            {
                // Content may have been just created and not registered yet
                if (!File.Exists(full))
                    throw new McpException($"Asset '{pathOrId}' does not exist.");
                throw new McpException($"'{pathOrId}' is not a known asset (file exists but is not registered by the content system yet).");
            }
            return info;
        }

        /// <summary>Loads an asset (waits for it to load). Returns null for an empty argument.</summary>
        public static Asset Load(string pathOrId, double timeoutMs = 15000)
        {
            if (string.IsNullOrWhiteSpace(pathOrId))
                return null;
            var info = Info(pathOrId);
            var asset = FlaxEngine.Content.Load(info.ID, timeoutMs);
            if (asset == null)
                throw new McpException($"Failed to load asset '{pathOrId}' ({info.TypeName}).");
            return asset;
        }

        public static JObject InfoJson(AssetInfo info)
        {
            return new JObject
            {
                ["id"] = Conv.Id(info.ID),
                ["path"] = Conv.RelPath(info.Path),
                ["type"] = info.TypeName,
            };
        }
    }
}
